using System.Globalization;
using System.Text;
using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Observation;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex;

internal abstract record NativePendingQuestion(long Generation, JsonElement RequestId, string ThreadId, string TurnId);

internal sealed record NativePendingUserInput(
    long Generation, JsonElement RequestId, string ThreadId, string TurnId, string ItemId, JsonElement Questions)
    : NativePendingQuestion(Generation, RequestId, ThreadId, TurnId);

internal abstract record NativePendingConsent(
    long Generation, JsonElement RequestId, string ThreadId, string TurnId, string Prompt, string PayloadHash)
    : NativePendingQuestion(Generation, RequestId, ThreadId, TurnId)
{
    protected static bool Fields(JsonElement value, params string[] accepted)
    {
        if (value.ValueKind != JsonValueKind.Object) return false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        return value.EnumerateObject().All(field => accepted.Contains(field.Name, StringComparer.Ordinal) && names.Add(field.Name));
    }

    protected static bool Missing(JsonElement value) => value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null;

    protected static bool VisibleText(string value) =>
        !value.EnumerateRunes().Any(rune => Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or
            UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    protected static bool AbsolutePath(string value) => VisibleText(value) && value == value.Trim() &&
        (value.StartsWith('/') || value.StartsWith(@"\\", StringComparison.Ordinal) ||
            value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] is '\\' or '/');
}

internal sealed record NativePendingConfirmation(
    long Generation, JsonElement RequestId, string ThreadId, string TurnId, string Prompt, string PayloadHash, bool AllowsSession = false)
    : NativePendingConsent(Generation, RequestId, ThreadId, TurnId, Prompt, PayloadHash);

public sealed partial class NativeRpc
{
    private const string UserInputMethod = "item/tool/requestUserInput";
    private const string ConfirmationMethod = "mcpServer/elicitation/request";

    private void ObservePendingQuestion(Connection connection, string method, JsonElement id, JsonElement message)
    {
        lock (lifecycle)
        {
            if (!closed && ReferenceEquals(current, connection) && !connection.Abort.IsCancellationRequested)
                connection.Questions.Observe(connection.Generation, method, id, Field(message, "params"));
        }
    }

    // Call with the observation reset after source/epoch changes. Keep
    // tombstones within a native incarnation to ignore a retired replay.
    internal void ClearPendingQuestions()
    {
        lock (lifecycle) current?.Questions.Clear();
    }

    internal NativePendingUserInput[] PendingUserInputs(long expectedGeneration, string threadId) =>
        PendingQuestions<NativePendingUserInput>(expectedGeneration, threadId);

    internal NativePendingConsent[] PendingConsents(long expectedGeneration, string threadId) =>
        PendingQuestions<NativePendingConsent>(expectedGeneration, threadId);

    private T[] PendingQuestions<T>(long expectedGeneration, string threadId) where T : NativePendingQuestion
    {
        lock (lifecycle)
        {
            if (closed || current is not { Abort.IsCancellationRequested: false } connection ||
                connection.Generation != expectedGeneration) throw ApiFault.SourceChanged();
            return connection.Questions.Current<T>(threadId);
        }
    }

