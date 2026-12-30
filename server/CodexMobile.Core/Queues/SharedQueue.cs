using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using static CodexMobile.Core.Queues.QueueJson;

namespace CodexMobile.Core.Queues;

public sealed record SharedQueueHost(
    Func<string, Task<JsonElement>> Read,
    Func<string, JsonElement, IQueueClaimCheckpoints?, Task> Mutate,
    Func<string, JsonElement, bool, Task> Recover,
    Func<Task> Authorize,
    string? SourceEpoch = null,
    bool AllowLegacyRecovery = false,
    Func<Task>? AssertCurrent = null,
    Func<string, string, string, IQueueClaimCheckpoints, Task>? Claim = null,
    Func<string, JsonElement, bool, Task>? RecoverClaim = null,
    Func<string, JsonElement[], Task<QueueEvidence>>? Reconcile = null,
    bool AllowUnscopedRecovery = true);

/// <summary>Native queue views plus durable receipts and explicit old-row recovery; no native copy or automatic dispatcher.</summary>
public sealed class SharedQueue(LegacyMobileQueue legacy, CommandJournal journal, QueueClaims claims) : IAsyncDisposable
{
    private const string PreviewRevisionPrefix = "preview-";
    private const string UnscopedRecoveryUnavailable = "This saved message has no recorded source. Restore its original source before recovery.";
    private readonly QueueWork work = new();
    public QueueClaims Claims => claims;
    private static JsonNode? From<T>(T value) => LegacyJson.Own(JsonSerializer.SerializeToElement(value, ApiJson.Wire));
    private async Task Authorize(SharedQueueHost host) { work.RequireOpen(); await host.Authorize().ConfigureAwait(false); work.RequireOpen(); }
    private async Task<JsonObject> Page(string scope, string id, SharedQueueHost host, Func<string, Task<QueuePage>>? readDisplay = null)
    {
        if (host.Reconcile is not null) await claims.ReconcileAsync(scope, id, items => host.Reconcile(id, items), () => Authorize(host), host.SourceEpoch, host.AllowLegacyRecovery && host.AllowUnscopedRecovery).ConfigureAwait(false);
        async Task<(JsonElement Value, bool IsPreview)> ReadNative()
        {
            if (readDisplay is null) return (await host.Read(id).ConfigureAwait(false), false);
            var display = await readDisplay(id).ConfigureAwait(false);
            return (JsonSerializer.SerializeToElement(display, ApiJson.Wire), display.IsRecoveryPreview);
        }
        var nativeTask = ReadNative(); var savedTask = legacy.PageAsync(scope, id);
        await Task.WhenAll(nativeTask, savedTask).ConfigureAwait(false);
        var (value, preview) = nativeTask.Result;
        var native = Object(value); var saved = Object(savedTask.Result);
        var pending = await ReadClaims(scope, id, host, native, preview).ConfigureAwait(false); var legacyItems = new JsonArray();
        if (saved["items"] is not JsonArray items) throw new InvalidDataException("Invalid saved queue view.");
        foreach (var entry in items)
        {
            var item = (JsonObject)entry!.DeepClone(); var recoverable = Text(item["state"]) is "queued" or "failed";
            item["editable"] = false; item["canSendNow"] = !preview && host.AllowUnscopedRecovery && recoverable;
            if (!host.AllowUnscopedRecovery && recoverable)
            {
                // Current clients permit removal of failed saved rows without offering recovery.
                item["state"] = "failed"; item["error"] = UnscopedRecoveryUnavailable;
                item.Remove("canRestoreToSharedQueue");
            }
            if (preview) item["canMutate"] = false;
            legacyItems.Add(item);
        }
        foreach (var item in pending) legacyItems.Add(From(item));
        var resolutions = await claims.ResolutionsAsync(scope, id, host.SourceEpoch).ConfigureAwait(false);
        var page = (JsonObject)native.DeepClone(); page["source"] = "codex"; page["legacyItems"] = legacyItems; page["reconciledOperations"] = From(resolutions);
        page.Remove("canRestoreSavedNative");
        var revision = Combined(Required(native, "revision"), Required(saved, "revision"), pending, resolutions);
        page["revision"] = preview ? PreviewRevisionPrefix + revision : revision;
        // Reconciliation, attachment retention and queue revisions use the
        // raw client ID. Only the response presents the original API UUID.
        foreach (var view in new[] { page["items"] as JsonArray, legacyItems })
        {
            if (view is null) continue;
            foreach (var row in view.OfType<JsonObject>())
                if (row["message"] is JsonObject message && Text(message["operationId"]) is { } clientId)
                    message["operationId"] = NativeQueueClientId.OperationId(clientId);
        }
        for (var cap = 4096; Bytes(page) > 131072 && cap >= 128; cap /= 2)
        {
            page["truncated"] = true;
            if (!preview && native["truncated"]?.GetValueKind() == JsonValueKind.False && page["orderComplete"] is null)
                page["orderComplete"] = true;
            foreach (var item in legacyItems.OfType<JsonObject>()) if (item["message"] is JsonObject message && Text(message["text"]) is { } text) message["text"] = Clip(text, cap);
        }
        if (Bytes(page) > 131072) throw new ApiFault(502, "source_budget_exceeded", "The shared queue exceeded its response budget.");
        return page;
    }
    private Task<QueueItem[]> ReadClaims(string scope, string id, SharedQueueHost host, JsonObject native, bool readOnly = false) =>
        claims.PageAsync(scope, id, host.SourceEpoch, allowSharedDesktopRestore: native["canRestoreSavedNative"]?.GetValueKind() == JsonValueKind.True, readOnly: readOnly);
    private static string Combined(string native, string saved, QueueItem[] pending, QueueResolution[] resolutions) => Revision(new JsonObject { ["native"] = native, ["legacy"] = saved, ["claims"] = From(pending), ["reconciledOperations"] = From(resolutions) });
    public Task<JsonElement> PageAsync(string scope, string id, SharedQueueHost host, CancellationToken ct = default, Func<string, Task<QueuePage>>? readDisplay = null) =>
        work.Run(async () => Element(await Page(scope, id, host, readDisplay).ConfigureAwait(false)), ct);
    public Task<JsonElement> MutateAsync(string scope, string id, JsonElement request, SharedQueueHost host, CancellationToken ct = default) => work.Run(async () =>
    {
        var input = Object(request); var payload = new JsonObject { ["kind"] = "shared-queue", ["threadId"] = id }; foreach (var pair in input) payload[pair.Key] = pair.Value?.DeepClone();
        var operationId = Required(input, "operationId"); var result = await journal.ExecuteAsync(scope, operationId, Element(payload), CommandAction.Queue, async () =>
        {
            if (Text(input["expectedRevision"])?.StartsWith(PreviewRevisionPrefix, StringComparison.Ordinal) == true)
                throw new ApiFault(409, "queue_conflict", "The full queue is unavailable here. Refresh before changing it.");
            var value = await Page(scope, id, host).ConfigureAwait(false);
            if (Text(input["expectedRevision"]) != Text(value["revision"])) throw new ApiFault(409, "queue_conflict", "The queue changed. Refresh it before editing.");
            var action = Text(input["action"]);
            if (Text(input["itemId"]) is not { } itemId) throw new ApiFault(400, "invalid_request", "This queue action requires a message identity.");
            await Authorize(host).ConfigureAwait(false);
            if (itemId.StartsWith("claimed-", StringComparison.Ordinal) && action is "remove_saved" or "migrate" or "send_saved_now")
            {
                await claims.RecoverAsync(scope, id, itemId, action == "remove_saved", async item =>
                {
                    await Authorize(host).ConfigureAwait(false);
                    if (host.RecoverClaim is null) throw new ApiFault(501, "not_supported", "Saved native queue recovery is unavailable.");
                    await host.RecoverClaim(id, item, action == "send_saved_now").ConfigureAwait(false);
                }, operationId, host.SourceEpoch, host.Reconcile is null ? null : async item =>
                { await Authorize(host).ConfigureAwait(false); var evidence = await host.Reconcile(id, [item]).ConfigureAwait(false); await Authorize(host).ConfigureAwait(false); return evidence; }, host.AssertCurrent).ConfigureAwait(false);
            }
            else if (action == "remove_saved")
            {
                var saved = Object(await legacy.PageAsync(scope, id).ConfigureAwait(false)); var remove = (JsonObject)input.DeepClone(); remove["action"] = "remove"; remove["expectedRevision"] = saved["revision"]?.DeepClone();
                await legacy.RemoveAsync(scope, id, Element(remove), host.AssertCurrent).ConfigureAwait(false);
            }
            else if (action is "migrate" or "send_saved_now")
            {
                if (!host.AllowUnscopedRecovery) throw new ApiFault(409, "source_changed", UnscopedRecoveryUnavailable);
                await legacy.RecoverAsync(scope, id, itemId, async item => { await Authorize(host).ConfigureAwait(false); await host.Recover(id, item, action == "send_saved_now").ConfigureAwait(false); }, admit: host.AssertCurrent).ConfigureAwait(false);
            }
            else
            {
                var native = Object(await host.Read(id).ConfigureAwait(false)); var saved = Object(await legacy.PageAsync(scope, id).ConfigureAwait(false));
                if (Combined(Required(native, "revision"), Required(saved, "revision"), await ReadClaims(scope, id, host, native).ConfigureAwait(false), await claims.ResolutionsAsync(scope, id, host.SourceEpoch).ConfigureAwait(false)) != Text(input["expectedRevision"])) throw new ApiFault(409, "queue_conflict", "The queue changed. Refresh it before editing.");
                await Authorize(host).ConfigureAwait(false); var capacity = 20 - ((JsonArray)Object(await legacy.PageAsync(scope, id).ConfigureAwait(false))["items"]!).Count;
                await claims.ExecuteAsync(scope, id, operationId, hooks =>
                {
                    if (action == "send_now" && host.Claim is not null) return host.Claim(id, itemId, Required(native, "revision"), hooks);
                    var change = (JsonObject)input.DeepClone(); change["expectedRevision"] = native["revision"]?.DeepClone(); return host.Mutate(id, Element(change), hooks);
                }, capacity, host.SourceEpoch, host.AssertCurrent).ConfigureAwait(false);
            }
            return new CommandEffect(CommandAction.Queue);
        }, host.AssertCurrent).ConfigureAwait(false);
        if (result.Status != CommandState.Accepted)
        {
            var page = await Page(scope, id, host).ConfigureAwait(false);
            if ((page["reconciledOperations"] as JsonArray)?.OfType<JsonObject>().Any(receipt => Text(receipt["operationId"]) == operationId) == true && await journal.ReconcileQueueAsync(scope, operationId, Element(payload)).ConfigureAwait(false)) { await Authorize(host).ConfigureAwait(false); return Element(page); }
            throw new ApiFault(504, "command_outcome_unknown", "The queue operation may have reached Codex. Refresh and review it before another action.");
        }
        await Authorize(host).ConfigureAwait(false); return Element(await Page(scope, id, host).ConfigureAwait(false));
    }, ct, () => request = request.Clone());
    // Dependencies belong to the composition root and may be shared by messages.
    public ValueTask DisposeAsync() => work.CloseAsync();
}
