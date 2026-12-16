using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.History;

namespace CodexMobile.Core.Commands;

public interface IEditMessageSource
{
    Task<EditMessagePreview> PreviewEditMessageAsync(string id, string turnId, string messageId, string epoch, CancellationToken ct);
    Task<Func<Action, Task>> PrepareEditMessageAsync(string id, EditMessageRequest request, string epoch, CancellationToken ct);
}

public sealed class EditMessage(IEditMessageSource source, CommandJournal journal, LazyHistoryIndex history)
{
    public static void Validate(string id, string turnId, string messageId) => ActivityDetailQuery.Validate(id, turnId, messageId);

    public Task<EditMessagePreview> PreviewAsync(string id, string turnId, string messageId, string epoch, CancellationToken ct)
    {
        Validate(id, turnId, messageId);
        return source.PreviewEditMessageAsync(id, turnId, messageId, epoch, ct);
    }

    public async Task<CommandResult> ExecuteAsync(string id, EditMessageRequest request, CommandContext context, CancellationToken ct)
    {
        Validate(id, request.TurnId, request.MessageId);
        if (!Guid.TryParseExact(request.OperationId, "D", out _) ||
            request.Revision.Length is 0 or > 128 ||
            !request.Revision.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_') ||
            string.IsNullOrWhiteSpace(request.Text) || request.Text.EnumerateRunes().Take(16001).Count() > 16000)
            throw ApiFault.InvalidRequest();

        var intent = JsonSerializer.SerializeToElement(new { thread = id, request }, ApiJson.Wire);
        // The edit scope distinguishes these receipts from other settings operations.
        var result = await journal.ExecuteAsync(context.Epoch + ":edit-message", request.OperationId, intent, CommandAction.Settings, async () =>
        {
            Func<Action, Task> dispatch;
            try
            {
                await context.Admit().ConfigureAwait(false);
                dispatch = await source.PrepareEditMessageAsync(id, request, context.Epoch, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not ApiFault)
            {
                throw new ApiFault(503, "edit_message_preparation_failed", "Could not verify the chat before editing. Refresh and try again.", true);
            }

            try
            {
                await dispatch(context.RequireDispatch).ConfigureAwait(false);
                return new(CommandAction.Settings);
            }
            finally
            {
                // The native history can change even if the replacement was refused or its reply was lost.
                // Run under the journal-owned work so HTTP cancellation cannot retain a stale window.
                history.Invalidate(id);
            }
        }, context.Admit, ct).ConfigureAwait(false);
        return result with { Action = CommandAction.EditMessage };
    }
}
