using CodexMobile.Contracts;

namespace CodexMobile.Core.Attachments;

/// <summary>Storage before dispatch is a known admission failure; storage after dispatch can never prove non-delivery.</summary>
public sealed class AttachmentDispatch(AttachmentStore store)
{
    public static async Task<T> Before<T>(Func<Task<T>> work)
    {
        try { return await work().ConfigureAwait(false); }
        catch (ApiFault) { throw; }
        catch { throw new ApiFault(503, "attachment_admission_failed", "The PC could not verify or reserve the attachments before dispatch. No new message was sent. Check disk storage and retry explicitly.", true); }
    }
    public static async Task After(Func<Task> work)
    {
        try { await work().ConfigureAwait(false); }
        catch { throw new ApiFault(504, "command_outcome_unknown", "Codex may have accepted the message, but the PC could not finish saving attachment retention. Refresh and review the same operation; do not resend it.", true); }
    }
    public Task<ResolvedUpload[]> Resolve(string scope, string[] ids) => Before(() => store.ResolveAsync(scope, ids));
    public async Task<T> Retained<T>(string scope, string id, MessageRequest message, Func<Task<T>> work, AttachmentPinOrigin? origin = null)
    {
        var token = await Before(() => store.PinAsync(scope, message.AttachmentIds, id, message.OperationId, origin)).ConfigureAwait(false); T result;
        try { result = await work().ConfigureAwait(false); }
        catch (Exception error)
        {
            if (error is ApiFault { Code: not "command_outcome_unknown" }) { try { await store.UnpinAsync(scope, id, message.OperationId, token).ConfigureAwait(false); } catch { } }
            else await After(async () => { await store.RetainAsync(scope, message.AttachmentIds).ConfigureAwait(false); await store.UnpinAsync(scope, id, message.OperationId, token).ConfigureAwait(false); }).ConfigureAwait(false);
            throw;
        }
        await After(async () => { await store.RetainAsync(scope, message.AttachmentIds).ConfigureAwait(false); await store.UnpinAsync(scope, id, message.OperationId, token).ConfigureAwait(false); }).ConfigureAwait(false); return result;
    }
    public async Task<CommandAction> Enqueued(string scope, string id, MessageRequest message, Func<Task<CommandAction>> work, AttachmentPinOrigin? origin = null)
    {
        var token = await Before(() => store.PinAsync(scope, message.AttachmentIds, id, message.OperationId, origin)).ConfigureAwait(false); CommandAction action;
        try { action = await work().ConfigureAwait(false); }
        catch (Exception error)
        {
            if (error is ApiFault { Code: not "command_outcome_unknown" }) { try { await store.UnpinAsync(scope, id, message.OperationId, token).ConfigureAwait(false); } catch { } }
            throw;
        }
        await After(async () =>
        {
            await store.ConfirmPinAsync(scope, id, message.OperationId, token).ConfigureAwait(false);
            if (action is CommandAction.Send or CommandAction.Steer) { await store.RetainAsync(scope, message.AttachmentIds).ConfigureAwait(false); await store.UnpinAsync(scope, id, message.OperationId, token).ConfigureAwait(false); }
        }).ConfigureAwait(false); return action;
    }
}
