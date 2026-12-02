using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core.Persistence;
using static CodexMobile.Core.Queues.QueueJson;

namespace CodexMobile.Core.Queues;

/// <summary>Private storage and explicit recovery for saved PC queue rows.</summary>
public sealed partial class LegacyMobileQueue(IPrivateDocuments documents, TimeProvider? time = null) : IAsyncDisposable
{
    public const int JournalBytes = 4194304;
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly QueueWork work = new();
    private readonly SemaphoreSlim initialization = new(1), serial = new(1);
    private readonly HashSet<string> activeThreads = new(StringComparer.Ordinal);
    private JsonObject data = new() { ["schema"] = 1, ["rows"] = new JsonArray(), ["receipts"] = new JsonObject() };
    private JsonObject? pendingPublication;
    private bool initialized;
    private static JsonArray Rows(JsonObject state) => (JsonArray)state["rows"]!;
    private static JsonObject Item(JsonNode? row) => (JsonObject)((JsonObject)row!)["item"]!;
    private JsonObject Clone() => (JsonObject)data.DeepClone();
    private async Task<T> Serial<T>(Func<Task<T>> change, Action? settled = null)
    {
        await serial.WaitAsync().ConfigureAwait(false);
        try
        {
            // A failed fsync acknowledgement may follow the actual replacement.
            // Repair the exact owned snapshot before another mutation can replace
            // it; this never calls an owner or repeats a delivery.
            if (pendingPublication is not null)
            {
                var repair = (JsonObject)pendingPublication.DeepClone();
                foreach (var row in Rows(repair).OfType<JsonObject>()) if (!activeThreads.Contains(Required(row, "threadId"))) Quarantine(Item(row));
                await Commit(repair).ConfigureAwait(false);
            }
            return await change().ConfigureAwait(false);
        }
        finally { settled?.Invoke(); serial.Release(); }
    }
    private async Task Admit(Func<Task>? admit) { work.RequireOpen(); if (admit is not null) await admit().ConfigureAwait(false); work.RequireOpen(); }
    private async Task Commit(JsonObject next)
    {
        var json = LegacyJson.Stringify(next); if (Encoding.UTF8.GetByteCount(json) > JournalBytes) throw new ApiFault(507, "queue_full", "The mobile queue storage is full.");
        pendingPublication = next;
        try { await documents.WriteAsync("mobile-queue.json", Encoding.UTF8.GetBytes(json)).ConfigureAwait(false); }
        catch { throw new ApiFault(503, "queue_storage_unavailable", "The PC could not confirm the saved queue. Retry after checking disk storage.", true); }
        data = next; pendingPublication = null;
    }
    private static void Quarantine(JsonObject item)
    { if (Text(item["state"]) == "dispatching") { item["state"] = "uncertain"; item["error"] = "Delivery could not be confirmed. Check this chat in Desktop before removing this entry."; } }
    private async Task Initialize()
    {
        await initialization.WaitAsync().ConfigureAwait(false);
        try
        {
            if (initialized) return;
            var bytes = await documents.ReadAsync("mobile-queue.json", JournalBytes).ConfigureAwait(false);
            if (bytes is not null)
            {
                using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 128 }); var next = LegacyJson.Own(document.RootElement) as JsonObject;
                if (next is null || Number(next["schema"]) != 1 || next["rows"] is not JsonArray rows || next["receipts"] is not JsonObject receipts || next["paused"] is not (null or JsonArray)) throw new InvalidDataException("Unsupported mobile queue schema.");
                if (receipts.Any(pair => Text(pair.Value) is null) || (next["paused"] as JsonArray)?.Any(value => Text(value) is null) == true) throw new InvalidDataException("Invalid mobile queue receipt or pause state.");
                foreach (var entry in rows)
                {
                    if (entry is not JsonObject row || Text(row["scope"]) is null || Text(row["threadId"]) is null || row["item"] is not JsonObject item || Text(item["id"]) is null || item["message"] is not JsonObject) throw new InvalidDataException("Invalid mobile queue row.");
                    Quarantine(item);
                }
                await Commit(next).ConfigureAwait(false);
            }
            initialized = true;
        }
        finally { initialization.Release(); }
    }
    private static string Lane(string scope, string id) => Revision(new JsonObject { ["scope"] = scope, ["threadId"] = id });
    private JsonObject Snapshot(string scope, string id, JsonObject? state = null)
    {
        state ??= data; var items = new JsonArray();
        foreach (var row in Rows(state).OfType<JsonObject>().Where(row => Text(row["scope"]) == scope && Text(row["threadId"]) == id))
        { var item = (JsonObject)Item(row).DeepClone(); item["canSendNow"] = Text(item["state"]) is "queued" or "failed"; items.Add(item); }
        var paused = (state["paused"] as JsonArray)?.Any(key => Text(key) == Lane(scope, id)) == true;
        return new() { ["schemaVersion"] = 1, ["threadId"] = id, ["items"] = items, ["source"] = "mobile-pc", ["paused"] = paused, ["revision"] = Revision(new JsonObject { ["threadId"] = id, ["items"] = items.DeepClone(), ["paused"] = paused }), ["observedAt"] = clock.GetUtcNow().ToUnixTimeMilliseconds() };
    }
    private bool Claimed(string id) => activeThreads.Contains(id) || Rows(data).OfType<JsonObject>().Any(row => Text(row["threadId"]) == id && Text(Item(row)["state"]) == "dispatching");
    public Task<JsonElement> PageAsync(string scope, string id, CancellationToken ct = default) => work.Run(async () =>
    { await Initialize().ConfigureAwait(false); return await Serial(() => Task.FromResult(Element(Snapshot(scope, id)))).ConfigureAwait(false); }, ct);
    public Task<bool> PauseAllAsync(CancellationToken ct = default) => work.Run(async () =>
    {
        await Initialize().ConfigureAwait(false); return await Serial(async () =>
        {
            await Admit(null).ConfigureAwait(false); var next = Clone(); var paused = (next["paused"] as JsonArray)?.Select(Text).ToHashSet(StringComparer.Ordinal) ?? [];
            var prior = (next["paused"] as JsonArray)?.Count ?? 0; foreach (var row in Rows(next).OfType<JsonObject>()) paused.Add(Lane(Required(row, "scope"), Required(row, "threadId")));
            if (paused.Count != prior) { next["paused"] = new JsonArray(paused.Select(key => (JsonNode?)JsonValue.Create(key)).ToArray()); await Commit(next).ConfigureAwait(false); } return true;
        }).ConfigureAwait(false);
    }, ct);
    private static bool Receipt(JsonObject next, string scope, string operationId, JsonObject payload)
    {
        var key = LegacyJson.Key(scope, operationId); var hash = Revision(payload); var receipts = (JsonObject)next["receipts"]!;
        if (Text(receipts[key]) is { Length: > 0 } prior) { if (prior != hash) throw new ApiFault(409, "operation_conflict", "This operation ID belongs to a different request."); return true; }
        if (receipts.Count >= 10000) throw new ApiFault(507, "queue_full", "The queue receipt journal is full."); receipts[key] = hash; return false;
    }
    public ValueTask DisposeAsync() => work.CloseAsync();
}
