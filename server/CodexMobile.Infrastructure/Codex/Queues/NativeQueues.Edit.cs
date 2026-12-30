using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Queues;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;
using static CodexMobile.Infrastructure.Codex.Composer.NativeMessageInput;

namespace CodexMobile.Infrastructure.Codex.Queues;

public sealed partial class NativeQueues
{
    private async Task MutateDesktop(string id, QueueMutationRequest input, JsonElement thread, DesktopOwnerObservation owner, NativeReadScope scope, CommandContext authority, IQueueClaimCheckpoints? hooks, CancellationToken ct)
    {
        var snapshot = await ReadSnapshot(id, scope, ct).ConfigureAwait(false); var page = DesktopQueueProjection.Project(id, snapshot.Source, snapshot.Pending, Text(owner.Settings, "resumeState") == "resumed", Context(thread), clock);
        if (page.Revision != input.ExpectedRevision) throw new ApiFault(409, "queue_conflict", "The queue changed. Refresh before editing.");
        if (input.ItemId is not { } itemId) throw new ApiFault(400, "invalid_request", "A queued message identity is required.");
        var shown = page.Items.FirstOrDefault(row => row.Id == itemId);
        if (shown is null || shown.State != "queued") throw new ApiFault(409, "queue_item_unavailable", "This message is no longer waiting.");
        if (input.Action == "remove")
        {
            await Admit(scope, authority, ct).ConfigureAwait(false);
            await RequireDesktopQueueRevisionAsync(id, owner, input.ExpectedRevision, scope, ct).ConfigureAwait(false);
            if (await owners!.ClaimAsync(owner, itemId, Verify(scope, authority, ct, owner), ct).ConfigureAwait(false) is null) throw new ApiFault(409, "queue_item_unavailable", "The message was already removed.");
            return;
        }
        if (input.Action is not ("edit" or "move" or "send_now") || hooks is null) throw new ApiFault(400, "invalid_request", "Unsupported queue action.");
        if (input.Action == "send_now") { await SendNowDesktop(id, itemId, input.ExpectedRevision, owner, scope, authority, hooks, ct).ConfigureAwait(false); return; }
        if (input.Action == "edit" && (shown.Editable != true || input.Text is null || Trim(input.Text).Length == 0)) throw new ApiFault(409, "queue_edit_unavailable", "Only complete plain text can be edited here.");
        if (input.Action == "move" && (!NativeQueueProjection.HasCompleteOrder(snapshot.Source) || snapshot.Pending.GetArrayLength() != 0 || input.Index is null || input.Index < 0 || input.Index >= page.Items.Length)) throw new ApiFault(409, "queue_conflict", "Wait for pending submissions before reordering the complete queue.");
        var (original, removed) = await Claim(id, itemId, owner, snapshot, input.ExpectedRevision, scope, authority, hooks, ct).ConfigureAwait(false);
        var ids = NativeQueueProjection.Source(snapshot.Source).Select(row => NativeReadJson.Text(Field(row, "id"))!).ToList();
        if (input.Action == "move") { ids.Remove(itemId); ids.Insert(input.Index!.Value, itemId); }
        var position = ids.IndexOf(itemId); var message = (JsonObject)removed["message"]!; var restored = (JsonObject)message.DeepClone();
        restored["id"] = input.OperationId; restored["clientUserMessageId"] = input.OperationId; restored["submissionOptions"] = message["submissionOptions"]?.DeepClone() ?? Options(owner);
        var submission = Submission();
        if (removed["serverSubmission"] is { } native)
        {
            var edit = new JsonObject { ["messageId"] = original["id"]?.DeepClone(), ["previousMessageId"] = position > 0 ? ids[position - 1] : null, ["nextMessageId"] = position + 1 < ids.Count ? ids[position + 1] : null, ["serverSubmission"] = native.DeepClone() };
            Copy(removed, edit, "preserveSerializedContext"); submission["editPosition"] = edit;
        }
        restored["submission"] = submission;
        if (input.Action == "edit")
        {
            restored["text"] = input.Text; var context = restored["context"] as JsonObject ?? new JsonObject(); context["prompt"] = input.Text; restored["context"] = context;
            if (removed["serverSubmission"] is JsonObject server)
            {
                var edited = (JsonObject)server.DeepClone(); edited["input"] = NativeQueueProjection.Edit(Element(server["input"]), input.Text!, Context(thread)); ((JsonObject)submission["editPosition"]!)["serverSubmission"] = edited;
            }
        }
        var replacement = new JsonObject { ["id"] = input.OperationId, ["clientUserMessageId"] = input.OperationId, ["input"] = input.Action == "edit" ? NativeQueueProjection.Edit(Element(original["input"]), input.Text!) : original["input"]?.DeepClone() };
        await hooks.ReplacingAsync(Element(replacement)).ConfigureAwait(false);
        await Stage(id, owner, restored, removed["serverSubmission"] is null ? removed : null, scope, authority, ct).ConfigureAwait(false);
    }
}
