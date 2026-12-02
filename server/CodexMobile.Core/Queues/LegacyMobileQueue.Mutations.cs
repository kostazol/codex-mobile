using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core.Persistence;
using static CodexMobile.Core.Queues.QueueJson;

namespace CodexMobile.Core.Queues;

public sealed partial class LegacyMobileQueue
{
    public Task<JsonElement> RemoveAsync(string scope, string id, JsonElement request, Func<Task>? admit = null, CancellationToken ct = default) => work.Run(async () =>
    {
        await Initialize().ConfigureAwait(false); return await Serial(async () =>
        {
            await Admit(admit).ConfigureAwait(false); var input = Object(request); var next = Clone(); var payload = new JsonObject { ["threadId"] = id };
            // Preserve the exact stored removal intent for interrupted outer receipts.
            foreach (var pair in input) payload[pair.Key] = pair.Value?.DeepClone();
            if (Receipt(next, scope, Required(input, "operationId"), payload)) return Element(Snapshot(scope, id));
            if (Text(input["expectedRevision"]) != Text(Snapshot(scope, id)["revision"])) throw new ApiFault(409, "queue_conflict", "The queue changed. Refresh it before editing.");
            var rows = Rows(next); var index = rows.Select((value, at) => (value, at)).Where(pair => pair.value is JsonObject row && Text(row["scope"]) == scope && Text(row["threadId"]) == id && Text(Item(row)["id"]) == Text(input["itemId"])).Select(pair => pair.at).DefaultIfEmpty(-1).First();
            if (index < 0) throw new ApiFault(404, "queue_item_missing", "This message has already left the mobile queue.");
            if (Text(Item(rows[index])["state"]) == "dispatching") throw new ApiFault(409, "queue_busy", "This entry cannot be edited after a dispatch attempt.");
            rows.RemoveAt(index);
            if (Bytes(Snapshot(scope, id, next)) > 131072 || Bytes(Rows(next)) > 1048576) throw new ApiFault(413, "queue_full", "The mobile queue reached its byte limit.");
            await Commit(next).ConfigureAwait(false); return Element(Snapshot(scope, id));
        }).ConfigureAwait(false);
    }, ct, () => request = request.Clone());
    public Task<bool> RecoverAsync(string scope, string id, string itemId, Func<JsonElement, Task> dispatch, string? expectedRevision = null, Func<Task>? admit = null, CancellationToken ct = default) => work.Run(async () =>
    {
        await Initialize().ConfigureAwait(false); var claimed = await Serial(async () =>
        {
            await Admit(admit).ConfigureAwait(false);
            if (expectedRevision is not null && expectedRevision != Text(Snapshot(scope, id)["revision"])) throw new ApiFault(409, "queue_conflict", "The queue changed. Refresh before sending.");
            var next = Clone(); var row = Rows(next).OfType<JsonObject>().FirstOrDefault(value => Text(value["scope"]) == scope && Text(value["threadId"]) == id && Text(Item(value)["id"]) == itemId);
            if (row is null) throw new ApiFault(404, "queue_item_missing", "This saved message is no longer available.");
            var item = Item(row); if (Text(item["state"]) is not ("queued" or "failed")) throw new ApiFault(409, "queue_busy", "Review the previous delivery before moving this saved message.");
            if (Claimed(id)) throw new ApiFault(409, "queue_busy", "Another queued message is being submitted in this chat. Wait for its acknowledgement.");
            item["state"] = "dispatching"; item["error"] = null; await Commit(next).ConfigureAwait(false); activeThreads.Add(id); return Element(item);
        }).ConfigureAwait(false);
        Exception? failure = null;
        try { work.RequireOpen(); await dispatch(claimed).ConfigureAwait(false); } catch (Exception error) { failure = error; }
        try { await Serial(async () =>
        {
            var next = Clone(); var rows = Rows(next); var index = rows.Select((value, at) => (value, at)).Where(pair => pair.value is JsonObject row && Text(row["scope"]) == scope && Text(row["threadId"]) == id && Text(Item(row)["id"]) == itemId).Select(pair => pair.at).DefaultIfEmpty(-1).First();
            if (index < 0) return true;
            if (failure is null) rows.RemoveAt(index);
            else { var item = Item(rows[index]); item["state"] = failure is ApiFault { Code: not "command_outcome_unknown" } ? "failed" : "uncertain"; item["error"] = failure is ApiFault fault ? fault.Message : "Delivery could not be confirmed. Check Desktop before another attempt."; }
            await Commit(next).ConfigureAwait(false); return true;
        }, () => activeThreads.Remove(id)).ConfigureAwait(false); }
        catch { throw new ApiFault(504, "command_outcome_unknown", "The PC could not confirm the saved delivery outcome. The original queue state is retained for storage recovery.", true); }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw(); return true;
    }, ct);
}
