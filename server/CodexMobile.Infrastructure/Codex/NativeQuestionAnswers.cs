using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Observation;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Subagents;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Only the shared native message engine supplies this port; consent never uses it.</summary>
public interface INativeAnswerSender
{
    Task SendAnswerAsync(string id, string turnId, string operationId, string text, string epoch, Func<Task> admit, Action verify, CancellationToken ct);
}

public sealed class NativeQuestionAnswers(NativeSourceContext source, IQuestionSource questions, INativeConsentOwner? owners = null, INativeAnswerSender? sender = null,
    Action<string, string>? invalidate = null, SharedNativeQuestions? sharedInput = null) : IQuestionAnswerSource, IAsyncDisposable
{
    private readonly NativeActionLifetime actions = new();
    public Task AnswerAsync(string id, AnswerRequest request, CommandContext authority, CancellationToken ct) => actions.Run(async owned =>
    {
        QuestionAnswer.Validate(id, request); var scope = source.Capture(authority.Epoch); invalidate?.Invoke(id, scope.Epoch);
        await source.RequireAsync(scope, owned).ConfigureAwait(false);
        if (request.QuestionId.StartsWith(SharedNativeQuestions.IdPrefix, StringComparison.Ordinal) ||
            QuestionAnswerRules.IsSharedNativeConsent(request.QuestionId))
        {
            if (sharedInput is null) throw new ApiFault(501, "not_supported", "Native question answers are unavailable.");
            try { await sharedInput.AnswerAsync(id, request, scope, authority, owned).ConfigureAwait(false); }
            finally { invalidate?.Invoke(id, scope.Epoch); }
            return true;
        }
        var metadata = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false); SubagentProjection.RequireWritable(metadata);
        if (!request.QuestionId.StartsWith(QuestionAnswerRules.ConfirmationPrefix, StringComparison.Ordinal))
        {
            var question = QuestionAnswerRules.Validate(await questions.QuestionsAsync(id, scope.Epoch, owned).ConfigureAwait(false), request);
            if (sender is null) throw new ApiFault(501, "not_supported", "Ordinary answer delivery has not been composed for this migration candidate.");
            await source.RequireAsync(scope, owned).ConfigureAwait(false); await authority.Admit().ConfigureAwait(false);
            await sender.SendAnswerAsync(id, question.TurnId, request.OperationId, QuestionAnswerRules.Text(question, request.Answer), scope.Epoch, authority.Admit, () => { source.Check(scope); authority.RequireDispatch(); }, owned).ConfigureAwait(false);
            invalidate?.Invoke(id, scope.Epoch); return true;
        }
        if (owners is null) throw new ApiFault(501, "not_supported", "MCP confirmations are unavailable on this session connection.");
        var owner = await owners.OwnerAsync(id, scope, metadata, owned).ConfigureAwait(false); var pending = await owners.FreshPendingAsync(id, owned).ConfigureAwait(false); source.Check(scope);
        JsonNode? selected = null; PendingQuestion? prompt = null;
        foreach (var item in pending.Requests)
        {
            if (item is null) continue;
            using var document = JsonDocument.Parse(NativeJson.Serialize(item), new JsonDocumentOptions { MaxDepth = 128 });
            var candidate = QuestionProjection.Confirmation(id, scope.Epoch, pending.Owner, document.RootElement);
            if (candidate?.Id != request.QuestionId) continue; selected = item.DeepClone(); prompt = candidate; break;
        }
        if (prompt is null) throw new ApiFault(409, "question_changed", "This confirmation was answered or changed. Refresh before responding.");
        if (prompt.TurnId != request.TurnId) throw new ApiFault(409, "question_changed", "This confirmation belongs to another turn. Refresh before responding.");
        if (!prompt.Options.Contains(request.Answer, StringComparer.Ordinal)) throw new ApiFault(400, "invalid_answer", "Choose an offered option for this confirmation.");
        await source.RequireAsync(scope, owned).ConfigureAwait(false); await authority.Admit().ConfigureAwait(false);
        void Verify()
        {
            source.Check(scope); authority.RequireDispatch();
            if (!owner.IsCurrent || pending.Owner != owner.Owner || !pending.IsCurrent) throw ApiFault.SourceChanged();
        }
        Verify(); var requestId = selected is JsonObject fields && fields.TryGetPropertyValue("id", out var nativeId) ? nativeId?.DeepClone() : null;
        if (requestId is not JsonValue || !ValidRequestId(requestId)) throw new ApiFault(409, "question_changed", "The current confirmation has no supported request identity.");
        var action = request.Answer is "Allow once" or "Allow always" ? "accept" : "decline";
        await owners.ReplyAsync(owner, pending, requestId, new() { ["action"] = action, ["content"] = action == "accept" ? new JsonObject() : null, ["_meta"] = request.Answer == "Allow always" ? new JsonObject { ["persist"] = "always" } : null }, Verify, owned).ConfigureAwait(false);
        // After a possible write, failed/changed readback is uncertainty, never
        // proof that the original consent can be resent.
        try
        {
            var after = await owners.FreshPendingAsync(id, owned).ConfigureAwait(false); source.Check(scope);
            if (after.Owner != pending.Owner || !after.IsCurrent || after.Requests.Any(item => item is JsonObject row && row.TryGetPropertyValue("id", out var current) && JsonNode.DeepEquals(current, requestId))) throw Unknown();
        }
        catch { throw Unknown(); }
        invalidate?.Invoke(id, scope.Epoch); return true;
    }, ct);
    private static bool ValidRequestId(JsonNode value)
    {
        using var document = JsonDocument.Parse(NativeJson.Serialize(value)); var id = document.RootElement;
        return id.ValueKind == JsonValueKind.String || id.ValueKind == JsonValueKind.Number && double.IsFinite(id.GetDouble());
    }
    private static ApiFault Unknown() => new(504, "command_outcome_unknown", "The confirmation response has not been confirmed. Refresh the session before retrying.");
    public ValueTask DisposeAsync() => actions.DisposeAsync();
}
