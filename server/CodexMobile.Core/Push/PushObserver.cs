using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core.Catalog;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Observation;
using CodexMobile.Core.Queues;

namespace CodexMobile.Core.Push;

/// <summary>Owned observation loop; completion requires a settled idle snapshot and fresh complete queue.</summary>
public sealed class PushObserver(ICodexSource source, IPushOutbox bridge, Func<IPushSubscriptions> subscriptions,
    TimeProvider clock, Action? failure = null, string? initialEpoch = null, PushDiagnostics? diagnostics = null) : IAsyncDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<string, HashSet<string>> questions = new(StringComparer.Ordinal);
    private readonly HashSet<string> settledExactQuestions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Completion> completions = new(StringComparer.Ordinal);
    private readonly HashSet<Task> enqueues = [];
    private IPushSubscriptions? following;
    private string? epoch = initialEpoch;
    private bool closed;
    private const int DiscoveryLimit = 24;
    private const int QuestionBatchSize = 8;
    private string[] questionOrder = [];
    private int questionReconcileOffset;
    private Task? active, dispatching, disposal;
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    private sealed class Completion(PushEvent value, JsonObject previous, PushObservation observation, long at, string epoch)
    {
        internal PushEvent Event { get; } = value;
        internal JsonObject Previous { get; } = previous;
        internal string? ConfirmedCompletionTurnId { get; } = observation.ConfirmedCompletionTurnId;
        internal PushObservation Observation { get; set; } = observation;
        internal long At { get; } = at;
        internal string Epoch { get; } = epoch;
    }
    private bool Open { get { lock (gate) return !closed; } }
    // Callers own gate; diagnostics retain only the event hash and closed reason.
    private void ForgetCompletion(string id, PushDiagnosticReason reason)
    {
        if (completions.Remove(id, out var value)) diagnostics?.Record(PushDiagnosticStage.Admission, reason, value.Event.EventId);
    }
    private async Task<bool> SourceCurrent(string? expected, Func<bool>? guard = null)
    {
        lock (gate) if (closed || expected is null || epoch != expected) return false;
        var current = await source.IdentityAsync(CancellationToken.None).ConfigureAwait(false);
        lock (gate) if (closed || epoch != expected || current != expected) return false;
        return guard?.Invoke() ?? true;
    }
    private void Changed(IPushSubscriptions owner, PushObservation observation)
    {
        if (!observation.IsCurrentSource) return;
        lock (gate)
        {
            if (closed || epoch is null || !ReferenceEquals(following, owner)) return;
            var id = observation.Thread.Id; var expected = epoch;
            if (PushTransitions.LatestTurnId(observation.Current) is not null || observation.Current?["requests"] is JsonArray)
            {
                var observedAt = Now;
                OwnEnqueue(async () => await bridge.RetireAsync(id, expected, observedAt,
                    notice => PushTransitions.Retired(notice, observation.Previous, observation.Current),
                    () => SourceCurrent(expected, () => observation.IsCurrentSource && observation.IsCurrentSnapshot)).ConfigureAwait(false));
            }
            // Catalog queued hints are deliberately ignored. The authoritative
            // native + Desktop handoff/recovery queue is checked after settling.
            var value = PushTransitions.Transition(id, false, observation.Previous, observation.Current, observation.ConfirmedCompletionTurnId);
            if (value?.Kind == "input")
            {
                ForgetCompletion(id, PushDiagnosticReason.AuthorityChanged); var notification = value with { ThreadTitle = observation.Thread.Title, SourceEpoch = expected };
                OwnEnqueue(async () => await bridge.EnqueueAsync(notification, admit: () => SourceCurrent(expected, () => observation.IsCurrentSource && observation.IsCurrentSnapshot)).ConfigureAwait(false));
            }
            else if (value?.Kind == "completed")
            {
                if (completions.TryGetValue(id, out var pending) && pending.Event.EventId == value.EventId)
                { pending.Observation = observation; diagnostics?.Record(PushDiagnosticStage.Observation, PushDiagnosticReason.CandidateRefreshed, value.EventId); }
                else if (completions.Count < 32 || completions.ContainsKey(id))
                { ForgetCompletion(id, PushDiagnosticReason.AuthorityChanged); completions[id] = new(value with { ThreadTitle = observation.Thread.Title, SourceEpoch = expected }, observation.Previous!, observation, Now, expected); diagnostics?.Record(PushDiagnosticStage.Observation, PushDiagnosticReason.CandidateObserved, value.EventId); }
                else diagnostics?.Record(PushDiagnosticStage.Observation, PushDiagnosticReason.Capacity, value.EventId);
            }
            else if (completions.TryGetValue(id, out var previous) && observation.Previous is not null && observation.Current is not null
                && PushTransitions.Transition(id, false, previous.Previous, observation.Current, previous.ConfirmedCompletionTurnId)?.EventId == previous.Event.EventId)
            { previous.Observation = observation; diagnostics?.Record(PushDiagnosticStage.Observation, PushDiagnosticReason.CandidateRefreshed, previous.Event.EventId); }
            else ForgetCompletion(id, PushDiagnosticReason.AuthorityChanged);
        }
    }
    // Called with gate held. Both alert admission and retirement participate in
    // shutdown draining and own their source authority through storage commit.
    private void OwnEnqueue(Func<Task> action)
    {
        var work = Task.Run(async () =>
        {
            try { await action().ConfigureAwait(false); }
            catch { if (Open) failure?.Invoke(); }
        });
        enqueues.Add(work); _ = work.ContinueWith(done => { _ = done.Exception; lock (gate) enqueues.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
    private IPushSubscriptions Following()
    {
        lock (gate)
        {
            if (closed) throw new ObjectDisposedException(nameof(PushObserver));
            if (following is null) { var created = subscriptions(); created.Changed += value => Changed(created, value); following = created; }
            return following;
        }
    }
    private async Task ResetFollowing(PushDiagnosticReason reason)
    {
        IPushSubscriptions? old;
        lock (gate)
        {
            old = following; following = null; questions.Clear(); settledExactQuestions.Clear();
            questionOrder = []; questionReconcileOffset = 0;
            foreach (var id in completions.Keys.ToArray()) ForgetCompletion(id, reason);
        }
        if (old is not null) await old.DisposeAsync().ConfigureAwait(false);
    }
    public Task TickAsync()
    {
        Task? acquisition;
        lock (gate)
        {
            if (closed) return Task.CompletedTask;
            // Optional discovery/questions own one acquisition, not the timer.
            // A subsequent tick services existing follows and delivery while
            // that acquisition is waiting, without multiplying source reads.
            acquisition = active is { IsCompleted: false } ? null : active = Task.Run(Poll);
        }
        return acquisition is null ? DispatchAsync(true) : AfterAcquisition(acquisition);
    }
    private async Task AfterAcquisition(Task acquisition)
    {
        await acquisition.ConfigureAwait(false);
        await DispatchAsync(false).ConfigureAwait(false);
    }
    private Task DispatchAsync(bool refresh)
    {
        lock (gate)
        {
            if (closed) return Task.CompletedTask;
            return dispatching is { IsCompleted: false } ? dispatching : dispatching = Task.Run(() => Dispatch(refresh));
        }
    }
    private async Task Dispatch(bool refresh)
    {
        if (refresh)
        {
            IPushSubscriptions? monitor; lock (gate) monitor = following;
            try { if (Open && bridge.HasTargets()) monitor?.Refresh(); }
            catch { if (Open) { diagnostics?.Record(PushDiagnosticStage.Observation, PushDiagnosticReason.RefreshFailure); failure?.Invoke(); } }
        }
        if (!Open) return;
        try { await Completed().ConfigureAwait(false); } catch { if (Open) failure?.Invoke(); }
        string? expected; lock (gate) expected = epoch;
        try { if (Open) await bridge.TickAsync(expected, () => SourceCurrent(expected)).ConfigureAwait(false); } catch { if (Open) failure?.Invoke(); }
    }
    private async Task Poll()
    {
        var failureReason = PushDiagnosticReason.ObservationFailure;
        try
        {
            if (!bridge.HasTargets()) { await ResetFollowing(PushDiagnosticReason.TargetsUnavailable).ConfigureAwait(false); return; }
            failureReason = PushDiagnosticReason.IdentityFailure;
            var current = await source.IdentityAsync(CancellationToken.None).ConfigureAwait(false); string? previous;
            lock (gate) { if (closed) return; previous = epoch; }
            if (previous is not null && previous != current) { diagnostics?.Record(PushDiagnosticStage.Observation, PushDiagnosticReason.SourceChanged); await ResetFollowing(PushDiagnosticReason.SourceChanged).ConfigureAwait(false); await bridge.ClearSourceAsync().ConfigureAwait(false); }
            lock (gate) { if (closed) return; epoch = current; }
            failureReason = PushDiagnosticReason.SubscriptionFailure;
            var monitor = Following(); if (!monitor.Available) lock (gate) foreach (var id in completions.Keys.ToArray()) ForgetCompletion(id, PushDiagnosticReason.AuthorityChanged);
            await monitor.ConnectAsync(current, CancellationToken.None).ConfigureAwait(false); if (!Open) return;
            // Existing independent follows must keep observing when optional
            // catalog discovery fails. Track new sessions after that read and
            // refresh again; native subscriptions coalesce outstanding reads.
            failureReason = PushDiagnosticReason.RefreshFailure;
            monitor.Refresh();
            failureReason = PushDiagnosticReason.CatalogFailure;
            if (source is not IThreadCatalogSource catalog) throw new InvalidOperationException("Push observation requires the chat catalog.");
            var page = await catalog.ObserveHeadAsync(current, CancellationToken.None).ConfigureAwait(false);
            failureReason = PushDiagnosticReason.IdentityFailure;
            if (!await SourceCurrent(current).ConfigureAwait(false)) return;
            failureReason = PushDiagnosticReason.SubscriptionFailure;
            foreach (var thread in page.Priority.Concat(page.Recent).Take(DiscoveryLimit)) monitor.Track(thread, current);
            failureReason = PushDiagnosticReason.RefreshFailure;
            monitor.Refresh();
            failureReason = PushDiagnosticReason.SubscriptionFailure;
            foreach (var thread in NextQuestionBatch(monitor))
            {
                if (source is not IQuestionSource pending) break;
                failureReason = PushDiagnosticReason.QuestionReadFailure;
                QuestionPage questionPage;
                try
                {
                    questionPage = await pending.QuestionsAsync(thread.Id, current, CancellationToken.None).ConfigureAwait(false);
                    if (questionPage.FromSeparateDesktopHistory || questionPage.Questions.Any(IsNativeQuestion))
                        await EnqueueExactQuestions(thread, current, monitor, questionPage).ConfigureAwait(false);
                    if (questionPage.FromSeparateDesktopHistory) continue;
                }
                catch (ApiFault error) when (error.Code == "desktop_incompatible" && error.RequiredAction == "adapt_pc_server")
                { continue; }
                catch (Exception error) when (error is not (OperationCanceledException or ApiFault { Code: "source_changed" or "server_closing" }))
                {
                    if (!Open) return;
                    diagnostics?.Record(PushDiagnosticStage.Observation, failureReason);
                    failure?.Invoke();
                    // A failed per-chat read must not hide the rest of this
                    // source's pending questions or cross an account change.
                    failureReason = PushDiagnosticReason.IdentityFailure;
                    if (!await SourceCurrent(current).ConfigureAwait(false)) return;
                    continue;
                }
                failureReason = PushDiagnosticReason.IdentityFailure;
                if (!await SourceCurrent(current).ConfigureAwait(false)) return;
                failureReason = PushDiagnosticReason.QuestionReadFailure;
                var latest = questionPage.Questions.Where(question => string.IsNullOrEmpty(question.Answer) && !IsNativeQuestion(question)
                    && !QuestionAnswerRules.IsConsent(question.Id)).Select(question => question.Id).ToHashSet(StringComparer.Ordinal);
                HashSet<string>? old;
                lock (gate) { if (closed) return; if (latest.Count > 0) ForgetCompletion(thread.Id, PushDiagnosticReason.AuthorityChanged); old = questions.GetValueOrDefault(thread.Id); }
                if (old is not null) foreach (var id in latest.Where(id => !old.Contains(id)))
                {
                    if (!Open) return;
                    var question = questionPage.Questions.First(value => value.Id == id && string.IsNullOrEmpty(value.Answer));
                    await bridge.EnqueueAsync(new("input", thread.Id, PushProtocol.Digest($"question:{thread.Id}:{id}"), thread.Title, question.TurnId, id)
                    { SourceEpoch = current }, admit: () => SourceCurrent(current)).ConfigureAwait(false);
                }
                lock (gate)
                {
                    if (closed) return; questions[thread.Id] = latest;
                    if (questions.Count > 64) questions.Remove(questions.Keys.First());
                }
            }
            await ReconcileQuestionNotices(current).ConfigureAwait(false);
        }
        catch { if (Open) { diagnostics?.Record(PushDiagnosticStage.Observation, failureReason); failure?.Invoke(); } }
    }
    // Poll owns this order. Keep pending IDs ahead of new arrivals even when
    // recent activity reorders the catalog. Only the current snapshot supplies rows.
    private ThreadSummary[] NextQuestionBatch(IPushSubscriptions monitor)
    {
        var active = monitor.Observed().Where(row => row.Phase is "running" or "waiting")
            .DistinctBy(row => row.Id).Take(DiscoveryLimit).ToArray();
        if (active.Length <= QuestionBatchSize)
        {
            questionOrder = [];
            return active;
        }
        var current = active.ToDictionary(row => row.Id, StringComparer.Ordinal);
        var order = questionOrder.Where(current.ContainsKey).Concat(active.Select(row => row.Id)).Distinct(StringComparer.Ordinal).ToArray();
        var batch = order[..QuestionBatchSize];
        questionOrder = [.. order[QuestionBatchSize..], .. batch];
        return batch.Select(id => current[id]).ToArray();
    }
    private async Task ReconcileQuestionNotices(string expected)
    {
        var notices = await bridge.QuestionNoticesAsync(expected).ConfigureAwait(false);
        if (notices.Length == 0 || source is not IPushQuestionVerifier verifier) return;
        var groups = notices.GroupBy(value => value.ThreadId!).ToArray();
        // A pending alert is independent of the catalog's active/recent limits.
        // Rotate a bounded batch so older idle chats also receive retirement.
        var start = questionReconcileOffset % groups.Length;
        var count = Math.Min(8, groups.Length);
        questionReconcileOffset = (start + count) % groups.Length;
        for (var index = 0; index < count; index++)
        {
            if (!Open) return;
            var group = groups[(start + index) % groups.Length];
            var targets = group.Select(value => value.EventId).ToHashSet(StringComparer.Ordinal);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            try
            {
                var proof = await verifier.ReadFreshPushQuestionsAsync(group.Key, expected, deadline.Token).ConfigureAwait(false);
                if (proof.Page.ThreadId != group.Key || proof.Page.SchemaVersion != 1 || proof.Page.Truncated) continue;
                await bridge.RetireAsync(group.Key, expected, proof.Page.ObservedAt,
                    notice => targets.Contains(notice.EventId) && PushTransitions.Retired(notice, proof.Page) &&
                        !proof.Page.Questions.Any(question => question.Answer is null && IsNativeQuestion(question) &&
                            proof.CurrentNativeEventId?.Invoke(question) == notice.EventId), async () =>
                    {
                        if (deadline.IsCancellationRequested || !await SourceCurrent(expected).ConfigureAwait(false)) return false;
                        try { proof.Authority.RequireCurrent(); return !deadline.IsCancellationRequested; }
                        catch (ApiFault error) when (error.Code == "source_changed") { return false; }
                    }).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
            catch (ApiFault error) when (error.Code is "desktop_incompatible" or "source_changed") { }
            catch { if (Open) failure?.Invoke(); }
        }
    }
    // The separate-owner question reader returns nonempty pages only after checking their exact turn in Desktop.
    private static bool CompleteDesktopQuestions(QuestionPage page, string threadId) =>
        page is { SchemaVersion: 1, FromSeparateDesktopHistory: true, Truncated: false, CanAnswer: false } && page.ThreadId == threadId;

    private static bool IsNativeQuestion(PendingQuestion question) => question.Id.StartsWith("native-user-input:", StringComparison.Ordinal);

    private async Task EnqueueExactQuestions(ThreadSummary thread, string expected, IPushSubscriptions monitor, QuestionPage page)
    {
        var native = !page.FromSeparateDesktopHistory;
        bool StillActive() => monitor.Available && monitor.Observed().Any(row => row.Id == thread.Id && row.Phase is "running" or "waiting");
        bool Complete(QuestionPage candidate) => native
            ? candidate is { SchemaVersion: 1, FromSeparateDesktopHistory: false, Truncated: false, CanAnswer: true } && candidate.ThreadId == thread.Id
            : CompleteDesktopQuestions(candidate, thread.Id);
        if (source is not IPushQuestionVerifier verifier || !Complete(page) || !StillActive()) return;
        var pending = page.Questions.Where(question => question.Answer is null && (!native || IsNativeQuestion(question)))
            .Select(question => (Question: question, Key: PushProtocol.Digest($"question:{thread.Id}:{question.Id}")))
            .Where(value => !settledExactQuestions.Contains(value.Key)).ToArray();
        if (pending.Length == 0) return;

        var proofWindow = TimeSpan.FromSeconds(4);
        using var deadline = new CancellationTokenSource(proofWindow);
        var started = clock.GetTimestamp();
        PushQuestionRead proof;
        try { proof = await verifier.ReadFreshPushQuestionsAsync(thread.Id, expected, deadline.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { return; }
        var currentNativeEventId = proof.CurrentNativeEventId;
        if (!Complete(proof.Page) || native && currentNativeEventId is null) return;

        bool ProofCurrent()
        {
            lock (gate) if (closed || epoch != expected) return false;
            if (deadline.IsCancellationRequested || clock.GetElapsedTime(started) >= proofWindow || !StillActive()) return false;
            try { proof.Authority.RequireCurrent(); return true; }
            catch (ApiFault error) when (error.Code == "source_changed") { return false; }
        }

        foreach (var (question, key) in pending)
        {
            if (!ProofCurrent()) break;
            if (!proof.Page.Questions.Any(value => value.Id == question.Id && value.TurnId == question.TurnId && value.Answer is null)) continue;
            var eventId = native ? currentNativeEventId?.Invoke(question) : key;
            if (eventId is null) continue;
            if (native) lock (gate) ForgetCompletion(thread.Id, PushDiagnosticReason.AuthorityChanged);
            diagnostics?.Record(PushDiagnosticStage.Observation, PushDiagnosticReason.CandidateObserved, eventId);
            var settled = true;
            await bridge.EnqueueAsync(new("input", thread.Id, eventId, thread.Title, question.TurnId, question.Id)
            { SourceEpoch = expected }, admit: () => Task.FromResult(settled = ProofCurrent()
                && (!native || currentNativeEventId?.Invoke(question) == eventId))).ConfigureAwait(false);
            // The outbox also settles quiet chats locally and deduplicates against persisted delivery history.
            if (!settled) continue;
            if (settledExactQuestions.Count == 256) settledExactQuestions.Remove(settledExactQuestions.First());
            settledExactQuestions.Add(key);
        }
    }
    private bool Current(string id, Completion value, bool removeStale = false)
    {
        IPushSubscriptions? monitor; PushObservation observation;
        lock (gate)
        {
            if (closed || !ReferenceEquals(completions.GetValueOrDefault(id), value)) return false;
            monitor = following; observation = value.Observation;
        }
        // Native callbacks arrive under their client lock. Never call a native
        // authority/availability guard while holding this observer's gate.
        var available = monitor?.Available == true && bridge.HasTargets();
        var valid = available && observation.IsCurrentSource && observation.IsCurrentIdle;
        lock (gate)
        {
            if (closed || !ReferenceEquals(completions.GetValueOrDefault(id), value) || !ReferenceEquals(following, monitor) || !ReferenceEquals(value.Observation, observation)) return false;
            if (!valid)
            { if (removeStale) { completions.Remove(id); diagnostics?.Record(PushDiagnosticStage.Admission, PushDiagnosticReason.AuthorityChanged, value.Event.EventId); } return false; }
            return true;
        }
    }
    private static bool Idle(Completion value) => PushTransitions.Text(PushTransitions.Field(value.Observation.Current?["threadRuntimeStatus"], "type")) is null or "idle";
    private async Task Completed()
    {
        KeyValuePair<string, Completion>[] candidates; lock (gate) candidates = completions.ToArray();
        foreach (var (id, value) in candidates)
        {
            if (Now - value.At < 5000) continue;
            lock (gate)
            {
                if (closed) return;
                if (Now - value.At > 30000 || value.Epoch != epoch || source is not IChatQueueSource) { if (ReferenceEquals(completions.GetValueOrDefault(id), value)) { completions.Remove(id); diagnostics?.Record(PushDiagnosticStage.Admission, Now - value.At > 30000 ? PushDiagnosticReason.Expired : PushDiagnosticReason.SourceChanged, value.Event.EventId); } continue; }
                if (!Idle(value)) continue;
            }
            if (!Current(id, value, true)) continue;
            try
            {
                var queue = await ((IChatQueueSource)source).ReadQueueAsync(id, value.Epoch, CancellationToken.None).ConfigureAwait(false);
                if (!Current(id, value)) continue;
                if (queue.SchemaVersion != 1 || queue.ThreadId != id || queue.Source != "codex" || queue.Items is null || queue.Truncated) { diagnostics?.Record(PushDiagnosticStage.Admission, PushDiagnosticReason.QueueIncomplete, value.Event.EventId); continue; }
                if (queue.LegacyItems.ValueKind is not (System.Text.Json.JsonValueKind.Undefined or System.Text.Json.JsonValueKind.Array)) { diagnostics?.Record(PushDiagnosticStage.Admission, PushDiagnosticReason.QueueIncomplete, value.Event.EventId); continue; }
                if (queue.Items.Length > 0 || queue.LegacyItems.ValueKind == System.Text.Json.JsonValueKind.Array && queue.LegacyItems.GetArrayLength() > 0)
                { lock (gate) if (ReferenceEquals(completions.GetValueOrDefault(id), value)) completions.Remove(id); diagnostics?.Record(PushDiagnosticStage.Admission, PushDiagnosticReason.QueuePending, value.Event.EventId); continue; }
                if (!await SourceCurrent(value.Epoch).ConfigureAwait(false) || !Current(id, value, true)) continue;
                IPushCompletionVerifier? verifier; lock (gate) verifier = following as IPushCompletionVerifier;
                if (verifier is not null && !await verifier.VerifyIdleAsync(id, value.Event.EventId).ConfigureAwait(false)) { diagnostics?.Record(PushDiagnosticStage.Admission, PushDiagnosticReason.ProofRefused, value.Event.EventId); continue; }
                if (!Current(id, value, true)) continue;
                lock (gate)
                {
                    if (!Idle(value) || PushTransitions.Transition(id, false, value.Previous, value.Observation.Current, value.ConfirmedCompletionTurnId)?.EventId != value.Event.EventId) { completions.Remove(id); continue; }
                }
                var admitted = false;
                await bridge.EnqueueAsync(value.Event, admit: async () =>
                {
                    if (!await SourceCurrent(value.Epoch, () => value.Observation.IsCurrentSource && value.Observation.IsCurrentIdle).ConfigureAwait(false)) return false;
                    if (verifier is not null && !await verifier.VerifyIdleAsync(id, value.Event.EventId).ConfigureAwait(false)) { diagnostics?.Record(PushDiagnosticStage.Admission, PushDiagnosticReason.ProofRefused, value.Event.EventId); return false; }
                    return admitted = value.Observation.IsCurrentSource && value.Observation.IsCurrentIdle;
                }).ConfigureAwait(false);
                // A failed final proof or durable write can recover within this
                // candidate's original window. Remove only after admitted storage
                // succeeds, and never remove a newer completion that arrived meanwhile.
                lock (gate) if (admitted && ReferenceEquals(completions.GetValueOrDefault(id), value)) completions.Remove(id);
            }
            catch { diagnostics?.Record(PushDiagnosticStage.Admission, PushDiagnosticReason.AdmissionFailure, value.Event.EventId); if (Open) failure?.Invoke(); }
        }
    }
    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            closed = true; completions.Clear();
            var poll = active; var pending = enqueues.Concat(dispatching is null ? [] : new[] { dispatching }).ToArray(); var monitor = following;
            return new(disposal ??= Task.Run(() => Close(poll, pending, monitor)));
        }
    }
    private async Task Close(Task? poll, Task[] pending, IPushSubscriptions? monitor)
    {
        // Begin native unsubscribe/close before joining a held connect/read;
        // admitted question reads/enqueue persistence still remain owned.
        var closing = monitor?.DisposeAsync().AsTask() ?? Task.CompletedTask;
        await Task.WhenAll(pending.Concat([poll ?? Task.CompletedTask, closing])).ConfigureAwait(false);
    }
}
