using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Push;
using System.Text.Json.Nodes;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Independent bounded app-server polling plus retained Desktop input/fallback observation.</summary>
public sealed class NativePushSubscriptions(Func<string, NativePushReadScope> capture, IPushSubscriptions? desktop,
    TimeProvider clock, Action? failure = null) : IPushSubscriptions, IPushCompletionVerifier
{
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim slots = new(4, 4);
    private readonly HashSet<Task> reads = [];
    private Registration? registration;
    private bool closed;
    private Task? disposal;
    private sealed class Registration(string epoch, NativePushReadScope scope, CancellationTokenSource stop)
    {
        internal string Epoch { get; } = epoch;
        internal NativePushReadScope Scope { get; } = scope;
        internal CancellationTokenSource Stop { get; } = stop;
        internal Dictionary<string, Entry> Entries { get; } = new(StringComparer.Ordinal);
        internal HashSet<Task> Reads { get; } = [];
    }
    private sealed class Entry(ThreadSummary thread)
    {
        internal ThreadSummary Thread = thread;
        internal NativePushState? State;
        internal PushObservation? Desktop;
        internal bool NativeUsed;
        internal long? CompletionObservedAt;
        internal string? CompletionEventId;
        internal long CompletionPublication;
        internal NativePushState? Progress;
        internal long ProgressVersion;
        internal PushObservation? FusedFrame;
        internal long FusedProgressVersion;
        internal long Version;
        internal Task? Reading;
        internal SemaphoreSlim Fresh { get; } = new(1, 1);
    }
    public event Action<PushObservation>? Changed;
    public bool Available
    {
        get { Registration? selected; lock (gate) selected = closed ? null : registration; return selected?.Scope.IsCurrent == true; }
    }
    public async Task ConnectAsync(string epoch, CancellationToken ct)
    {
        var scope = capture(epoch); Registration selected; Registration? old = null;
        lock (gate)
        {
            if (closed) throw ApiFault.SourceChanged();
            if (registration is null || registration.Epoch != epoch || registration.Scope.Version != scope.Version)
            {
                old = registration; registration = new(epoch, scope, CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token));
            }
            selected = registration;
        }
        if (old is not null) await Retire(old).ConfigureAwait(false);
        if (desktop is not null)
        {
            desktop.Changed -= DesktopChanged; desktop.Changed += DesktopChanged;
            try { await desktop.ConnectAsync(epoch, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch when (selected.Scope.IsCurrent) { /* Native observation does not require a Desktop owner/connection. */ }
        }
        if (!selected.Scope.IsCurrent) throw ApiFault.SourceChanged();
    }
    private bool Active(Registration owner, Entry entry) => !closed && ReferenceEquals(registration, owner)
        && owner.Entries.TryGetValue(entry.Thread.Id, out var current) && ReferenceEquals(current, entry);
    private Entry? Admit(Registration owner, ThreadSummary thread)
    {
        if (owner.Entries.TryGetValue(thread.Id, out var old)) { old.Thread = old.Thread with { Title = thread.Title, UpdatedAt = thread.UpdatedAt, Queued = thread.Queued }; return old; }
        if (owner.Entries.Count >= 32)
        {
            var evicted = owner.Entries.Values.Where(row => row.Thread.Phase is "idle" or "unknown" && !row.Thread.Queued
                && (row.CompletionObservedAt is not { } at || clock.GetElapsedTime(at) > TimeSpan.FromSeconds(30)))
                .OrderBy(row => row.Thread.UpdatedAt).FirstOrDefault();
            if (evicted is null) return null;
            owner.Entries.Remove(evicted.Thread.Id); evicted.Version++;
        }
        var entry = new Entry(thread); owner.Entries.Add(thread.Id, entry); return entry;
    }
    public void Track(ThreadSummary thread, string epoch)
    {
        if (!NativeReadJson.Identifier(thread.Id)) throw ApiFault.InvalidRequest();
        lock (gate)
        {
            if (closed || registration is not { } selected || selected.Epoch != epoch) return;
            if (Admit(selected, thread) is null) return;
        }
        desktop?.Track(thread, epoch);
    }
    private void DesktopChanged(PushObservation observation)
    {
        if (!observation.IsCurrentSource) return;
        var available = desktop?.Available == true;
        PushObservation notice = observation;
        lock (gate)
        {
            if (closed || registration is not { } selected) return;
            var entry = Admit(selected, observation.Thread); if (entry is null) return;
            if (available)
            {
                entry.Desktop = observation;
                entry.NativeUsed = false;
                entry.Thread = entry.Thread with { Phase = observation.Thread.Phase };
                notice = FuseProgress(selected, entry, observation, refreshMetadata: true) ?? observation;
                RetainCompletion(entry, notice.Previous, notice.Current, fused: !ReferenceEquals(notice, observation));
            }
        }
        // An initial follow alone is a baseline. Independently observed native
        // progress can supply the prior turn, while idle patches refresh the
        // genuine pending completion during its settling interval.
        if (notice.Previous is not null) Changed?.Invoke(notice);
    }
    private void RetainCompletion(Entry entry, JsonObject? previous, JsonObject? current, bool fused = false, string? confirmedCompletionTurnId = null)
    {
        var transition = PushTransitions.Transition(entry.Thread.Id, false, previous, current, confirmedCompletionTurnId);
        if (transition?.Kind != "completed") return;
        entry.CompletionPublication++;
        if (!fused)
        {
            entry.FusedFrame = null;
            if (entry.Progress is { } progress && PushProtocol.Digest($"completed:{entry.Thread.Id}:{progress.TurnId}") == transition.EventId)
                entry.FusedProgressVersion = entry.ProgressVersion;
        }
        if (transition.EventId == entry.CompletionEventId) return;
        entry.CompletionEventId = transition.EventId; entry.CompletionObservedAt = clock.GetTimestamp();
    }
    private static void ObserveProgress(Entry entry, NativePushState state)
    {
        if (!state.ExternalDesktop && state.Runtime is "active" or "idle" or "waiting" or "unloaded" && state.TurnId is not null && state.TurnStatus == "inProgress")
        {
            if (entry.Progress?.TurnId == state.TurnId) return;
            entry.Progress = state; entry.ProgressVersion++;
        }
        else if (entry.Progress is not null && (state.ExternalDesktop || state.TurnId != entry.Progress.TurnId || state.TurnStatus != "completed"
            || state.Runtime is not ("active" or "idle" or "waiting" or "unloaded")))
        { entry.Progress = null; entry.ProgressVersion++; }
    }
    private bool RecentCompletion(Entry entry, string eventId)
    {
        if (entry.CompletionEventId != eventId || entry.CompletionObservedAt is not { } at) return false;
        var age = clock.GetElapsedTime(at); return age >= TimeSpan.Zero && age <= TimeSpan.FromSeconds(30);
    }
    private bool FusedCurrent(Registration owner, Entry entry, PushObservation observation, long version, string eventId)
    {
        if (!owner.Scope.IsCurrent) return false;
        lock (gate) return Active(owner, entry) && entry.Progress is not null && entry.ProgressVersion == version
            && entry.FusedFrame is not null && entry.FusedProgressVersion == version && ReferenceEquals(entry.Desktop, observation)
            && RecentCompletion(entry, eventId);
    }
    private bool InvalidationCurrent(Registration owner, Entry entry, long version, long publication)
    {
        if (!owner.Scope.IsCurrent) return false;
        lock (gate) return Active(owner, entry) && entry.ProgressVersion == version && entry.CompletionPublication == publication;
    }
    private PushObservation? FuseProgress(Registration owner, Entry entry, PushObservation observation, bool refreshMetadata = false)
    {
        if (PushTransitions.Transition(entry.Thread.Id, false, observation.Previous, observation.Current) is not null) return null;
        PushObservation Guarded(JsonObject? previous, long version, string eventId) => new(observation.Thread, previous, observation.Current,
            () => observation.IsCurrentSource && FusedCurrent(owner, entry, observation, version, eventId),
            () => observation.IsCurrentIdle && FusedCurrent(owner, entry, observation, version, eventId),
            snapshotCurrent: () => observation.IsCurrentSnapshot && FusedCurrent(owner, entry, observation, version, eventId));
        var reused = entry.FusedProgressVersion == entry.ProgressVersion;
        if (entry.Progress is { } progress && (!reused || entry.FusedFrame is not null && !ReferenceEquals(entry.FusedFrame, observation)))
        {
            var previous = progress.Project(); var transition = PushTransitions.Transition(entry.Thread.Id, false, previous, observation.Current);
            if (transition?.Kind == "completed" && (!reused || RecentCompletion(entry, transition.EventId)))
            {
                var version = entry.ProgressVersion; entry.FusedFrame = observation; entry.FusedProgressVersion = version;
                // A replacement frame may arrive before the prior nomination is
                // published. Refresh only within the first completion's window.
                return Guarded(previous, version, transition.EventId);
            }
        }
        // Metadata alone must not replace a pending fused candidate's original
        // progress, frame and age guards with independent Desktop authority.
        return refreshMetadata && entry.FusedFrame is not null && entry.CompletionEventId is { } id
            ? Guarded(observation.Previous, entry.FusedProgressVersion, id) : null;
    }
    public ThreadSummary[] Observed()
    {
        var fallback = desktop?.Observed().ToDictionary(row => row.Id, StringComparer.Ordinal);
        lock (gate) return registration?.Entries.Values.Select(entry => !entry.NativeUsed && fallback is not null && fallback.TryGetValue(entry.Thread.Id, out var old)
            ? entry.Thread with { Phase = old.Phase } : entry.Thread).OrderByDescending(row => row.UpdatedAt).ToArray() ?? [];
    }
    public void Refresh()
    {
        desktop?.Refresh();
        lock (gate)
        {
            if (closed || registration is not { } selected) return;
            foreach (var entry in selected.Entries.Values.OrderByDescending(row => row.Thread.UpdatedAt))
            {
                if (entry.Reading is { IsCompleted: false } || reads.Count >= 64) continue;
                var task = Task.Run(() => Poll(selected, entry)); entry.Reading = task; reads.Add(task); selected.Reads.Add(task);
                _ = task.ContinueWith(done =>
                {
                    _ = done.Exception;
                    lock (gate) { reads.Remove(done); selected.Reads.Remove(done); if (ReferenceEquals(entry.Reading, done)) entry.Reading = null; }
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }
    /// <summary>Join the currently scheduled read batch; caller cancellation does not cancel owned observation.</summary>
    public Task RefreshAsync(CancellationToken ct = default)
    {
        Refresh(); Task[] pending; lock (gate) pending = reads.ToArray();
        return Task.WhenAll(pending).WaitAsync(ct);
    }
    private async Task Poll(Registration owner, Entry entry)
    {
        var entered = false; var fresh = false;
        try
        {
            await slots.WaitAsync(owner.Stop.Token).ConfigureAwait(false); entered = true;
            lock (gate) if (!Active(owner, entry)) return;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8), clock);
            using var canceled = CancellationTokenSource.CreateLinkedTokenSource(owner.Stop.Token, timeout.Token);
            await entry.Fresh.WaitAsync(canceled.Token).ConfigureAwait(false); fresh = true;
            var id = entry.Thread.Id;
            var state = await owner.Scope.ReadAsync(id, canceled.Token).ConfigureAwait(false);
            NativePushState? baseline;
            lock (gate) baseline = Active(owner, entry) && entry.NativeUsed ? entry.State : null;
            // A queued follow-up can start and finish during one polling gap.
            // Require the observed running turn in the exact completed history
            // prefix before nominating the newest completed turn.
            if (state.ExternalDesktop && state.Idle && state.TurnId is { } final
                && baseline is { ExternalDesktop: true, TurnStatus: "inProgress", TurnId: { } running } && running != final
                && await owner.Scope.CompletedSequenceAsync(id, running, final, canceled.Token).ConfigureAwait(false))
                Apply(owner, entry, state, baseline);
            else Apply(owner, entry, state);
        }
        catch (OperationCanceledException) when (owner.Stop.IsCancellationRequested) { }
        catch { Invalidate(owner, entry); if (Available) failure?.Invoke(); }
        finally { if (fresh) entry.Fresh.Release(); if (entered) slots.Release(); }
    }
    private bool Current(Registration owner, Entry entry, long version, bool idle, long? publication = null, string? completedEvent = null)
    {
        if (!owner.Scope.IsCurrent) return false;
        lock (gate) return Active(owner, entry) && entry.Version == version
            && (publication is null || entry.CompletionPublication == publication)
            && (completedEvent is null || RecentCompletion(entry, completedEvent))
            && (!idle || entry.State?.Idle == true && entry.Thread.Phase == "idle");
    }
    private void Apply(Registration owner, Entry entry, NativePushState state, NativePushState? completedAfter = null)
    {
        if (!owner.Scope.IsCurrent) return;
        PushObservation? desktopObservation;
        PushObservation? invalidated = null;
        lock (gate)
        {
            if (!Active(owner, entry)) return;
            var previousVersion = entry.ProgressVersion; ObserveProgress(entry, state);
            if (entry.FusedFrame is not null && previousVersion != entry.ProgressVersion)
            {
                var version = entry.ProgressVersion; var publication = entry.CompletionPublication;
                invalidated = new(entry.Thread, null, null, () => InvalidationCurrent(owner, entry, version, publication), () => false);
            }
            desktopObservation = entry.Desktop;
        }
        if (invalidated is not null) Changed?.Invoke(invalidated);
        var desktopCurrent = desktop?.Available == true && desktopObservation?.IsCurrentSource == true;
        PushObservation? notice = null;
        lock (gate)
        {
            if (!Active(owner, entry)) return;
            if (!ReferenceEquals(entry.Desktop, desktopObservation)) return;
            if (desktopCurrent)
            {
                entry.NativeUsed = false;
                entry.Thread = entry.Thread with { Phase = desktopObservation!.Thread.Phase };
                notice = FuseProgress(owner, entry, desktopObservation!);
                if (notice is not null) RetainCompletion(entry, notice.Previous, notice.Current, fused: true);
            }
            else
            {
                entry.Desktop = null;
                if (!state.Known) { if (entry.State is null) return; }
                else if (entry.NativeUsed && entry.State == state) return;
                var previous = entry.NativeUsed && entry.State?.ExternalDesktop == state.ExternalDesktop ? entry.State : null;
                var confirmedCompletion = completedAfter is not null && ReferenceEquals(previous, completedAfter) ? state.TurnId : null;
                entry.State = state.Known ? state : null;
                RetainCompletion(entry, previous?.Project(), entry.State?.Project(), confirmedCompletionTurnId: confirmedCompletion);
                if (state.Known) entry.NativeUsed = true;
                entry.Thread = entry.Thread with { Phase = state.Phase }; var version = ++entry.Version;
                var publication = entry.CompletionPublication;
                var completedEvent = state.TurnStatus == "completed" && state.TurnId is not null
                    ? PushProtocol.Digest($"completed:{entry.Thread.Id}:{state.TurnId}") : null;
                if (completedEvent != entry.CompletionEventId) completedEvent = null;
                notice = new(entry.Thread, previous?.Project(), entry.State?.Project(),
                    () => Current(owner, entry, version, false, publication, completedEvent),
                    () => Current(owner, entry, version, true, publication, completedEvent), confirmedCompletion);
            }
        }
        if (notice is not null) Changed?.Invoke(notice);
    }
    private void Invalidate(Registration owner, Entry entry) => Apply(owner, entry, new(null, null, "unknown"));
    public Task<bool> VerifyIdleAsync(string threadId, string eventId, CancellationToken ct = default)
    {
        lock (gate)
        {
            if (closed || registration is not { } selected || !selected.Entries.TryGetValue(threadId, out var entry) || reads.Count >= 64) return Task.FromResult(false);
            var task = Task.Run(() => Verify(selected, entry, eventId, ct)); reads.Add(task); selected.Reads.Add(task);
            _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) { reads.Remove(done); selected.Reads.Remove(done); } },
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }
    private async Task<bool> Verify(Registration selected, Entry entry, string eventId, CancellationToken ct)
    {
        if (!selected.Scope.IsCurrent) return false;
        var entered = false; var fresh = false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8), clock);
            using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct, selected.Stop.Token, timeout.Token);
            await slots.WaitAsync(canceled.Token).ConfigureAwait(false); entered = true;
            await entry.Fresh.WaitAsync(canceled.Token).ConfigureAwait(false); fresh = true;
            lock (gate) if (!Active(selected, entry)) return false;
            var state = await selected.Scope.ReadAsync(entry.Thread.Id, canceled.Token).ConfigureAwait(false);
            PushObservation? desktopObservation;
            bool nativeUsed, sameObserver;
            lock (gate)
            {
                desktopObservation = entry.Desktop; nativeUsed = entry.NativeUsed;
                sameObserver = entry.State?.ExternalDesktop == state.ExternalDesktop;
            }
            if (state.Runtime == "unloaded" || desktopObservation is not null)
            {
                if (state.TurnId is not null && (state.TurnStatus != "completed"
                    || PushProtocol.Digest($"completed:{entry.Thread.Id}:{state.TurnId}") != eventId)) return false;
                if (state.Runtime == "unloaded" && state.TurnId is null || state.Known && !state.Idle) return false;
                if (!state.Known && state.Runtime != "unloaded" && nativeUsed) return false;
                if (desktop is not IPushCompletionVerifier verifier) return false;
                Apply(selected, entry, state);
                long proofVersion; lock (gate) proofVersion = entry.Version;
                return await verifier.VerifyIdleAsync(entry.Thread.Id, eventId, canceled.Token).ConfigureAwait(false)
                    && Current(selected, entry, proofVersion, false);
            }
            if (!state.Known)
            {
                var available = desktop?.Available == true;
                lock (gate) return Active(selected, entry) && !entry.NativeUsed && available;
            }
            Apply(selected, entry, state); long version; lock (gate) version = entry.Version;
            return sameObserver && state.Idle && PushProtocol.Digest($"completed:{entry.Thread.Id}:{state.TurnId}") == eventId
                && Current(selected, entry, version, true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { if (Available) failure?.Invoke(); return false; }
        finally { if (fresh) entry.Fresh.Release(); if (entered) slots.Release(); }
    }
    private async Task Retire(Registration selected)
    {
        await selected.Stop.CancelAsync().ConfigureAwait(false); Task[] pending;
        lock (gate) pending = selected.Reads.ToArray();
        await Task.WhenAll(pending).ConfigureAwait(false); selected.Stop.Dispose();
    }
    public ValueTask DisposeAsync()
    {
        lock (gate) { closed = true; return new(disposal ??= Task.Run(Close)); }
    }
    private async Task Close()
    {
        if (desktop is not null) desktop.Changed -= DesktopChanged;
        await lifetime.CancelAsync().ConfigureAwait(false);
        var closing = desktop?.DisposeAsync().AsTask() ?? Task.CompletedTask; Registration? selected; Task[] pending;
        lock (gate) { selected = registration; registration = null; pending = reads.ToArray(); }
        await Task.WhenAll(pending.Append(closing)).ConfigureAwait(false);
        selected?.Stop.Dispose(); slots.Dispose(); lifetime.Dispose();
    }
}
