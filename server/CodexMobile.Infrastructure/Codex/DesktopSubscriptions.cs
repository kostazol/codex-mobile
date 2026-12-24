using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Push;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Bounded native following/cache lifetime; owns the supplied IPC client, never a process.</summary>
public sealed partial class DesktopSubscriptions : IAsyncDisposable
{
    private readonly DesktopIpcClient client;
    public (long Bytes, int ProjectionPeakBytes) Traffic => client.Traffic;
    private readonly TimeProvider clock;
    private readonly object gate = new();
    private readonly Dictionary<string, Interest> interests = new(StringComparer.Ordinal);
    private readonly HashSet<Task> workers = [];
    private readonly SemaphoreSlim followRequests = new(4, 4);
    private readonly Dictionary<string, Task> cleanupByThread = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource lifetime = new();
    private bool closed;
    private long foregroundOrder;
    private Task? disposal;
    private Task? retirement;
    private sealed record IncompatibleStream(string Owner, long Generation, int Version);
    private sealed class Interest(ThreadSummary thread)
    {
        public ThreadSummary Thread { get; set; } = thread;
        public string? Owner { get; set; }
        public long Generation { get; set; }
        public double? Revision { get; set; }
        public JsonObject? Summary { get; set; }
        public int StreamVersion { get; set; }
        public IncompatibleStream? Incompatibility { get; set; }
        public long Version { get; set; }
        public long OwnershipVersion { get; set; }
        public long DiscoveryVersion { get; set; }
        public long ForegroundOrder { get; set; }
        public long? CompletionObservedAt { get; set; }
        public long Sequence { get; set; }
        public long AcceptedSequence { get; set; } = -1;
        public SemaphoreSlim Fresh { get; } = new(1, 1);
        public long RetryAt { get; set; }
        public bool HasRetry { get; set; }
        public int Attempts { get; set; }
        public Task? Following { get; set; }
        public long FollowingSequence { get; set; }
        public bool Refollow { get; set; }
        public string? FollowOwner { get; set; }
        public long FollowGeneration { get; set; }
        public Task Unfollowing { get; set; } = Task.CompletedTask;
        public CancellationTokenSource Stop { get; } = new();
        public TaskCompletionSource Changed { get; set; } = Signal();
    }
    public event Action<DesktopStatusChange>? Changed;
    public DesktopSubscriptions(DesktopIpcClient client, TimeProvider clock)
    { this.client = client; this.clock = clock; client.Broadcast += Receive; client.Disconnected += Disconnected; }
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static ThreadSummary Copy(ThreadSummary source) => source with { Additional = source.Additional?.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal) };
    private static JsonObject? Clone(JsonObject? source) => (JsonObject?)source?.DeepClone();
    private static bool Identifier(string value) => value.Length is > 0 and <= 128 && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');
    private bool Active(Interest entry) => !closed && interests.TryGetValue(entry.Thread.Id, out var current) && ReferenceEquals(current, entry);
    private static void Pulse(Interest entry) { var old = entry.Changed; entry.Changed = Signal(); old.TrySetResult(); }
    private static void Invalidate(Interest entry, bool owner = false)
    {
        entry.Summary = null; entry.StreamVersion = 0; entry.Revision = null; entry.Version++; entry.CompletionObservedAt = null; entry.Thread = entry.Thread with { Phase = "unknown" };
        if (owner) { entry.Owner = null; entry.OwnershipVersion++; entry.Sequence++; entry.AcceptedSequence = -1; }
        Pulse(entry);
    }
    // Binding follows a verified discovery response. Foreign state broadcasts may
    // invalidate an owner, but cannot erase a previously confirmed issue.
    private static void BindOwner(Interest entry, string owner, long generation)
    {
        if (entry.Incompatibility is { } issue && (issue.Owner != owner || issue.Generation != generation)) entry.Incompatibility = null;
        entry.Owner = owner; entry.Generation = generation; entry.DiscoveryVersion++;
    }
    // The caller holds gate; capture connection state before taking that lock.
    private DesktopCompatibilityFault? CompatibilityFailure(Interest entry, DesktopConnectionState connection)
    {
        return !closed && connection.Available && Active(entry) && entry.Incompatibility is { } issue &&
            connection.Generation == issue.Generation && entry.Generation == issue.Generation && entry.Owner == issue.Owner
                ? DesktopCompatibilityFault.UnsupportedStream(issue.Version) : null;
    }
    private DesktopCompatibilityFault? CompatibilityFailure(string id, long generation, string? owner = null)
    {
        var connection = client.CaptureState();
        lock (gate) return connection.Generation == generation && interests.TryGetValue(id, out var entry) && (owner is null || entry.Owner == owner)
            ? CompatibilityFailure(entry, connection) : null;
    }
    private void RequireCompatible(string id, long generation, string? owner = null)
    { if (CompatibilityFailure(id, generation, owner) is { } failure) throw failure; }
    private static bool RecognizableStreamChange(JsonObject parameters) => parameters["change"] is JsonObject change && (DesktopStatusProjection.Text(change["type"]) switch
    {
        "snapshot" => change["conversationState"] is JsonObject,
        "patches" => change["patches"] is JsonArray,
        _ => false
    });
    public async Task<bool> TryConnectAsync(CancellationToken cancellationToken)
    {
        lock (gate) if (closed) return false;
        try { await client.StartAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return false; }
        Interest[] entries; lock (gate) entries = interests.Values.ToArray(); foreach (var entry in entries) _ = Follow(entry);
        return client.Available;
    }
    public void Track(ThreadSummary thread)
    {
        if (!Identifier(thread.Id)) throw ApiFault.InvalidRequest();
        var connection = client.CaptureState();
        Interest entry;
        lock (gate)
        {
            if (closed) return;
            if (interests.TryGetValue(thread.Id, out var old)) { old.Thread = old.Thread with { Title = thread.Title, UpdatedAt = thread.UpdatedAt }; return; }
            if (interests.Count >= 32 && !EvictCold(connection)) return;
            entry = new(Copy(thread)) { Unfollowing = cleanupByThread.GetValueOrDefault(thread.Id, Task.CompletedTask) }; interests.Add(thread.Id, entry);
        }
        _ = Follow(entry);
    }
    private bool EvictCold(DesktopConnectionState connection)
    {
        // Retain running/input/queued work and the observed completion while its
        // observer settles and retries both fresh admission proofs.
        var cold = interests.Values.Where(value => value.Thread.Phase is "idle" or "unknown" && !value.Thread.Queued
            && (value.CompletionObservedAt is not { } at || clock.GetElapsedTime(at) > TimeSpan.FromSeconds(30)))
            .OrderBy(value => value.ForegroundOrder).ThenBy(value => value.Thread.UpdatedAt).FirstOrDefault();
        if (cold is null) return false;
        interests.Remove(cold.Thread.Id); Stop(cold); Invalidate(cold); ForgetFollowing(cold, connection); return true;
    }
    private Task Follow(Interest entry, bool force = false)
    {
        // Always acquire client state before our gate. Native callbacks arrive
        // under the client's lifecycle lock; reversing the order can deadlock.
        var state = client.CaptureState();
        lock (gate)
        {
            if (!Active(entry) || !state.Available || retirement is not null) return Task.CompletedTask;
            if (entry.Following is not null) { if (entry.FollowingSequence != entry.Sequence) entry.Refollow = true; return entry.Following; }
            if (!force && (entry.Attempts >= 3 || entry.HasRetry && clock.GetElapsedTime(entry.RetryAt) < TimeSpan.FromSeconds(3))) return Task.CompletedTask;
            if (workers.Count >= 64) return Task.CompletedTask;
            entry.RetryAt = clock.GetTimestamp(); entry.HasRetry = true; entry.Attempts++;
            var sequence = entry.Sequence;
            entry.FollowingSequence = sequence;
            var task = Task.Run(() => FollowCoreAsync(entry, state.Generation, sequence)); entry.Following = task; workers.Add(task);
            _ = task.ContinueWith(completed => { _ = completed.Exception; lock (gate) workers.Remove(completed); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }
    private async Task FollowCoreAsync(Interest entry, long generation, long sequence)
    {
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, entry.Stop.Token);
        var admitted = false;
        try
        {
            await followRequests.WaitAsync(canceled.Token).ConfigureAwait(false); admitted = true;
            Task cleanup; lock (gate) cleanup = entry.Unfollowing;
            await cleanup.WaitAsync(canceled.Token).ConfigureAwait(false);
            long observedVersion, discoveryVersion;
            lock (gate) { observedVersion = entry.Version; discoveryVersion = entry.DiscoveryVersion; }
            var reply = await client.RequestAsync(DesktopOperation.DiscoverOwner, new { hostId = "local", conversationId = entry.Thread.Id }, null, canceled.Token, generation).ConfigureAwait(false);
            var state = client.CaptureState();
            string owner;
            lock (gate)
            {
                if (!Active(entry) || entry.Sequence != sequence || !state.Available || state.Generation != generation) return;
                if (DesktopStatusProjection.Text(reply["resultType"]) != "success" || DesktopStatusProjection.Text(reply["handledByClientId"]) is not { Length: > 0 and <= 2048 } found)
                {
                    if (entry.Version == observedVersion && entry.DiscoveryVersion == discoveryVersion)
                    { ForgetFollowing(entry, state); Invalidate(entry, true); }
                    return;
                }
                owner = found;
                if (entry.Owner is not null && entry.Owner != owner) { ForgetFollowing(entry, state); entry.OwnershipVersion++; Invalidate(entry); }
                else if (entry.Generation != generation) Invalidate(entry);
                BindOwner(entry, owner, generation);
                cleanup = entry.Unfollowing;
            }
            await cleanup.WaitAsync(canceled.Token).ConfigureAwait(false);
            await client.SetFollowingAsync(entry.Thread.Id, owner, true, generation, canceled.Token, () =>
            {
                lock (gate)
                {
                    if (!Active(entry) || entry.Sequence != sequence || entry.Owner != owner) throw ApiFault.SourceChanged();
                    entry.AcceptedSequence = sequence; entry.FollowOwner = owner; entry.FollowGeneration = generation;
                }
            }).ConfigureAwait(false);
        }
        catch { lock (gate) if (Active(entry) && entry.Generation == generation) Invalidate(entry); }
        finally
        {
            if (admitted) followRequests.Release();
            bool again;
            lock (gate) { entry.Following = null; again = Active(entry) && entry.Refollow; entry.Refollow = false; }
            if (again) _ = Follow(entry, true);
        }
    }
    private void Receive(JsonObject message)
    {
        var connection = client.CaptureState();
        var method = DesktopStatusProjection.Text(message["method"]); var version = DesktopStatusProjection.Number(message["version"]);
        // Other clients can broadcast read/display state, membership, archive
        // or follow changes for this conversation. Only stream state and the
        // audited queue event identify its owner and may erase a running baseline.
        if (method != "thread-stream-state-changed" && (method != "thread-queued-followups-changed" || version != 2)) return;
        var supportedStreamVersion = version is 11 or 13;
        if (message["params"] is not JsonObject parameters || DesktopStatusProjection.Text(parameters["hostId"]) != "local" || DesktopStatusProjection.Text(parameters["conversationId"]) is not { } id || !Identifier(id)) return;
        Interest? retry = null; DesktopStatusChange? changeEvent = null;
        lock (gate)
        {
            if (closed || !connection.Available) return;
            if (!interests.TryGetValue(id, out var entry) && Changed is not null && method == "thread-stream-state-changed" && supportedStreamVersion)
            {
                if (interests.Count >= 32) EvictCold(connection);
                if (interests.Count < 32) { entry = new(new(id, "Chat", clock.GetUtcNow().ToUnixTimeMilliseconds(), "unknown", false, null)) { Unfollowing = cleanupByThread.GetValueOrDefault(id, Task.CompletedTask) }; interests.Add(id, entry); retry = entry; }
            }
            if (entry is null) return;
            if (entry.Owner is not null && (entry.Owner != DesktopStatusProjection.Text(message["sourceClientId"]) || entry.Generation != connection.Generation))
            { ForgetFollowing(entry, connection); Invalidate(entry, true); entry.HasRetry = false; entry.Attempts = 0; retry = entry; }
            else if (method == "thread-queued-followups-changed" && version == 2)
            { entry.Thread = entry.Thread with { Queued = parameters["messages"] is JsonArray { Count: > 0 } }; entry.Version++; Pulse(entry); }
            else if (method == "thread-stream-state-changed" && entry.AcceptedSequence == entry.Sequence)
            {
                var previous = entry.Summary;
                if (!supportedStreamVersion && version is { } unsupported && unsupported is >= 1 and <= int.MaxValue && unsupported == Math.Truncate(unsupported) &&
                    entry.Owner is not null && entry.Owner == DesktopStatusProjection.Text(message["sourceClientId"]) && entry.Generation == connection.Generation &&
                    entry.FollowOwner == entry.Owner && entry.FollowGeneration == connection.Generation && RecognizableStreamChange(parameters))
                {
                    Invalidate(entry); entry.Incompatibility = new(entry.Owner, connection.Generation, (int)unsupported);
                }
                else
                {
                    try
                    {
                        if (!supportedStreamVersion || parameters["change"] is not JsonObject change) throw new InvalidDataException();
                        var kind = DesktopStatusProjection.Text(change["type"]);
                        if (kind == "snapshot" && change["conversationState"] is JsonObject snapshot)
                        { entry.Summary = DesktopStatusProjection.Summary(snapshot); entry.Revision = DesktopStatusProjection.Number(change["revision"]); entry.Attempts = 0; }
                        else if (kind == "patches" && entry.Summary is not null && entry.Revision is not null && DesktopStatusProjection.Number(change["baseRevision"]) == entry.Revision && change["patches"] is JsonArray patches)
                        { entry.Summary = DesktopStatusProjection.Patch(entry.Summary, patches); entry.Revision = DesktopStatusProjection.Number(change["revision"]); }
                        else throw new InvalidDataException();
                        entry.StreamVersion = (int)version!.Value; entry.Incompatibility = null;
                        if (PushTransitions.Transition(id, false, previous, entry.Summary)?.Kind == "completed") entry.CompletionObservedAt = clock.GetTimestamp();
                        entry.Version++; entry.Thread = entry.Thread with { Phase = DesktopStatusProjection.Phase(entry.Summary) }; Pulse(entry);
                    }
                    catch { Invalidate(entry); retry = entry; }
                }
                var capturedVersion = entry.Version; var capturedOwner = entry.Owner; var captured = entry;
                var capturedSummary = entry.Summary;
                var capturedOwnership = entry.OwnershipVersion;
                changeEvent = new(Copy(entry.Thread), Clone(previous), Clone(entry.Summary), () => Current(captured, capturedOwner, connection.Generation, capturedVersion, true),
                    () => CurrentPushState(captured, capturedOwner, connection.Generation, capturedSummary), () => Current(captured, capturedOwner, connection.Generation, ownershipVersion: capturedOwnership),
                    () => Current(captured, capturedOwner, connection.Generation, capturedVersion, ownershipVersion: capturedOwnership));
            }
        }
        if (retry is not null) _ = Follow(retry);
        if (changeEvent is not null) Changed?.Invoke(changeEvent);
    }
    private bool Current(Interest entry, string? owner, long generation, long? version = null, bool idle = false, long? ownershipVersion = null)
    {
        var connection = client.CaptureState();
        lock (gate) return connection.Available && connection.Generation == generation && Active(entry) && entry.Owner == owner && entry.Generation == generation &&
            (version is null || entry.Version == version) && (ownershipVersion is null || entry.OwnershipVersion == ownershipVersion) && (!idle || entry.Thread.Phase == "idle" && !entry.Thread.Queued);
    }
    private bool CurrentPushState(Interest entry, string? owner, long generation, JsonObject? summary)
    {
        var connection = client.CaptureState();
        lock (gate) return connection.Available && connection.Generation == generation && Active(entry) && entry.Owner == owner && entry.Generation == generation &&
            summary is not null && ReferenceEquals(entry.Summary, summary) && entry.Thread.Phase == "idle";
    }
    private void Disconnected()
    {
        lock (gate)
        {
            // Old cleanup tasks are still drained as workers, but their failed
            // barriers cannot prevent following on a replacement connection.
            cleanupByThread.Clear();
            foreach (var entry in interests.Values) { entry.Incompatibility = null; entry.FollowOwner = null; entry.Unfollowing = Task.CompletedTask; Invalidate(entry, true); entry.Attempts = 0; entry.HasRetry = false; }
        }
    }
    public ThreadSummary[] Observed() { lock (gate) return interests.Values.Select(entry => Copy(entry.Thread)).ToArray(); }
    public void RefreshSubscriptions()
    {
        Interest[] entries;
        lock (gate)
        {
            entries = interests.Values.Where(entry => entry.Summary is null).ToArray();
            foreach (var entry in entries) if (entry.Attempts >= 3 && entry.HasRetry && clock.GetElapsedTime(entry.RetryAt) >= TimeSpan.FromSeconds(63)) entry.Attempts = 0;
        }
        foreach (var entry in entries) _ = Follow(entry);
    }
    private void ForgetFollowing(Interest entry, DesktopConnectionState connection)
    {
        // Caller holds gate. Publish work before it can start, including when a
        // concurrent shutdown cancels the worker before its first await.
        if (closed || !connection.Available || entry.FollowOwner is null) return;
        if (entry.FollowGeneration != connection.Generation) { entry.FollowOwner = null; return; }
        if (workers.Count >= 64)
        {
            // Never orphan an admitted native follow when cleanup is saturated.
            // Retire only this observer generation; future read-only reconnect
            // uses the ordinary backoff and no mutation is replayed.
            if (retirement is null)
            {
                var retiring = Task.Run(() => client.RetireAsync(connection.Generation)); retirement = retiring; workers.Add(retiring);
                _ = retiring.ContinueWith(completed => { _ = completed.Exception; lock (gate) { workers.Remove(completed); retirement = null; } }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            return;
        }
        var owner = entry.FollowOwner; var id = entry.Thread.Id;
        var previous = cleanupByThread.GetValueOrDefault(id, Task.CompletedTask);
        var task = Task.Run(async () => { await previous.ConfigureAwait(false); await client.SetFollowingAsync(id, owner, false, connection.Generation, lifetime.Token).ConfigureAwait(false); });
        entry.FollowOwner = null; entry.Unfollowing = task; cleanupByThread[id] = task; workers.Add(task);
        _ = task.ContinueWith(completed =>
        {
            _ = completed.Exception;
            lock (gate) { workers.Remove(completed); if (cleanupByThread.TryGetValue(id, out var current) && ReferenceEquals(current, completed)) cleanupByThread.Remove(id); }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
    public void Unwatch(string id)
    {
        var connection = client.CaptureState(); Interest? entry;
        lock (gate) { if (!interests.Remove(id, out entry)) return; Stop(entry); Invalidate(entry); ForgetFollowing(entry, connection); }
    }
    private static void Stop(Interest entry)
    {
        entry.Stop.Cancel();
        if (entry.Following is null) entry.Stop.Dispose();
        else _ = entry.Following.ContinueWith(_ => entry.Stop.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
    public ValueTask DisposeAsync()
    {
        // Cleanup calls the client, whose callbacks acquire our gate. Start it
        // after publishing under gate rather than reversing that lock order.
        lock (gate) { closed = true; return new(disposal ??= Task.Run(DisposeCoreAsync)); }
    }
    private async Task DisposeCoreAsync()
    {
        client.Broadcast -= Receive; client.Disconnected -= Disconnected;
        await lifetime.CancelAsync().ConfigureAwait(false);
        // Closing the owned observer also removes all native follows, including
        // a detached interest whose unsubscribe was canceled before admission.
        await client.DisposeAsync().ConfigureAwait(false); Task[] active;
        lock (gate) { foreach (var entry in interests.Values) { Stop(entry); Invalidate(entry, true); } interests.Clear(); active = workers.ToArray(); }
        try { await Task.WhenAll(active).ConfigureAwait(false); } catch { /* only owned read/follow workers */ }
    }
}
