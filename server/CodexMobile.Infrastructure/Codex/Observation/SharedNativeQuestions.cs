using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Observation;

public sealed partial class SharedNativeQuestions(NativeSourceContext context, NativeRpc rpc, NativeStoredContext stored)
{
    internal const string IdPrefix = "native-user-input:";
    private const string SessionApprovalChoice = "Allow for this session";


    internal static bool WaitingForPrompt(JsonElement thread) => WaitingForInput(thread) || WaitingForApproval(thread);
    private static bool WaitingForInput(JsonElement thread) => HasActiveFlag(thread, "waitingOnUserInput");
    internal static bool WaitingForApproval(JsonElement thread) => HasActiveFlag(thread, "waitingOnApproval");

    private static bool HasActiveFlag(JsonElement thread, string name)
    {
        var status = Field(thread, "status");
        var flags = Field(status, "activeFlags");
        return Text(Field(status, "type")) == "active" && flags.ValueKind == JsonValueKind.Array &&
            flags.EnumerateArray().Any(flag => Text(flag) == name);
    }

    internal PendingQuestion[] Pending(string threadId, string turnId, NativeReadScope scope, JsonElement thread)
    {
        context.Check(scope);
        var questions = new List<PendingQuestion>();
        if (WaitingForInput(thread))
            questions.AddRange(rpc.PendingUserInputs(scope.Generation, threadId).Where(request => request.TurnId == turnId)
                .Select(request => Project(request, scope).Prompt).OfType<PendingQuestion>());
        if (WaitingForApproval(thread))
            questions.AddRange(rpc.PendingConsents(scope.Generation, threadId).Where(request => request.TurnId == turnId)
                .Select(request => ProjectConsent(request, scope)));
        context.Check(scope);
        return questions.ToArray();
    }

    internal async Task ObserveAsync(string threadId, string turnId, CommandContext authority, CancellationToken ct)
    {
        var scope = context.Capture(authority.Epoch);
        await context.RequireAsync(scope, ct).ConfigureAwait(false);
        var thread = await RequireWaitingAsync(threadId, turnId, scope, ct).ConfigureAwait(false);
        await authority.Admit().ConfigureAwait(false);
        if (Pending(threadId, turnId, scope, thread).Length != 0) return;

        // Loaded-thread resume subscribes this native client. Supply no writer
        // settings and start no turn. A following GET only reads the pending state.
        var response = await context.CommandAsync(scope, NativeCommand.ResumeThread,
            new { threadId, excludeTurns = true }, authority.RequireDispatch, ct).ConfigureAwait(false);
        if (Text(Field(Field(response, "thread"), "id")) != threadId) throw Changed();
        await RequireWaitingAsync(threadId, turnId, scope, ct).ConfigureAwait(false);
        await authority.Admit().ConfigureAwait(false);
    }

