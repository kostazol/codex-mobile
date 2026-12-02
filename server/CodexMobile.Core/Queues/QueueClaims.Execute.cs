using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Queues;

public sealed partial class QueueClaims
{
    public Task ExecuteAsync(string scope, string threadId, string operationId, Func<QueueClaimHooks, Task> work,
        int maximumClaims = 20, string? sourceEpoch = null, Func<Task>? admit = null, CancellationToken ct = default) => Own(async () =>
    {
        await Initialize().ConfigureAwait(false); var key = LegacyJson.Key(scope, operationId); var reserved = false;
        var hooks = new QueueClaimHooks(
            value => Serial(async () =>
            {
                if (admit is not null) await admit().ConfigureAwait(false);
                if (rows.ContainsKey(key)) throw new ApiFault(504, "command_outcome_unknown", "A previous queue claim must be reviewed.");
                var native = Native(LegacyJson.Own(value));
                if (Bytes(native) > ClaimBytes || rows.Select(pair => (JsonObject)pair.Value!).Count(row => Text(row["scope"]) == scope && Text(row["threadId"]) == threadId) >= maximumClaims || rows.Count >= 128) throw Full("Saved queue recovery storage is full. No queued item was claimed.");
                var row = new JsonObject(); Optional(row, "sourceEpoch", sourceEpoch); row["scope"] = scope; row["threadId"] = threadId; row["operationId"] = operationId; row["native"] = native; row["stage"] = "reserved"; row["createdAt"] = Now;
                var next = (JsonObject)rows.DeepClone(); next[key] = row.DeepClone();
                if (Bytes(new JsonObject { ["schema"] = 1, ["rows"] = next }) > JournalBytes) throw Full();
                rows[key] = row;
                try { await Save().ConfigureAwait(false); } catch (ClaimStorageError) { throw StorageRefusal(); }
                reserved = true; lock (gate) active.Add(key); return true;
            }),
            value => Serial(async () =>
            {
                var row = Row(rows, key);
                if (value is { } supplied)
                {
                    var native = Native(LegacyJson.Own(supplied)); var next = (JsonObject)rows.DeepClone(); Row(next, key)["native"] = native.DeepClone();
                    if (Bytes(native) > ClaimBytes || Bytes(new JsonObject { ["schema"] = 1, ["rows"] = next }) > JournalBytes) throw new ApiFault(504, "command_outcome_unknown", "The claimed message exceeded its recovery budget. Review the queue before continuing.");
                    row["native"] = native;
                }
                row["stage"] = "claimed"; await Save().ConfigureAwait(false); return true;
            }),
            value => Serial(async () =>
            {
                if (admit is not null) await admit().ConfigureAwait(false); var row = Row(rows, key);
                if (Text(row["stage"]) != "claimed") throw new InvalidDataException("Missing claimed input before replacement.");
                var native = Native(LegacyJson.Own(value)); var replacement = new JsonObject { ["id"] = Required(native, "id"), ["clientUserMessageId"] = Required(native, "clientUserMessageId"), ["input"] = new JsonArray() };
                var next = (JsonObject)rows.DeepClone(); Row(next, key)["replacement"] = replacement.DeepClone();
                if (Bytes(State(next)) > JournalBytes) throw Full("Recovery storage is full. The original message is saved.");
                row["replacement"] = replacement; await Save().ConfigureAwait(false); return true;
            }));
        var ownerCompleted = false;
        try
        {
            try { await work(hooks).ConfigureAwait(false); }
            finally { await hooks.CloseAsync().ConfigureAwait(false); }
            ownerCompleted = true;
            if (reserved) await Serial(async () => { Receipt(Row(rows, key), "accepted"); rows.Remove(key); await Save().ConfigureAwait(false); return true; }).ConfigureAwait(false);
            return true;
        }
        catch (Exception error)
        {
            if (reserved)
            {
                try
                {
                    await Serial(async () =>
                    {
                        var row = Row(rows, key);
                        // Both refusals prove the item was left untouched when still reserved.
                        if (error is ApiFault { Code: "queue_item_unavailable" or "queue_conflict" } && Text(row["stage"]) == "reserved") rows.Remove(key);
                        else row["stage"] = !ownerCompleted && Text(row["stage"]) == "claimed" && error is ApiFault { Code: not "command_outcome_unknown" } ? "recoverable" : "uncertain";
                        await Save().ConfigureAwait(false); return true;
                    }).ConfigureAwait(false);
                }
                catch { throw StorageUnknown(); }
            }
            if (reserved && (ownerCompleted || error is ClaimStorageError)) throw StorageUnknown(); throw;
        }
        finally { if (reserved) lock (gate) active.Remove(key); }
    }, ct);
}