    // The response completes a server-originated request. There is no RPC
    // acknowledgement for it. The adapter verifies the exact answer separately.
    internal Task ReplyUserInputAsync(NativePendingUserInput request, string questionId, string answer,
        Action verify, CancellationToken cancellationToken)
    {
        if (request.Questions.ValueKind != JsonValueKind.Array || request.Questions.GetArrayLength() != 1 ||
            Text(Field(request.Questions[0], "id")) != questionId)
            throw PendingQuestionChanged();
        var result = new
        {
            answers = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [questionId] = new { answers = new[] { answer } }
            }
        };
        return ReplyPendingQuestionAsync(request, result, verify, cancellationToken);
    }

    internal Task ReplyConfirmationAsync(NativePendingConfirmation request, bool accept,
        Action verify, CancellationToken cancellationToken, bool rememberForSession = false)
    {
        if (rememberForSession && (!accept || !request.AllowsSession))
            throw new ApiFault(400, "invalid_answer", "Choose an offered option for this confirmation.");

        object result = rememberForSession
            ? new { action = "accept", _meta = new { persist = "session" } }
            : accept ? new { action = "accept", content = new { } } : new { action = "decline" };
        return ReplyPendingQuestionAsync(request, result, verify, cancellationToken);
    }

    private async Task ReplyPendingQuestionAsync(NativePendingQuestion request, object result,
        Action verify, CancellationToken cancellationToken)
    {
        if (mode != NativeRpcMode.Shared || !preserveUnhandledServerRequests)
            throw new ApiFault(403, "rpc_forbidden", "This connection cannot answer native questions.");

        Connection connection;
        lock (lifecycle)
        {
            if (closed || current is not { Abort.IsCancellationRequested: false } active ||
                active.Generation != request.Generation) throw ApiFault.SourceChanged();
            connection = active;
        }
        if (UsesLocalCodexLb(connection))
            await RequireCodexLbThreadAsync(request.Generation, request.ThreadId, cancellationToken).ConfigureAwait(false);
        // Passing a numeric JsonElement through the legacy canonical writer
        // can round large App Server IDs. Emit the exact typed JSON-RPC value.
        object id = request.RequestId.ValueKind == JsonValueKind.Number ? request.RequestId.GetInt64() : request.RequestId.GetString()!;
        var response = NativeJson.Serialize(new { id, result });
        if (response.Length > 32768)
            throw new ApiFault(413, "source_budget_exceeded", "The native answer exceeds the response budget.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, connection.Abort.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var dispatching = false;
        try
        {
            await WriteAsync(connection, response, deadline.Token, () =>
            {
                verify();
                lock (lifecycle)
                {
                    AssertCurrent(connection);
                    if (!connection.Questions.Claim(request)) throw PendingQuestionChanged();
                    dispatching = true;
                }
            }).ConfigureAwait(false);
        }
        catch (Exception) when (dispatching)
        {
            throw UnknownCommand();
        }
    }

    private static ApiFault PendingQuestionChanged() => new(409, "question_changed",
        "The native question was answered or changed. Refresh before responding.");

    // All calls run under the owning NativeRpc lifecycle lock.
    private sealed class PendingQuestionTracker
    {
        private const int MaximumPending = 64;
        private const int MaximumRetired = 128;
        private readonly record struct RequestKey(string? Text, long Number)
        {
            internal static RequestKey? Read(JsonElement id) => id.ValueKind switch
            {
                JsonValueKind.String when id.GetString() is { Length: > 0 and <= 128 } value => new(value, 0),
                JsonValueKind.Number when id.TryGetInt64(out var value) => new(null, value),
                _ => null
            };
        }

        private sealed class Entry(NativePendingQuestion request)
        {
            internal NativePendingQuestion Request { get; } = request;
            internal bool Dispatched { get; set; }
        }

        private readonly Dictionary<RequestKey, Entry> pending = [];
        private readonly HashSet<RequestKey> retired = [];
        private readonly Queue<RequestKey> retirementOrder = new();

        private void Retire(RequestKey key)
        {
            pending.Remove(key);
            if (!retired.Add(key)) return;
            retirementOrder.Enqueue(key);
            if (retirementOrder.Count > MaximumRetired) retired.Remove(retirementOrder.Dequeue());
        }

        internal void Clear()
        {
            foreach (var key in pending.Keys.ToArray()) Retire(key);
        }

        internal void Observe(long generation, string method, JsonElement id, JsonElement input)
        {
            var key = RequestKey.Read(id);
            if (key is null || retired.Contains(key.Value)) return;
            NativePendingQuestion? candidate = null;
            if (Text(Field(input, "threadId")) is { } threadId && Identifier(threadId) &&
                Text(Field(input, "turnId")) is { } turnId && Identifier(turnId))
                candidate = method switch
                {
                    UserInputMethod => ReadUserInput(generation, id, input, threadId, turnId),
                    ConfirmationMethod when QuestionProjection.SharedConfirmation(input) is { } confirmation =>
                        new NativePendingConfirmation(generation, id.Clone(), threadId, turnId, confirmation.Prompt,
                            Hash(input.GetRawText()), confirmation.AllowsSession),
                    FilePermissionMethod => NativePendingFilePermission.Read(generation, id, threadId, turnId, input),
                    CommandApprovalMethod => NativePendingCommandApproval.Read(generation, id, threadId, turnId, input),
                    _ => null
                };
            if (pending.TryGetValue(key.Value, out var old))
            {
                if (!SameRequest(old.Request, candidate)) Retire(key.Value);
                return;
            }
            if (candidate is not null && pending.Count < MaximumPending) pending.Add(key.Value, new(candidate));
        }

        private static NativePendingUserInput? ReadUserInput(long generation, JsonElement id, JsonElement input,
            string threadId, string turnId)
        {
            if (Field(input, "isBlocking").ValueKind != JsonValueKind.True ||
                Text(Field(input, "itemId")) is not { } itemId || !Identifier(itemId)) return null;
            var questions = Field(input, "questions");
            if (questions.ValueKind != JsonValueKind.Array || questions.GetArrayLength() != 1 || questions.GetRawText().Length > 65536 || Bytes(questions) > 65536)
                return null;
            var question = questions[0];
            // Secret answers must never enter Mobile's ordinary answer
            // draft, journal or held pending projection.
            if (Field(question, "isSecret").ValueKind is not (JsonValueKind.False or JsonValueKind.Undefined) ||
                Text(Field(question, "id")) is not { } questionId || !Identifier(questionId))
                return null;
            return new(generation, id.Clone(), threadId, turnId, itemId, questions.Clone());
        }

        private static bool SameRequest(NativePendingQuestion current, NativePendingQuestion? candidate) =>
            candidate is not null && current.ThreadId == candidate.ThreadId && current.TurnId == candidate.TurnId &&
            (current, candidate) switch
            {
                (NativePendingUserInput before, NativePendingUserInput after) =>
                    before.ItemId == after.ItemId && JsonElement.DeepEquals(before.Questions, after.Questions),
                (NativePendingConsent before, NativePendingConsent after) =>
                    before.GetType() == after.GetType() && before.PayloadHash == after.PayloadHash,
                _ => false
            };

        internal T[] Current<T>(string threadId) where T : NativePendingQuestion =>
            pending.Values.Where(entry => !entry.Dispatched && entry.Request.ThreadId == threadId)
                .Select(entry => entry.Request).OfType<T>().ToArray();

        internal bool Claim(NativePendingQuestion request)
        {
            if (RequestKey.Read(request.RequestId) is not { } key ||
                !pending.TryGetValue(key, out var entry) || !ReferenceEquals(entry.Request, request) || entry.Dispatched)
                return false;
            entry.Dispatched = true;
            return true;
        }

        internal void Observe(RpcNotification notification)
        {
            if (notification.Parameters is not { } parameters || Text(Field(parameters, "threadId")) is not { } threadId)
                return;
            if (notification.Method == "serverRequest/resolved")
            {
                if (RequestKey.Read(Field(parameters, "requestId")) is { } key &&
                    (!pending.TryGetValue(key, out var entry) || entry.Request.ThreadId == threadId)) Retire(key);
                return;
            }
            if (notification.Method is not ("turn/started" or "turn/completed" or "thread/closed")) return;
            var turnId = Text(Field(Field(parameters, "turn"), "id"));
            if (notification.Method != "thread/closed" && turnId is null) return;
            foreach (var row in pending.ToArray())
            {
                if (row.Value.Request.ThreadId != threadId) continue;
                if (notification.Method == "thread/closed" ||
                    notification.Method == "turn/completed" && row.Value.Request.TurnId == turnId ||
                    notification.Method == "turn/started" && row.Value.Request.TurnId != turnId)
                    Retire(row.Key);
            }
        }
    }
}