    internal async Task AnswerAsync(string threadId, AnswerRequest answer, NativeReadScope scope,
        CommandContext authority, CancellationToken ct)
    {
        var thread = await RequireWaitingAsync(threadId, answer.TurnId, scope, ct).ConfigureAwait(false);
        if (QuestionAnswerRules.IsSharedNativeConsent(answer.QuestionId))
        {
            if (!WaitingForApproval(thread)) throw Changed();
            await AnswerConsentAsync(threadId, answer, scope, thread, authority, ct).ConfigureAwait(false);
            return;
        }
        if (!WaitingForInput(thread)) throw Changed();
        if (Pending(threadId, answer.TurnId, scope, thread).Length > 12) throw Changed();
        var eligible = rpc.PendingUserInputs(scope.Generation, threadId)
            .Where(candidate => candidate.TurnId == answer.TurnId)
            .Select(candidate => (Request: candidate, Projection: Project(candidate, scope)))
            .Where(candidate => candidate.Projection.Prompt is not null).ToArray();
        var request = eligible.FirstOrDefault(candidate => candidate.Projection.Prompt?.Id == answer.QuestionId);
        if (request.Projection.Prompt is not { } prompt || request.Projection.Key is not { } questionKey) throw Changed();
        if (string.IsNullOrWhiteSpace(answer.Answer) || prompt.ChoicesOnly && !prompt.Options.Contains(answer.Answer, StringComparer.Ordinal))
            throw new ApiFault(400, "invalid_answer", "Choose an offered option for this question.");

        await context.RequireAsync(scope, ct).ConfigureAwait(false);
        await authority.Admit().ConfigureAwait(false);
        await rpc.ReplyUserInputAsync(request.Request, questionKey, answer.Answer,
            () => { context.Check(scope); authority.RequireDispatch(); }, ct).ConfigureAwait(false);

        // A resolved notification can also mean that Desktop answered or the turn
        // ended. Only the exact persisted answer confirms the requested outcome.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            do
            {
                context.Check(scope);
                string? observed;
                try
                {
                    observed = await stored.ReadUserInputAnswerAsync(threadId, thread, answer.TurnId,
                        request.Request.ItemId, request.Request.Questions[0], deadline.Token).ConfigureAwait(false);
                }
                catch (IOException) { observed = null; }
                context.Check(scope);
                if (observed is not null)
                {
                    if (observed == answer.Answer) return;
                    break;
                }
                await Task.Delay(TimeSpan.FromMilliseconds(120), deadline.Token).ConfigureAwait(false);
            } while (!deadline.IsCancellationRequested);
        }
        catch (Exception error) when (error is ApiFault or OperationCanceledException or UnauthorizedAccessException or JsonException) { }
        throw new ApiFault(504, "command_outcome_unknown", "The native answer could not be confirmed. Check the conversation before trying again.");
    }

    private async Task AnswerConsentAsync(string threadId, AnswerRequest answer, NativeReadScope scope,
        JsonElement thread, CommandContext authority, CancellationToken ct)
    {
        if (Pending(threadId, answer.TurnId, scope, thread).Length > 12) throw Changed();
        var pending = rpc.PendingConsents(scope.Generation, threadId).FirstOrDefault(candidate =>
            candidate.TurnId == answer.TurnId && ConsentId(candidate, scope) == answer.QuestionId);
        if (pending is null) throw Changed();
        if (!ConsentChoices(pending).Contains(answer.Answer, StringComparer.Ordinal))
            throw new ApiFault(400, "invalid_answer", "Choose an offered option for this confirmation.");

        await context.RequireAsync(scope, ct).ConfigureAwait(false);
        await authority.Admit().ConfigureAwait(false);
        void Verify() { context.Check(scope); authority.RequireDispatch(); }
        var accept = answer.Answer != "Decline";
        await (pending switch
        {
            NativePendingFilePermission file => rpc.ReplyFilePermissionAsync(file, accept, Verify, ct),
            NativePendingCommandApproval command => rpc.ReplyCommandApprovalAsync(command, answer.Answer, Verify, ct),
            NativePendingConfirmation confirmation => rpc.ReplyConfirmationAsync(confirmation, accept, Verify, ct,
                rememberForSession: answer.Answer == SessionApprovalChoice),
            _ => throw Changed()
        }).ConfigureAwait(false);

        // A concurrent Desktop reply can win. App Server broadcasts identical
        // closure either way and exposes neither the winning choice nor its client.
        throw new ApiFault(504, "command_outcome_unknown", "Codex did not confirm the choice that resolved this request. Check the conversation in Codex Desktop.");
    }

    private async Task<JsonElement> RequireWaitingAsync(string threadId, string turnId, NativeReadScope scope, CancellationToken ct)
    {
        var thread = await NativeThreadReads.Metadata(context, scope, threadId, ct).ConfigureAwait(false);
        SubagentProjection.RequireWritable(thread);
        if (!WaitingForPrompt(thread) || Field(thread, "ephemeral").ValueKind == JsonValueKind.True) throw Changed();
        var latest = await context.ReadAsync(scope, "thread/turns/list",
            new { threadId, limit = 1, sortDirection = "desc", itemsView = "summary" }, ct).ConfigureAwait(false);
        var rows = Field(latest, "data");
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 1 || Text(Field(rows[0], "id")) != turnId ||
            Text(Field(rows[0], "status")) != "inProgress") throw Changed();
        return thread;
    }

    private static string[] ConsentChoices(NativePendingConsent request) => request switch
    {
        NativePendingFilePermission => ["Allow for this turn", "Decline"],
        NativePendingCommandApproval command => ["Allow once", command.RejectionChoice],
        NativePendingConfirmation { AllowsSession: true } => ["Allow once", SessionApprovalChoice, "Decline"],
        _ => ["Allow once", "Decline"]
    };

    private static string ConsentId(NativePendingConsent request, NativeReadScope scope) =>
        (request switch
        {
            NativePendingFilePermission => QuestionAnswerRules.FilePermissionPrefix,
            NativePendingCommandApproval => QuestionAnswerRules.CommandApprovalPrefix,
            _ => QuestionAnswerRules.SharedConfirmationPrefix
        }) +
        Hash(new { scope.Epoch, scope.Generation, scope.Version, request.ThreadId, request.TurnId,
            requestId = request.RequestId.GetRawText(), request.PayloadHash });

    private static PendingQuestion ProjectConsent(NativePendingConsent request, NativeReadScope scope) =>
        new(ConsentId(request, scope), request.TurnId, request.Prompt, ConsentChoices(request), null) { ChoicesOnly = true };

    private static (PendingQuestion? Prompt, string? Key) Project(NativePendingUserInput request, NativeReadScope scope)
    {
        var question = request.Questions[0];
        var key = Text(Field(question, "id"));
        var text = Text(Field(question, "question"));
        if (key is null || string.IsNullOrWhiteSpace(text) || Encoding.UTF8.GetByteCount(text) > 2048) return default;
        var rawOptions = Field(question, "options");
        var other = Field(question, "isOther");
        if (other.ValueKind is not (JsonValueKind.False or JsonValueKind.True or JsonValueKind.Undefined) ||
            rawOptions.ValueKind != JsonValueKind.Array || rawOptions.GetArrayLength() is < 1 or > 12) return default;
        var choices = new List<string>();
        foreach (var item in rawOptions.EnumerateArray())
        {
            var label = Text(Field(item, "label"));
            if (string.IsNullOrWhiteSpace(label) || Encoding.UTF8.GetByteCount(label) > 512 || choices.Contains(label, StringComparer.Ordinal))
                return default;
            choices.Add(label);
        }
        var id = IdPrefix + Hash(new { scope.Epoch, scope.Generation, scope.Version, request.ThreadId, request.TurnId, request.ItemId, request.RequestId, key });
        return (new(id, request.TurnId, text, choices.ToArray(), null) { ChoicesOnly = other.ValueKind != JsonValueKind.True }, key);
    }

    private static ApiFault Changed() => new(409, "question_changed", "The live question changed. Refresh before responding.");
}
