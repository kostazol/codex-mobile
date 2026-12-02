using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Observation;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Observation;

public sealed class NativeQuestions : IQuestionSource, IAsyncDisposable
{
    private readonly NativeSourceContext context;
    private readonly IThreadObservations observations;
    private readonly TimeProvider clock;
    private readonly INativeReadOwner? owners;
    private readonly SharedNativeQuestions? sharedInput;
    private readonly NativeReadCache<QuestionPage> reads;
    public NativeQuestions(NativeSourceContext context, IThreadObservations observations, TimeProvider clock, INativeReadOwner? owners = null,
        SharedNativeQuestions? sharedInput = null)
    {
        this.context = context; this.observations = observations; this.clock = clock; this.owners = owners; this.sharedInput = sharedInput;
        reads = new(context, clock, 4, TimeSpan.FromSeconds(5),
            static (original, copy) => copy with { FromSeparateDesktopHistory = original.FromSeparateDesktopHistory });
    }
    public Task<QuestionPage> QuestionsAsync(string id, string epoch, CancellationToken ct)
    { QuestionQuery.Validate(id); return reads.ReadAsync(id, epoch, (scope, token) => Read(id, scope, token), ct); }

    internal Func<PendingQuestion, string?>? CaptureNativePushIdentity(string id, NativeReadScope scope) =>
        sharedInput is { } input ? question => input.CurrentPushEventId(id, question, scope) : null;

