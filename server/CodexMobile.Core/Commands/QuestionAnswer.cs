using System.Globalization;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.History;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Commands;

public interface IQuestionAnswerSource
{
    Task AnswerAsync(string id, AnswerRequest request, CommandContext context, CancellationToken ct);
}

public static class QuestionAnswerRules
{
    public const string ConfirmationPrefix = "mcp-confirmation:";
    public const string SharedConfirmationPrefix = ConfirmationPrefix + "native:";
    public const string FilePermissionPrefix = "native-file-permission:";
    public const string CommandApprovalPrefix = "native-command-approval:";

    public static bool IsSharedNativeConsent(string questionId) =>
        questionId.StartsWith(SharedConfirmationPrefix, StringComparison.Ordinal) ||
        IsNativeApproval(questionId);

    public static bool IsConsent(string questionId) =>
        questionId.StartsWith(ConfirmationPrefix, StringComparison.Ordinal) ||
        IsNativeApproval(questionId);

    private static bool IsNativeApproval(string questionId) =>
        questionId.StartsWith(FilePermissionPrefix, StringComparison.Ordinal) ||
        questionId.StartsWith(CommandApprovalPrefix, StringComparison.Ordinal);

    public static PendingQuestion Validate(QuestionPage page, AnswerRequest request)
    {
        static bool Space(char c) => c is '\u0009' or '\u000a' or '\u000b' or '\u000c' or '\u000d' or '\u0020' or '\u00a0' or '\ufeff' or '\u2028' or '\u2029' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;
        if (request.Answer.Length > 4000 || request.Answer.All(Space)) throw new ApiFault(400, "invalid_answer", "Enter an answer of up to 4000 characters.");
        var question = page.Questions.FirstOrDefault(value => value.Id == request.QuestionId) ?? throw new ApiFault(404, "question_unavailable", "This question is no longer in the current reading window. Refresh the chat.");
        if (question.TurnId != request.TurnId) throw new ApiFault(409, "question_changed", "This question changed. Refresh it before answering.");
        if (question.Answer is not null) throw new ApiFault(409, "question_already_answered", "This question already has an answer. Refresh the chat.");
        if (!page.CanAnswer) throw new ApiFault(409, "desktop_owner_unavailable", string.IsNullOrEmpty(page.UnavailableReason) ? "Open this chat in Codex Desktop before answering." : page.UnavailableReason);
        return question;
    }
    public static string Text(PendingQuestion question, string answer) => "<send_user_message_question_reply>\n" +
        LegacyJson.Stringify(JsonSerializer.SerializeToElement(new[] { new { questionItemId = question.Id, question = question.Question, answer } }, ApiJson.Wire)) + "\n</send_user_message_question_reply>";
}

/// <summary>Explicit answers use the same ordered legacy intent and durable device-scoped journal.</summary>
public sealed class QuestionAnswer(IQuestionAnswerSource source, CommandJournal journal)
{
    public static void Validate(string id, AnswerRequest request)
    {
        ActivityDetailQuery.Validate(id, request.TurnId, request.QuestionId);
        OperationIdentifier.Validate(request.OperationId);
        if (request.Answer.EnumerateRunes().Count() is < 1 or > 4000) throw ApiFault.InvalidRequest();
    }
    public async Task<CommandResult> ExecuteAsync(string id, AnswerRequest request, JsonElement normalizedBody, CommandContext context, CancellationToken ct)
    {
        Validate(id, request);
        var fields = new Dictionary<string, string>(StringComparer.Ordinal) { ["operationId"] = request.OperationId, ["questionId"] = request.QuestionId, ["turnId"] = request.TurnId, ["answer"] = request.Answer };
        if (normalizedBody.ValueKind != JsonValueKind.Object || normalizedBody.EnumerateObject().Count() != 4) throw ApiFault.InvalidRequest();
        foreach (var field in normalizedBody.EnumerateObject())
            if (!fields.Remove(field.Name, out var expected) || field.Value.ValueKind != JsonValueKind.String || field.Value.Deserialize<string>(ApiJson.Wire) != expected) throw ApiFault.InvalidRequest();
        // Keep the supplied field order: the old route hashes {...body} after its prefix.
        var raw = LegacyJson.Stringify(normalizedBody); using var payload = JsonDocument.Parse("{\"thread\":" + JsonSerializer.Serialize(id, ApiJson.Wire) + ",\"kind\":\"answer\"," + raw[1..]);
        return await journal.ExecuteAsync(context.Scope, request.OperationId, payload.RootElement, CommandAction.Answer, async () =>
        {
            await context.Admit().ConfigureAwait(false);
            await source.AnswerAsync(id, request, context, CancellationToken.None).ConfigureAwait(false);
            return new(CommandAction.Answer);
        }, context.Admit, ct).ConfigureAwait(false);
    }
}
