using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Queues;

/// <summary>Private native recovery originals and durable checkpoints; never a dispatcher.</summary>
public sealed partial class QueueClaims(IPrivateDocuments documents, TimeProvider? time = null, Func<string>? uuid = null) : IAsyncDisposable
{
    public const int ClaimBytes = 24 * 1024 * 1024, JournalBytes = 48 * 1024 * 1024;
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly Func<string> newId = uuid ?? (() => Guid.NewGuid().ToString());
    private readonly SemaphoreSlim initialization = new(1), serial = new(1);
    private readonly object gate = new();
    // Opaque native input and legacy extensions retain property order/UTF-16.
    // Each transaction mutates a clone; readers see only committed immutable roots.
    private JsonObject committedRows = new(), rows = new();
    private JsonArray committedReceipts = new(), receipts = new();
    private readonly HashSet<string> active = new(StringComparer.Ordinal);
    private readonly HashSet<Task> workers = [];
    private bool initialized, closed;
    private Task? disposal;
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    private sealed class ClaimStorageError : IOException;
    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    private static string Required(JsonObject obj, string field) => Text(obj[field]) ?? throw new InvalidDataException("Invalid queue claim journal.");
    private static JsonObject Row(JsonObject source, string key) => source[key] as JsonObject ?? throw new InvalidDataException("Missing durable queue claim.");
    private static JsonObject Native(JsonNode? value)
    { if (value is not JsonObject obj || Text(obj["id"]) is null || Text(obj["clientUserMessageId"]) is null || obj["input"] is not JsonArray input || input.Any(part => part is not JsonObject)) throw new InvalidDataException("Invalid private native queue input."); return obj; }
    private static JsonElement Element(JsonNode? value) { using var doc = JsonDocument.Parse(LegacyJson.Stringify(value), new JsonDocumentOptions { MaxDepth = 128 }); return doc.RootElement.Clone(); }
    private static int Bytes(JsonNode? value) => Encoding.UTF8.GetByteCount(LegacyJson.Stringify(value));
    private static string Revision(JsonNode? value) => LegacyJson.Revision(Element(value));
    private static bool Source(JsonObject row, string? epoch) => epoch is null ? !row.ContainsKey("sourceEpoch") : Text(row["sourceEpoch"]) == epoch;
    private static void Optional(JsonObject row, string key, string? value) { if (value is null) row.Remove(key); else row[key] = value; }
    private static ApiFault StorageRefusal() => new(503, "queue_storage_unavailable", "The PC could not save this queue change. No new send was attempted. Check disk storage before retrying.", true);
    private static ApiFault StorageUnknown() => new(504, "command_outcome_unknown", "The PC could not save the queue outcome. The original message is saved for automatic source verification.", true);
    private static ApiFault Full(string message = "Saved queue recovery storage is full.") => new(507, "operation_storage_full", message);
    private Task<T> Own<T>(Func<Task<T>> work, CancellationToken ct)
    {
        Task<T> task;
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            if (closed) throw StorageRefusal();
            if (workers.Count >= 256) throw new ApiFault(503, "queue_storage_busy", "Too many queue journal operations are pending. Retry.", true);
            task = Task.Run(work); workers.Add(task);
            _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) workers.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        return task.WaitAsync(ct);
    }
    private async Task Initialize()
    {
        await initialization.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (gate) if (initialized) return;
            var data = await documents.ReadAsync("queue-claims.json", JournalBytes).ConfigureAwait(false); var loadedRows = new JsonObject(); var loadedReceipts = new JsonArray();
            if (data is not null)
            {
                using var document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 128 }); var root = LegacyJson.Own(document.RootElement) as JsonObject;
                if (root is null || root["schema"]?.GetValue<int>() != 1 || root["rows"] is not JsonObject saved || root["receipts"] is not (null or JsonArray)) throw new InvalidDataException("Unsupported queue claim schema.");
                loadedRows = (JsonObject)saved.DeepClone(); loadedReceipts = root["receipts"] is JsonArray prior ? (JsonArray)prior.DeepClone() : new();
                foreach (var field in loadedRows)
                {
                    var row = Row(loadedRows, field.Key); _ = Required(row, "scope"); _ = Required(row, "threadId"); _ = Required(row, "operationId"); _ = Native(row["native"]);
                    if (row["replacement"] is not null) _ = Native(row["replacement"]);
                    if (Text(row["stage"]) is not ("reserved" or "claimed" or "recoverable" or "uncertain") || row["createdAt"] is not JsonValue) throw new InvalidDataException("Invalid queue claim stage.");
                    if (Text(row["stage"]) is "reserved" or "claimed") row["stage"] = "uncertain";
                }
            }
            lock (gate) { committedRows = loadedRows; committedReceipts = loadedReceipts; initialized = true; }
        }
        finally { initialization.Release(); }
    }
    private async Task<T> Serial<T>(Func<Task<T>> work)
    {
        await serial.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (gate) { rows = (JsonObject)committedRows.DeepClone(); receipts = (JsonArray)committedReceipts.DeepClone(); }
            try { return await work().ConfigureAwait(false); }
            finally { lock (gate) { rows = committedRows; receipts = committedReceipts; } }
        }
        finally { serial.Release(); }
    }
    private JsonObject State(JsonObject? replacement = null) => new() { ["schema"] = 1, ["rows"] = (replacement ?? rows).DeepClone(), ["receipts"] = receipts.DeepClone() };
    private async Task Save()
    {
        var state = State(); var bytes = Encoding.UTF8.GetBytes(LegacyJson.Stringify(state)); if (bytes.Length > JournalBytes) throw Full();
        try { await documents.WriteAsync("queue-claims.json", bytes).ConfigureAwait(false); } catch { throw new ClaimStorageError(); }
        lock (gate) { committedRows = rows; committedReceipts = receipts; }
    }
    private string? Stage(string key, JsonObject row) { lock (gate) return !active.Contains(key) && Text(row["stage"]) is "reserved" or "claimed" ? "uncertain" : Text(row["stage"]); }
    private void Receipt(JsonObject row, string outcome)
    {
        foreach (var operation in new[] { Text(row["operationId"]), Text(row["recoveryOperationId"]) }.Where(value => !string.IsNullOrEmpty(value)))
        {
            receipts = new JsonArray(receipts.Where(value => value is not JsonObject old || Text(old["scope"]) != Text(row["scope"]) || Text(old["operationId"]) != operation).Select(value => value?.DeepClone()).ToArray());
            var receipt = new JsonObject(); if (row.ContainsKey("sourceEpoch")) receipt["sourceEpoch"] = row["sourceEpoch"]?.DeepClone();
            receipt["scope"] = Required(row, "scope"); receipt["threadId"] = Required(row, "threadId"); receipt["operationId"] = operation; receipt["outcome"] = outcome; receipt["at"] = Now; receipts.Add(receipt);
        }
        receipts = new JsonArray(receipts.Where(value => value is JsonObject item && Number(item["at"]) > Now - 30L * 86400000).TakeLast(128).Select(value => value?.DeepClone()).ToArray());
    }
    private static double Number(JsonNode? value)
    {
        if (value is not JsonValue scalar) return double.NaN;
        if (scalar.TryGetValue<double>(out var number)) return number;
        if (scalar.TryGetValue<long>(out var integer)) return integer;
        if (scalar.TryGetValue<int>(out var small)) return small;
        return double.NaN;
    }
    public ValueTask DisposeAsync()
    {
        lock (gate) { closed = true; return new(disposal ??= Task.Run(Drain)); }
    }
    private async Task Drain() { Task[] pending; lock (gate) pending = workers.ToArray(); try { await Task.WhenAll(pending).ConfigureAwait(false); } catch { } }
}