    public async Task ObserveQuestionsAsync(string id, string turnId, CommandContext authority, CancellationToken ct)
    {
        if (sharedInput is null) throw new ApiFault(501, "not_supported", "Native question observation is unavailable.");
        try { await sharedInput.ObserveAsync(id, turnId, authority, ct).ConfigureAwait(false); }
        finally { Invalidate(id); }
    }
    private async Task<NativeReadResult<QuestionPage>> Read(string id, NativeReadScope scope, CancellationToken ct)
    {
        var metadata = await NativeThreadReads.Metadata(context, scope, id, ct).ConfigureAwait(false); var child = SubagentProjection.IsSubagent(metadata);
        var owner = owners is null ? null : await owners.OwnerAsync(id, scope, metadata, ct).ConfigureAwait(false);
        if (owner is null)
        {
            var externalPhase = owners is null ? null : await owners.ExternalPhaseAsync(id, scope, metadata, null, ct).ConfigureAwait(false);
            if (externalPhase == "idle")
                return new(NoPendingSeparateDesktopQuestions(id), Cacheable: false);
            if (externalPhase is not null)
                return new(await SeparateDesktop(id, scope, metadata, ct).ConfigureAwait(false), Cacheable: false);
            return new(await Session(id, scope, metadata, child, ct).ConfigureAwait(false), Cacheable: false);
        }
        var guard = NativeThreadReads.Guard(owner)!;
        if (!child)
        {
            try
            {
                var pending = await owners!.PendingAsync(id, ct).ConfigureAwait(false); context.Check(scope); guard();
                using var pendingDocument = JsonDocument.Parse(NativeJson.Serialize(pending.Requests), new JsonDocumentOptions { MaxDepth = 128 }); var confirmations = pendingDocument.RootElement.EnumerateArray().Select(request => QuestionProjection.Confirmation(id, scope.Epoch, pending.Owner, request)).Where(value => value is not null).Cast<PendingQuestion>().ToArray();
                if (confirmations.Length != 0)
                {
                    void Verify() { guard(); if (!pending.IsCurrent) throw ApiFault.SourceChanged(); }
                    Verify(); var overflow = confirmations.Length > 12;
                    return new(QuestionProjection.Page(id, confirmations.TakeLast(12).ToArray(), overflow, !overflow, overflow ? "Too many pending requests. Review them before answering." : null, Now), Verify);
                }
            }
            catch (OperationCanceledException) { throw; } catch (ApiFault error) when (error.Code == "source_changed") { throw; } catch { context.Check(scope); guard(); }
        }
        var source = await context.ReadAsync(scope, "thread/turns/list", new { threadId = id, limit = 10, sortDirection = "desc", itemsView = "summary" }, ct).ConfigureAwait(false); long acquired = Bytes(source); Budget(acquired);
        var turns = NativeThreadReads.Rows(source, "question_source_invalid", "Codex supplied unavailable question turns."); var canAnswer = false; string? ownerTurnId = null;
        string? reason = child ? "Subagent chats are read-only in Mobile." : null;
        if (!child)
        {
            try { var current = await owners!.OwnerAsync(id, scope, metadata, ct).ConfigureAwait(false); canAnswer = current is not null && DesktopStatusProjection.Text(current.Settings["resumeState"]) == "resumed"; ownerTurnId = current?.ActiveTurnId; }
            catch (OperationCanceledException) { throw; } catch (ApiFault error) when (error.Code == "source_changed") { throw; } catch { context.Check(scope); reason = "Open this chat in Codex Desktop before answering."; }
        }
        var phase = observations.Observed().FirstOrDefault(thread => thread.Id == id)?.Phase;
        var active = ownerTurnId is not null ? turns.FirstOrDefault(turn => Text(Field(turn, "id")) == ownerTurnId) : phase == "idle" ? default : phase is "running" or "waiting" ? turns.FirstOrDefault() : turns.FirstOrDefault(turn => Text(Field(turn, "status")) == "inProgress");
        var incomplete = false; var items = Array.Empty<JsonElement>(); var turnId = Text(Field(active, "id"));
        if (active.ValueKind != JsonValueKind.Undefined)
        {
            if (turnId is null) throw new ApiFault(502, "question_source_invalid", "Codex supplied an unavailable active question turn.");
            var leading = await context.ReadAsync(scope, "thread/items/list", new { threadId = id, turnId, limit = 30, sortDirection = "asc" }, ct).ConfigureAwait(false); acquired += Bytes(leading); Budget(acquired);
            var head = NativeThreadReads.Rows(leading, "question_source_invalid", "Codex supplied unavailable question items."); TimelineProjection.ValidateTurnScope(turnId, head); var pages = new List<JsonElement[]> { head }; HashSet<object>? safe = null; incomplete = UsageProjection.Truthy(Field(leading, "nextCursor"));
            if (incomplete)
            {
                var tail = await context.ReadAsync(scope, "thread/items/list", new { threadId = id, turnId, limit = 20, sortDirection = "desc" }, ct).ConfigureAwait(false); acquired += Bytes(tail); Budget(acquired);
                var last = NativeThreadReads.Rows(tail, "question_source_invalid", "Codex supplied unavailable question items."); TimelineProjection.ValidateTurnScope(turnId, last); pages.Add(last.Reverse().ToArray());
                var leadingIds = head.Select(row => HistoryProjection.ItemKey(LiveActivityProjection.Item(row))).ToHashSet(); incomplete = !last.Any(row => leadingIds.Contains(HistoryProjection.ItemKey(LiveActivityProjection.Item(row))));
                if (incomplete) safe = last.Select(row => HistoryProjection.ItemKey(LiveActivityProjection.Item(row))).ToHashSet();
            }
            var relevant = pages.SelectMany(page => page).Select(LiveActivityProjection.Item).Where(Relevant).ToArray(); var sourceIds = relevant.Select(HistoryProjection.ItemKey).ToHashSet(); var summary = Field(active, "items");
            if (UsageProjection.Truthy(summary) && summary.ValueKind != JsonValueKind.Array) throw new ApiFault(502, "question_source_invalid", "Codex supplied unavailable summary questions.");
            var merged = new Dictionary<object, JsonElement>(); foreach (var item in (summary.ValueKind == JsonValueKind.Array ? summary.EnumerateArray().Where(item => !sourceIds.Contains(HistoryProjection.ItemKey(item))) : []).Concat(relevant)) merged[HistoryProjection.ItemKey(item)] = item;
            items = merged.Values.Where(item => !Form(item) || safe is null || safe.Contains(HistoryProjection.ItemKey(item))).ToArray();
        }
        canAnswer &= active.ValueKind != JsonValueKind.Undefined; if (!canAnswer) reason ??= active.ValueKind != JsonValueKind.Undefined ? "Open this chat in Codex Desktop before answering." : "There is no current active question turn.";
        context.Check(scope); guard(); return new(QuestionProjection.Project(id, turnId is not null ? [Turn(turnId, items)] : [], canAnswer, reason, incomplete, Now), guard);
    }
    private async Task<QuestionPage> SeparateDesktop(string id, NativeReadScope scope, JsonElement metadata, CancellationToken ct)
    {
        var turnId = await NativeThreadReads.LatestTurnId(context, scope, id, ct).ConfigureAwait(false);
        if (turnId is null) throw DesktopCompatibilityFault.ExternalQuestions();

        var (newest, older, truncated) = await ReadSeparateDesktopHistoryAsync(id, turnId, scope, ct).ConfigureAwait(false);
        // An empty history window can race with the completion of this same turn.
        var phase = await owners!.ExternalPhaseAsync(id, scope, metadata, turnId, ct).ConfigureAwait(false);
        if (phase == "idle") return NoPendingSeparateDesktopQuestions(id);
        if (phase is not ("running" or "waiting")) throw DesktopCompatibilityFault.ExternalQuestions();
        QuestionPage Project(IEnumerable<JsonElement> descending, bool partial)
        {
            // Include every newer committed reply to any question in the window.
            var items = descending.Reverse().Where(item => Relevant(item) && (!Form(item) || Text(Field(item, "delivery")) == "async")).ToArray();
            return QuestionProjection.Project(id, [Turn(turnId, items)], false, "Answer this question in Codex Desktop.", partial, Now);
        }
        QuestionPage page;
        try { page = Project(newest.Concat(older), truncated); }
        catch (ApiFault error) when (older.Length != 0 && error.Code == "source_budget_exceeded") { page = Project(newest, true); }
        return page.Questions.Length != 0 ? page with { FromSeparateDesktopHistory = true } : throw DesktopCompatibilityFault.ExternalQuestions();
    }

