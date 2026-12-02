using System.Text.Json;
using System.Text.Json.Nodes;

namespace CodexMobile.Core.Queues;

public sealed partial class QueueClaims
{
    public Task RecoverAsync(string scope, string threadId, string itemId, bool remove, Func<JsonElement, Task> work,
        string? operationId = null, string? sourceEpoch = null, Func<JsonElement, Task<QueueEvidence>>? inspect = null, Func<Task>? admit = null, CancellationToken ct = default) => Own(async () =>
    {
        await Initialize().ConfigureAwait(false);
        var entry = await Serial(async () =>
        {
            if (admit is not null) await admit().ConfigureAwait(false);
            var found = rows.FirstOrDefault(pair => pair.Value is JsonObject row && Text(row["scope"]) == scope && Text(row["threadId"]) == threadId && "claimed-" + Text(row["operationId"]) == itemId);
            if (found.Value is not JsonObject saved) throw new ApiFault(409, "queue_item_unavailable", "This saved queue item is no longer available.");
            lock (gate) if (active.Contains(found.Key)) throw new ApiFault(409, "queue_operation_pending", "This queue operation is still in progress. Wait for its result.");
            if (remove)
            {
                rows.Remove(found.Key); try { await Save().ConfigureAwait(false); } catch { throw StorageRefusal(); } return (Key: (string?)null, Row: (JsonObject?)null);
            }
            if (sourceEpoch is not null && !Source(saved, sourceEpoch)) throw new ApiFault(409, "source_changed", "This saved message belongs to another session source. Restore its source before recovery.");
            if (Text(saved["stage"]) != "recoverable") throw new ApiFault(409, "queue_item_uncertain", "Review the uncertain delivery in Desktop. It cannot be replayed.");
            var native = Native(saved["native"]); if (native["recoveryClientId"] is null) native["recoveryClientId"] = operationId ?? newId(); Optional(saved, "recoveryOperationId", operationId);
            saved["stage"] = "claimed"; saved["verificationPending"] = true;
            try { await Save().ConfigureAwait(false); } catch { throw StorageRefusal(); }
            lock (gate) active.Add(found.Key); return (Key: (string?)found.Key, Row: (JsonObject?)saved);
        }).ConfigureAwait(false);
        if (entry.Key is null) return true;
        var key = entry.Key; var original = entry.Row!; var dispatched = false; var ownerCompleted = false;
        try
        {
            if (inspect is not null)
            {
                var evidence = await inspect(Element(original["native"])).ConfigureAwait(false);
                if (evidence is QueueEvidence.Queued or QueueEvidence.Delivered)
                {
                    await Serial(async () => { Receipt(original, evidence == QueueEvidence.Queued ? "queued" : "delivered"); rows.Remove(key); await Save().ConfigureAwait(false); return true; }).ConfigureAwait(false); return true;
                }
                if (evidence != QueueEvidence.Absent) throw new ApiFault(409, "queue_conflict", "Delivery verification is still in progress. Nothing was sent. The saved message will be checked again automatically.", true);
            }
            await Serial(async () =>
            {
                if (admit is not null) await admit().ConfigureAwait(false); var row = Row(rows, key); row["lastAttemptAt"] = Now; row.Remove("verificationPending"); await Save().ConfigureAwait(false); return true;
            }).ConfigureAwait(false);
            dispatched = true; await work(Element(original["native"])).ConfigureAwait(false); ownerCompleted = true;
            await Serial(async () => { Receipt(original, "accepted"); rows.Remove(key); await Save().ConfigureAwait(false); return true; }).ConfigureAwait(false); return true;
        }
        catch (Exception error)
        {
            try { await Serial(async () => { Row(rows, key)["stage"] = !ownerCompleted && dispatched && error is ApiFault { Code: not "command_outcome_unknown" } ? "recoverable" : "uncertain"; await Save().ConfigureAwait(false); return true; }).ConfigureAwait(false); }
            catch { throw StorageUnknown(); }
            if (ownerCompleted || error is ClaimStorageError) throw StorageUnknown(); throw;
        }
        finally { lock (gate) active.Remove(key); }
    }, ct);
}
