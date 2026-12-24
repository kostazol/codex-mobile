using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Push;
using System.Text.Json.Nodes;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Own native client/interests; a foreground history Unwatch cannot remove these follows.</summary>
public sealed class DesktopPushSubscriptions(NativeSourceContext context, Func<DesktopIpcClient> clients, TimeProvider clock) : IPushSubscriptions, IPushCompletionVerifier
{
    private sealed record Registration(NativeReadScope Scope, DesktopIpcClient Client, DesktopSubscriptions Subscriptions)
    {
        internal Dictionary<string, DesktopStatusChange> Latest { get; } = new(StringComparer.Ordinal);
    }
    private readonly object gate = new();
    private Registration? current;
    private bool closed;
    private readonly HashSet<Task> retired = [];
    private readonly NativeActionLifetime verifications = new();
    private Task? disposal;
    public event Action<PushObservation>? Changed;
    public bool Available => Volatile.Read(ref current)?.Client.Available == true;
    public async Task ConnectAsync(string epoch, CancellationToken ct)
    {
        var scope = context.Capture(epoch); Registration? previous = null; Registration selected;
        lock (gate)
        {
            if (closed) throw ApiFault.SourceChanged();
            if (current is null || current.Scope.Version != scope.Version)
            {
                previous = current; var client = clients(); selected = new(scope, client, new(client, clock));
                selected.Subscriptions.Changed += change => Receive(selected, change);
                Volatile.Write(ref current, selected);
                if (previous is not null)
                {
                    // Start cleanup outside our gate: IPC callbacks may already
                    // own the client lock and be checking this registration.
                    var prior = previous; var task = Task.Run(async () => await prior.Subscriptions.DisposeAsync()); retired.Add(task);
                    _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) retired.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
            }
            else selected = current;
        }
        await selected.Subscriptions.TryConnectAsync(ct).ConfigureAwait(false);
        context.Check(scope); if (!ReferenceEquals(Volatile.Read(ref current), selected)) throw ApiFault.SourceChanged();
    }
    private bool SourceCurrent(Registration selected, DesktopStatusChange change)
    {
        try { context.Check(selected.Scope); return ReferenceEquals(Volatile.Read(ref current), selected) && change.IsCurrentPushSource; }
        catch (ApiFault) { return false; }
    }
    private void Receive(Registration selected, DesktopStatusChange change)
    {
        if (!SourceCurrent(selected, change)) return;
        var observed = selected.Subscriptions.Observed().Select(thread => thread.Id).ToHashSet(StringComparer.Ordinal);
        if (!observed.Contains(change.Thread.Id)) return;
        lock (gate)
        {
            if (closed || !ReferenceEquals(current, selected)) return;
            foreach (var id in selected.Latest.Keys.Where(id => !observed.Contains(id)).ToArray()) selected.Latest.Remove(id);
            selected.Latest[change.Thread.Id] = change;
        }
        Changed?.Invoke(new(change.Thread, change.Previous, change.Current,
            () => SourceCurrent(selected, change), () => SourceCurrent(selected, change) && change.IsCurrentPushState,
            snapshotCurrent: () => SourceCurrent(selected, change) && change.IsCurrentSnapshot));
    }
    public void Track(ThreadSummary thread, string epoch)
    {
        var selected = Volatile.Read(ref current); if (selected is null || selected.Scope.Epoch != epoch) throw ApiFault.SourceChanged();
        context.Check(selected.Scope); selected.Subscriptions.Track(thread);
    }
    public void Refresh() => Volatile.Read(ref current)?.Subscriptions.RefreshSubscriptions();
    public ThreadSummary[] Observed() => Volatile.Read(ref current)?.Subscriptions.Observed() ?? [];

    public Task<bool> VerifyIdleAsync(string threadId, string eventId, CancellationToken cancellationToken = default) =>
        verifications.Run(ct => Verify(threadId, eventId, ct), cancellationToken);

