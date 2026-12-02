using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Queues;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Composer;

/// <summary>Releases only subscriptions opened by the Bridge's native connection.</summary>
internal sealed class NativeSessionHandoff : IAsyncDisposable
{
    private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(2);
    // The Push observer polls every five seconds and can retry durable
    // admission for thirty seconds after observing the completed turn.
    private static readonly TimeSpan CompletionGrace = TimeSpan.FromSeconds(45);
    private readonly NativeSourceContext source;
    private readonly NativeRpc rpc;
    private readonly TimeProvider clock;
    private readonly CancellationTokenSource lifetime = new();
    private readonly object gate = new();
    private readonly Dictionary<(string Id, long Generation), Lease> leases = new();
    private readonly Task worker;
    private Task? closing;

    private sealed class Lease
    {
        internal int Holds;
        internal bool Subscribed;
        internal bool PreserveCompletion;
        internal TaskCompletionSource? Releasing;
        internal string? IdleTurn;
        internal long IdleSince;
    }

    private sealed class Hold(NativeSessionHandoff owner, (string, long) key, Lease lease) : IDisposable
    {
        private int released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) != 0) return;
            lock (owner.gate)
            {
                lease.Holds--;
                if (lease.Holds == 0 && !lease.Subscribed) owner.leases.Remove(key);
            }
        }
    }

    internal NativeSessionHandoff(NativeSourceContext source, NativeRpc rpc, TimeProvider clock, bool runWorker = true)
    {
        this.source = source;
        this.rpc = rpc;
        this.clock = clock;
        worker = runWorker ? Task.Run(RunAsync) : Task.CompletedTask;
    }

    internal async Task<IDisposable> HoldAsync(string id, NativeReadScope scope, CancellationToken ct)
    {
        var key = (id, scope.Generation);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            source.Check(scope);
            Task releasing;
            lock (gate)
            {
                if (closing is not null) throw ApiFault.SourceChanged();
                if (!leases.TryGetValue(key, out var lease)) leases.Add(key, lease = new());
                if (lease.Releasing is null)
                {
                    lease.Holds++;
                    lease.IdleTurn = null;
                    return new Hold(this, key, lease);
                }
                releasing = lease.Releasing.Task;
            }
            await releasing.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    // Record the known ID before post-ACK source checks. A canceled caller
    // or a later readback failure still leaves a Bridge subscription to drain.
    internal void Track(string id, NativeReadScope scope, bool preserveCompletion = true)
    {
        lock (gate)
        {
            if (closing is not null) return;
            var key = (id, scope.Generation);
            if (!leases.TryGetValue(key, out var lease)) leases.Add(key, lease = new());
            lease.Subscribed = true;
            lease.PreserveCompletion |= preserveCompletion;
        }
    }

    private async Task RunAsync()
    {
        using var timer = new PeriodicTimer(SweepInterval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(lifetime.Token).ConfigureAwait(false))
                await SweepAsync(lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    internal async Task SweepAsync(CancellationToken ct)
    {
        var connection = rpc.CaptureState();
        if (!connection.Available) return;
        (string Id, long Generation)[] candidates;
        lock (gate)
        {
            foreach (var (key, lease) in leases.ToArray())
                if (key.Generation != connection.Generation && lease.Holds == 0 && lease.Releasing is null) leases.Remove(key);
            candidates = leases.Where(row => row.Key.Generation == connection.Generation && row.Value.Subscribed)
                .Select(row => row.Key).ToArray();
        }
        await Parallel.ForEachAsync(candidates, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, ReleaseAsync).ConfigureAwait(false);
    }

    internal async Task<bool> RequestReleaseAsync(string id, NativeReadScope scope, CancellationToken ct)
    {
        source.Check(scope);
        var connection = rpc.CaptureState();
        if (!connection.Available || connection.Generation != scope.Generation) throw ApiFault.SourceChanged();
        var key = (id, scope.Generation);
        lock (gate)
        {
            if (closing is not null || !leases.TryGetValue(key, out var lease) || !lease.Subscribed) return false;
        }
        // Preserve command holds and normal completion grace on the tracked connection.
        await ReleaseAsync(key, ct).ConfigureAwait(false);
        source.Check(scope);
        return true;
    }

    private async ValueTask ReleaseAsync((string Id, long Generation) key, CancellationToken ct)
    {
        Lease lease;
        TaskCompletionSource releasing;
        lock (gate)
        {
            if (closing is not null || !leases.TryGetValue(key, out lease!) || !lease.Subscribed ||
                lease.Holds != 0 || lease.Releasing is not null) return;
            lease.Releasing = releasing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        var released = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            released = await ReleaseIfIdleAsync(key, lease, timeout.Token).ConfigureAwait(false);
        }
        catch (ApiFault) { lease.IdleTurn = null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { lease.IdleTurn = null; }
        finally
        {
            lock (gate)
            {
                if (released) leases.Remove(key);
                lease.Releasing = null;
                releasing.TrySetResult();
            }
        }
    }

    private async Task<bool> ReleaseIfIdleAsync((string Id, long Generation) key, Lease lease, CancellationToken ct)
    {
        // These reads and unsubscribe concern the same physical connection's
        // subscription, even if an identity read has since changed the epoch.
        // Neither this path nor a retry can resume a chat or issue a turn.
        var (id, generation) = key;
        Task<JsonElement> Read(string method, object parameters) => rpc.ReadAsync(method, parameters, ct, generation);
        var metadata = new { threadId = id, includeTurns = false };
        async Task<string?> Runtime()
        {
            var thread = Field(await Read("thread/read", metadata).ConfigureAwait(false), "thread");
            if (Text(Field(thread, "id")) != id || Bytes(thread) > 1048576) return null;
            var status = Field(thread, "status");
            var flags = Field(status, "activeFlags");
            return flags.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null || flags.ValueKind == JsonValueKind.Array && flags.GetArrayLength() == 0
                ? Text(Field(status, "type")) : null;
        }

        var runtime = await Runtime().ConfigureAwait(false);
        if (runtime == "notLoaded") return true;
        if (runtime != "idle") { lease.IdleTurn = null; return false; }

        var history = await Read("thread/turns/list", new { threadId = id, limit = 1, sortDirection = "desc", itemsView = "summary" }).ConfigureAwait(false);
        var turns = Field(history, "data");
        if (Bytes(history) > 4 * 1024 * 1024 || turns.ValueKind != JsonValueKind.Array || turns.GetArrayLength() > 1)
        { lease.IdleTurn = null; return false; }
        if (turns.GetArrayLength() == 1)
        {
            var latest = turns[0];
            var turnId = Text(Field(latest, "id"));
            if (turnId is null || !Identifier(turnId) || Text(Field(latest, "status")) is not ("completed" or "interrupted" or "failed"))
            { lease.IdleTurn = null; return false; }
            if (lease.PreserveCompletion && lease.IdleTurn != turnId)
            {
                lease.IdleTurn = turnId;
                lease.IdleSince = clock.GetTimestamp();
                return false;
            }
            if (lease.PreserveCompletion && clock.GetElapsedTime(lease.IdleSince) < CompletionGrace) return false;
        }
        else if (Field(history, "nextCursor").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        { lease.IdleTurn = null; return false; }

        var queue = await Read("thread/queue/list", new { threadId = id, limit = 20 }).ConfigureAwait(false);
        if (NativeQueueProjection.Source(queue).Length != 0 || Field(queue, "nextCursor").ValueKind != JsonValueKind.Null) return false;
        var goal = GoalProjection.Project(id, await Read("thread/goal/get", new { threadId = id }).ConfigureAwait(false));
        if (!goal.GoalKnown || goal.Goal?.Status == "active") return false;
        if (await Runtime().ConfigureAwait(false) != "idle") { lease.IdleTurn = null; return false; }
        var result = await rpc.CommandAsync(NativeCommand.UnsubscribeThread, new { threadId = id }, ct, generation).ConfigureAwait(false);
        return Text(Field(result, "status")) is "unsubscribed" or "notLoaded" or "notSubscribed";
    }

    public ValueTask DisposeAsync()
    {
        lock (gate) return new(closing ??= Task.Run(CloseAsync));
    }

    private async Task CloseAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        await worker.ConfigureAwait(false);
        lifetime.Dispose();
    }
}