    private async Task<(JsonElement[] Newest, JsonElement[] Older, bool Truncated)> ReadSeparateDesktopHistoryAsync(string id, string turnId, NativeReadScope scope, CancellationToken ct)
    {
        const int limit = 30;
        static bool NoCursor(JsonElement cursor) => cursor.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;
        JsonElement[] ReadItems(JsonElement source)
        {
            var rows = NativeThreadReads.Rows(source, "question_source_invalid", "Codex supplied unavailable question items.");
            if (rows.Length > limit || rows.Any(row => Text(Field(row, "turnId")) != turnId))
                throw DesktopCompatibilityFault.ExternalQuestions();
            return rows.Select(LiveActivityProjection.Item).ToArray();
        }

        var source = await context.ReadAsync(scope, "thread/items/list", new { threadId = id, turnId, limit, sortDirection = "desc" }, ct).ConfigureAwait(false);
        var bytes = Bytes(source);
        Budget(bytes);
        var newest = ReadItems(source);
        var next = Field(source, "nextCursor");
        if (Text(next) is not { Length: > 0 } cursor) return (newest, [], !NoCursor(next));

        // The older page is optional. Leave the phone time to receive an exact-owner readback.
        using var continuationDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        continuationDeadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var older = await context.ReadAsync(scope, "thread/items/list", new { threadId = id, turnId, limit, sortDirection = "desc", cursor }, continuationDeadline.Token).ConfigureAwait(false);
            Budget(bytes + Bytes(older));
            var continuation = ReadItems(older);
            var olderNext = Field(older, "nextCursor");
            var complete = NoCursor(olderNext);
            if (continuation.Length != 0 && (complete || Text(olderNext) is { Length: > 0 } more && more != cursor) &&
                !newest.Select(HistoryProjection.ItemKey).Intersect(continuation.Select(HistoryProjection.ItemKey)).Any())
                return (newest, continuation, !complete);
        }
        catch (OperationCanceledException) when (continuationDeadline.IsCancellationRequested && !ct.IsCancellationRequested) { context.Check(scope); }
        catch (ApiFault error) when (error.Code != "source_changed") { context.Check(scope); }
        return (newest, [], true);
    }

    private QuestionPage NoPendingSeparateDesktopQuestions(string id) =>
        QuestionProjection.Page(id, [], false, false, null, Now) with { FromSeparateDesktopHistory = true };

    private async Task<QuestionPage> Session(string id, NativeReadScope scope, JsonElement metadata, bool child, CancellationToken ct)
    {
        if (observations is SessionThreadObservations sessions) sessions.Update(metadata, scope.Version);
        if (SessionThreadObservations.Phase(metadata) is not ("running" or "waiting")) return QuestionProjection.Project(id, [], false, null, false, Now);
        var turnId = await ActiveSessionTurnAsync(id, scope, ct).ConfigureAwait(false);
        var awaitingNativeInput = sharedInput is not null && !child && Field(metadata, "ephemeral").ValueKind != JsonValueKind.True &&
            SharedNativeQuestions.WaitingForPrompt(metadata);
        if (awaitingNativeInput)
        {
            var pending = sharedInput!.Pending(id, turnId, scope, metadata);
            if (pending.Length != 0)
            {
                if (await ActiveSessionTurnAsync(id, scope, ct).ConfigureAwait(false) != turnId) throw RunningTurnChanged();
                bool overflow = pending.Length > 12;
                return QuestionProjection.Page(id, pending.TakeLast(12).ToArray(), overflow, !overflow,
                    overflow ? "Too many pending questions. Answer them in Codex Desktop." : null, Now);
            }
        }
        var (items, truncated) = await ReadSessionQuestionItemsAsync(id, turnId, scope, ct).ConfigureAwait(false);
        if (await ActiveSessionTurnAsync(id, scope, ct).ConfigureAwait(false) != turnId) throw RunningTurnChanged();
        return QuestionProjection.Project(id, [Turn(turnId, items)], !child, null, truncated, Now,
            pendingNativeTurnId: awaitingNativeInput ? turnId : null,
            pendingNativeApproval: awaitingNativeInput && SharedNativeQuestions.WaitingForApproval(metadata));
    }

    private async Task<string> ActiveSessionTurnAsync(string id, NativeReadScope scope, CancellationToken ct)
    {
        var latest = await context.ReadAsync(scope, "thread/turns/list", new { threadId = id, limit = 1, sortDirection = "desc", itemsView = "summary" }, ct).ConfigureAwait(false);
        var turn = NativeThreadReads.Rows(latest, "question_source_invalid", "Codex supplied unavailable question turns.").FirstOrDefault();
        if (Text(Field(turn, "status")) != "inProgress" || Text(Field(turn, "id")) is not { Length: > 0 } turnId) throw RunningTurnChanged();
        return turnId;
    }

    private async Task<(JsonElement[] Items, bool Truncated)> ReadSessionQuestionItemsAsync(string id, string turnId, NativeReadScope scope, CancellationToken ct)
    {
        const int limit = 30, maxPages = 64;
        JsonElement[] Items(JsonElement response)
        {
            var rows = NativeThreadReads.Rows(response, "question_source_invalid", "Codex supplied unavailable question items.");
            if (rows.Length > limit) throw new ApiFault(502, "question_source_invalid", "Codex exceeded the question item page size.");
            TimelineProjection.ValidateTurnScope(turnId, rows);
            return rows.Select(LiveActivityProjection.Item).ToArray();
        }

        var source = await context.ReadAsync(scope, "thread/items/list", new { threadId = id, turnId, limit, sortDirection = "desc" }, ct).ConfigureAwait(false);
        long bytes = Bytes(source);
        Budget(bytes);
        var newest = Items(source);
        var descending = newest.Where(Relevant).ToList();
        var next = Field(source, "nextCursor");
        if (next.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return (descending.AsEnumerable().Reverse().ToArray(), false);

        // Older forms are answerable only when the scan covers their newer receipts.
        var seenItems = newest.Select(HistoryProjection.ItemKey).ToHashSet();
        var seenCursors = new HashSet<string>(StringComparer.Ordinal);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        for (var page = 1; page < maxPages && Text(next) is { Length: > 0 } cursor && seenCursors.Add(cursor); page++)
        {
            try
            {
                var older = await context.ReadAsync(scope, "thread/items/list", new { threadId = id, turnId, limit, sortDirection = "desc", cursor }, deadline.Token).ConfigureAwait(false);
                bytes += Bytes(older);
                Budget(bytes);
                var continuation = Items(older);
                if (continuation.Length == 0 || continuation.Any(item => !seenItems.Add(HistoryProjection.ItemKey(item)))) break;
                descending.AddRange(continuation.Where(Relevant));
                next = Field(older, "nextCursor");
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested) { context.Check(scope); break; }
            catch (ApiFault error) when (error.Code != "source_changed") { context.Check(scope); break; }
        }
        return (descending.AsEnumerable().Reverse().ToArray(), next.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined));
    }
    private static ApiFault RunningTurnChanged() => new(409, "session_state_changed", "The running turn changed. Refresh the session.");
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    private static bool Form(JsonElement item) => Text(Field(item, "type")) == "agentMessage" && Field(item, "questions").ValueKind == JsonValueKind.Array && Field(item, "questions").GetArrayLength() != 0;
    private static bool Relevant(JsonElement item) => Text(Field(item, "type")) == "userMessage" || Text(Field(item, "type")) == "steeringUserMessage" && Text(Field(item, "status")) == "accepted" || Form(item);
    private static void Budget(long bytes) { if (bytes > 4 * 1024 * 1024) throw new ApiFault(502, "source_budget_exceeded", "Question discovery exceeded its source budget."); }
    private static JsonElement Turn(string id, JsonElement[] items) { using var value = JsonDocument.Parse(NativeJson.Serialize(new { id, status = "inProgress", items }), new JsonDocumentOptions { MaxDepth = 128 }); return value.RootElement.Clone(); }
    public void Invalidate() => reads.Invalidate();
    public void Invalidate(string id) => reads.Invalidate(id);
    public ValueTask DisposeAsync() => reads.DisposeAsync();
}