    private async Task<bool> Verify(string threadId, string eventId, CancellationToken ct)
    {
        Registration selected; DesktopStatusChange baseline;
        lock (gate)
        {
            if (closed || current is not { } active || !active.Latest.TryGetValue(threadId, out baseline!)) return false;
            selected = active;
        }
        if (!SourceCurrent(selected, baseline)) return false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8), clock);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            var owner = await selected.Subscriptions.OwnerSettingsAsync(threadId, canceled.Token).ConfigureAwait(false);
            if (!SourceCurrent(selected, baseline) || !owner.IsCurrent) return false;
            var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            DesktopStatusChange? latest = null;
            // A separate follow obtains a current snapshot without invalidating the
            // live observer's transition or its ownership guards.
            await using var fresh = new DesktopSubscriptions(clients(), clock);
            fresh.Changed += change =>
            {
                if (change.Thread.Id != threadId || change.Current is null || !change.IsCurrentPushSource) return;
                Volatile.Write(ref latest, change); received.TrySetResult();
            };
            if (!await fresh.TryConnectAsync(canceled.Token).ConfigureAwait(false)) return false;
            fresh.Track(new(threadId, "Completion verification", 0, "unknown", false, null));
            await received.Task.WaitAsync(canceled.Token).ConfigureAwait(false);
            var confirmed = await fresh.OwnerSettingsAsync(threadId, canceled.Token).ConfigureAwait(false);
            var snapshot = Volatile.Read(ref latest);
            if (snapshot is null || !snapshot.IsCurrentPushSource || !snapshot.IsCurrentPushState
                || !Completed(threadId, eventId, snapshot.Current!)) return false;
            // History entities have no retained ordering contract. The newest
            // native summary establishes which completed turn is current.
            var nativeScope = new NativePushReader(context).Capture(selected.Scope.Epoch);
            var native = await nativeScope.ReadAsync(threadId, canceled.Token).ConfigureAwait(false);
            if (!nativeScope.IsCurrent || native.TurnStatus != "completed" || native.TurnId is null
                || native.Runtime is not ("idle" or "unloaded")
                || PushProtocol.Digest($"completed:{threadId}:{native.TurnId}") != eventId) return false;
            snapshot = Volatile.Read(ref latest);
            return owner.IsCurrent && confirmed.IsCurrent && owner.Owner == confirmed.Owner && SourceCurrent(selected, baseline) && nativeScope.IsCurrent
                && snapshot is not null && snapshot.IsCurrentPushSource && snapshot.IsCurrentPushState
                && Completed(threadId, eventId, snapshot.Current!);
        }
        catch (ApiFault error) when (error.Code is "source_changed" or "desktop_unavailable" or "desktop_owner_unavailable" or "desktop_state_unavailable")
        { return false; }
    }

    private static bool Completed(string id, string eventId, JsonObject state)
    {
        if (DesktopStatusProjection.Text(state["resumeState"]) != "resumed"
            || DesktopStatusProjection.Text(DesktopStatusProjection.Field(state["threadRuntimeStatus"], "type")) != "idle"
            || state["requests"] is not JsonArray { Count: 0 } || state["turns"] is not JsonArray turns) return false;
        var history = DesktopStatusProjection.Field(DesktopStatusProjection.Field(state["turnHistory"], "history"), "entitiesByKey") as JsonObject;
        var observed = turns.Concat(history?.Select(row => row.Value) ?? []);
        if (observed.Any(turn => DesktopStatusProjection.Text(DesktopStatusProjection.Field(turn, "status")) == "inProgress")) return false;
        return turns.Count > 0 ? Matches(turns.LastOrDefault(), id, eventId) : observed.Any(turn => Matches(turn, id, eventId));
    }
    private static bool Matches(JsonNode? turn, string id, string eventId)
    {
        var turnId = DesktopStatusProjection.Text(DesktopStatusProjection.Field(turn, "turnId"));
        return turnId is not null && DesktopStatusProjection.Text(DesktopStatusProjection.Field(turn, "status")) == "completed"
            && PushProtocol.Digest($"completed:{id}:{turnId}") == eventId;
    }
    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            closed = true; var selected = current; Volatile.Write(ref current, null); var pending = retired.ToArray();
            var verifying = verifications.DisposeAsync().AsTask();
            return new(disposal ??= Task.Run(async () => await Task.WhenAll(pending.Concat(selected is null ? [verifying] : new[] { selected.Subscriptions.DisposeAsync().AsTask(), verifying }))));
        }
    }
}
