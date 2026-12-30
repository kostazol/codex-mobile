using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Queues;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;
using static CodexMobile.Infrastructure.Codex.Composer.NativeMessageInput;

namespace CodexMobile.Infrastructure.Codex.Queues;

public sealed partial class NativeQueues
{
    private async Task RequireDesktopQueueRevisionAsync(string id, DesktopOwnerObservation owner, string expectedRevision, NativeReadScope scope, CancellationToken ct)
    {
        // Check the admitted owner before the final queue read so neither a new pending row nor an
        // updated native input observed during earlier admission can be claimed from a stale revision.
        var currentOwner = await RequireOwner(id, scope, ct).ConfigureAwait(false);
        if (currentOwner.Owner != owner.Owner) throw new ApiFault(409, "queue_conflict", "The session connection changed. Refresh before trying again.");
        var current = await ReadSnapshot(id, scope, ct).ConfigureAwait(false);
        if (DesktopQueueProjection.QueueRevision(current.Source, current.Pending, Text(currentOwner.Settings, "resumeState") == "resumed") != expectedRevision)
            throw new ApiFault(409, "queue_conflict", "The queue changed. Refresh before trying again.");
    }

    private async Task<(JsonObject Original, JsonObject Removed)> Claim(string id, string itemId, DesktopOwnerObservation owner, Snapshot snapshot, string expectedRevision, NativeReadScope scope, CommandContext authority, IQueueClaimCheckpoints hooks, CancellationToken ct)
    {
        var item = NativeQueueProjection.Source(snapshot.Source).FirstOrDefault(row => NativeReadJson.Text(Field(row, "id")) == itemId);
        var local = snapshot.Pending.EnumerateArray().FirstOrDefault(row => NativeReadJson.Text(Field(row, "id")) == itemId);
        if (item.ValueKind == JsonValueKind.Undefined && (local.ValueKind == JsonValueKind.Undefined || NativeReadJson.Text(Field(Field(local, "submission"), "status")) is "pending" or "sending" or "outcome-unknown")) throw new ApiFault(409, "queue_item_unavailable", "This message was consumed or is being submitted.");
        var original = item.ValueKind != JsonValueKind.Undefined ? (JsonObject)NativeJson.Own(item)! : DesktopPendingInput.Convert(local);
        if (item.ValueKind == JsonValueKind.Undefined) original["desktopRestore"] = new JsonObject { ["message"] = NativeJson.Own(local) };
        await hooks.ReserveAsync(Element(original)).ConfigureAwait(false); await Admit(scope, authority, ct).ConfigureAwait(false);
        await RequireDesktopQueueRevisionAsync(id, owner, expectedRevision, scope, ct).ConfigureAwait(false);
        var result = await owners!.ClaimAsync(owner, itemId, Verify(scope, authority, ct, owner), ct).ConfigureAwait(false);
        if (result is null) throw new ApiFault(409, "queue_item_unavailable", "The message was already removed or consumed.");
        if (result is not JsonObject removed || removed["message"] is not JsonObject || Element(removed["canRestore"]).ValueKind == JsonValueKind.False) throw Unknown("The queue claim could not be validated. Review the saved message.");
        var claimed = removed["serverSubmission"] is JsonObject native ? (JsonObject)native.DeepClone() : (JsonObject)original.DeepClone(); claimed["desktopRestore"] = removed.DeepClone();
        await hooks.ClaimedAsync(Element(claimed)).ConfigureAwait(false);
        if (item.ValueKind != JsonValueKind.Undefined && NativeQueueProjection.ItemRevision(Element(removed["serverSubmission"])) != NativeQueueProjection.ItemRevision(item) ||
            local.ValueKind != JsonValueKind.Undefined && Revision(Element(removed["message"])) != Revision(local))
            throw Unknown("The message changed during the claim. Review the saved copy.");
        await Admit(scope, authority, ct).ConfigureAwait(false);
        if ((await RequireOwner(id, scope, ct).ConfigureAwait(false)).Owner != owner.Owner) throw new ApiFault(409, "queue_conflict", "The session connection changed after removal. The message is saved for recovery.");
        return (original, removed);
    }
    private async Task SendNowDesktop(string id, string itemId, string expectedRevision, DesktopOwnerObservation owner, NativeReadScope scope, CommandContext authority, IQueueClaimCheckpoints hooks, CancellationToken ct)
    {
        var snapshot = await ReadSnapshot(id, scope, ct).ConfigureAwait(false);
        if (DesktopQueueProjection.QueueRevision(snapshot.Source, snapshot.Pending, Text(owner.Settings, "resumeState") == "resumed") != expectedRevision)
            throw new ApiFault(409, "queue_conflict", "The queue changed. Refresh it.");
        var (_, removed) = await Claim(id, itemId, owner, snapshot, expectedRevision, scope, authority, hooks, ct).ConfigureAwait(false);
        if (removed["serverSubmission"] is null) removed["serverSubmission"] = DesktopPendingInput.Convert(Element(removed["message"]));
        var current = await RequireOwner(id, scope, ct).ConfigureAwait(false); await Admit(scope, authority, ct).ConfigureAwait(false);
        await DeliverDesktop(id, current, removed, scope, authority, ct).ConfigureAwait(false);
    }
    private async Task DeliverDesktop(string id, DesktopOwnerObservation owner, JsonObject removed, NativeReadScope scope, CommandContext authority, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(owner.ActiveTurnId)) await owners!.SteerClaimedAsync(owner, removed, Verify(scope, authority, ct, owner), ct).ConfigureAwait(false);
        else
        {
            var item = removed["serverSubmission"] as JsonObject ?? throw Unknown("The saved native input is unavailable.");
            var parameters = new JsonObject { ["conversationId"] = id, ["turnStart"] = new JsonObject { ["request"] = new JsonObject { ["threadId"] = id, ["input"] = item["input"]?.DeepClone(), ["clientUserMessageId"] = item["clientUserMessageId"]?.DeepClone() }, ["context"] = new JsonObject { ["inheritThreadSettings"] = true } } };
            await owners!.StartMessageAsync(owner, parameters, Verify(scope, authority, ct, owner), ct).ConfigureAwait(false);
        }
    }
    private async Task RecoverDesktop(string id, JsonElement item, bool immediate, DesktopOwnerObservation owner, NativeReadScope scope, CommandContext authority, CancellationToken ct)
    {
        var original = (JsonObject)NativeJson.Own(item)!; var restore = original["desktopRestore"] as JsonObject; var message = restore?["message"] as JsonObject;
        if (immediate)
        {
            var input = message is not null && restore!["serverSubmission"] is null ? DesktopPendingInput.Convert(Element(message)) : (JsonObject)original.DeepClone();
            input["clientUserMessageId"] = original["recoveryClientId"]?.DeepClone() ?? input["clientUserMessageId"]?.DeepClone();
            var removed = restore is null ? new JsonObject() : (JsonObject)restore.DeepClone(); removed["serverSubmission"] = input;
            await Admit(scope, authority, ct).ConfigureAwait(false); await DeliverDesktop(id, owner, removed, scope, authority, ct).ConfigureAwait(false); return;
        }
        if (message is null) throw new ApiFault(409, "queue_recovery_unavailable", "This saved item lacks original context. Review it before sending.");
        var restored = (JsonObject)message.DeepClone(); restored["id"] = original["recoveryClientId"]?.DeepClone() ?? original["clientUserMessageId"]?.DeepClone();
        restored["submissionOptions"] = message["submissionOptions"]?.DeepClone() ?? Options(owner); var submission = Submission();
        if (restore!["serverSubmission"] is { } server)
        {
            var position = new JsonObject { ["messageId"] = original["id"]?.DeepClone() };
            Copy(restore, position, "previousMessageId", "nextMessageId"); position["serverSubmission"] = server.DeepClone(); Copy(restore, position, "preserveSerializedContext"); submission["editPosition"] = position;
        }
        restored["submission"] = submission;
        await Stage(id, owner, restored, restore["serverSubmission"] is null ? restore : null, scope, authority, ct).ConfigureAwait(false);
    }
    private static void Copy(JsonObject sourceObject, JsonObject destination, params string[] keys)
    { foreach (var key in keys) if (sourceObject.TryGetPropertyValue(key, out var value)) destination[key] = value?.DeepClone(); }
}
