using CodexMobile.Contracts;
using CodexMobile.Core.Codex;
using static CodexMobile.Core.History.HistoryWire;

namespace CodexMobile.Core.History;

public sealed partial class LazyHistoryIndex
{
    private sealed class TailEntry(string id, SourceSnapshot snapshot, long touched, long order)
    {
        public string Id { get; } = id;
        public SourceSnapshot Snapshot { get; } = snapshot;
        public HistoryPage? Page;
        public long FetchedAt, Touched = touched, Size;
        public long Order = order;
        public bool Active;
    }
    private readonly Dictionary<string, TailEntry> tails = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<HistoryPage>> tailPending = new(StringComparer.Ordinal);
    private Task? tailMaintenance;
    private long tailOrder;
    public int CacheEntries { get { lock (gate) return tails.Count; } }
    public long CacheBytes { get { lock (gate) return tails.Values.Sum(entry => entry.Size); } }

    // The same bounded first-page cache serves foreground reads and the host's
    // explicit background pass. Group bodies still use their separate lazy index.
    public Task<HistoryPage> TailAsync(string id, string epoch, CancellationToken ct) =>
        TailAsync(id, epoch, ct, null, Interlocked.Increment(ref tailOrder));

    private Task<HistoryPage> TailAsync(string id, string epoch, CancellationToken ct, SourceSnapshot? maintenance, long order)
    {
        HistoryQuery.Validate(id, null);
        var touched = clock.GetTimestamp();
        return Own(id, epoch, ct, async (scope, token) =>
        {
            Task<HistoryPage> work; var key = Key(scope, id, "tail");
            lock (gate)
            {
                Check(scope);
                if (maintenance is not null) RequireTailSource(maintenance);
                if (!tails.TryGetValue(key, out var entry))
                {
                    SweepTails();
                    if (tails.Count >= 32)
                    {
                        var oldest = tails.Where(pair => !pair.Value.Active).OrderBy(pair => pair.Value.Touched).ThenBy(pair => pair.Value.Order).FirstOrDefault();
                        if (oldest.Value is null) throw new ApiFault(503, "observation_limit", "The PC is already observing its maximum number of active sessions.", true);
                        ForgetTail(oldest.Value); tails.Remove(oldest.Key);
                    }
                    entry = new(id, scope.Snapshot, touched, order); tails[key] = entry;
                }
                // Preserve synchronous legacy access order across asynchronous
                // identity checks, including an older request for the same chat.
                entry.Touched = Math.Max(entry.Touched, touched); entry.Order = Math.Min(entry.Order, order);
                if (entry.Page is { } cached && clock.GetElapsedTime(entry.FetchedAt) < TimeSpan.FromSeconds(2)) return Clone(cached);
                if (!tailPending.TryGetValue(key, out work!))
                {
                    if (builds.Count >= 32) throw LazyGroupProjection.Unavailable();
                    scope.Owners++;
                    work = Task.Run(async () =>
                    {
                        Check(scope);
                        var page = maintenance is null
                            ? await history.HistoryAsync(id, scope.Epoch, null, false, lifetime.Token).ConfigureAwait(false)
                            : await history.ObserveTailAsync(id, scope.Epoch, lifetime.Token).ConfigureAwait(false);
                        Check(scope); HistoryQuery.ValidatePage(id, page); var owned = Clone(page);
                        lock (gate)
                        {
                            Check(scope);
                            // Capacity eviction only removes cache ownership.
                            // A valid already-started read may still finish;
                            // explicit invalidation/source changes fail Check above.
                            if (!tails.TryGetValue(key, out var current) || !ReferenceEquals(current, entry)) return owned;
                            entry.Page = owned; entry.Size = Bytes(owned); entry.FetchedAt = clock.GetTimestamp();
                            if (tails.Values.Sum(value => value.Size) > 16 * 1024 * 1024)
                            { tails.Remove(key); throw new ApiFault(503, "cache_budget_exceeded", "PC cache is full.", true); }
                        }
                        return owned;
                    });
                    tailPending[key] = work; builds.Add(work);
                    _ = work.ContinueWith(done =>
                    {
                        _ = done.Exception;
                        lock (gate) { Release(scope); builds.Remove(done); if (tailPending.TryGetValue(key, out var current) && ReferenceEquals(done, current)) tailPending.Remove(key); }
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
            }
            var result = await work.WaitAsync(token).ConfigureAwait(false); Check(scope); return Clone(result);
        });
    }

    public Task MaintainAsync(string expectedEpoch, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested(); Task work;
        lock (gate)
        {
            if (closed) throw ApiFault.SourceChanged();
            if (tailMaintenance is { IsCompleted: false }) work = tailMaintenance;
            else
            {
                work = tailMaintenance = Task.Run(() => MaintainTails(expectedEpoch));
                _ = work.ContinueWith(done => { _ = done.Exception; lock (gate) if (ReferenceEquals(tailMaintenance, done)) tailMaintenance = null; }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        return work.WaitAsync(ct);
    }

    private async Task MaintainTails(string expectedEpoch)
    {
        if (await source.IdentityAsync(lifetime.Token).ConfigureAwait(false) != expectedEpoch) throw ApiFault.SourceChanged();
        var snapshot = source is ISourceSnapshotProvider provider ? provider.CaptureSnapshot(expectedEpoch) : new SourceSnapshot(expectedEpoch, 0, () => { });
        var observed = source is ISourceObservations observations ? observations.Observed(snapshot) : [];
        var active = observed.Where(row => row.Phase is "running" or "waiting" || row.Queued).Select(row => row.Id).Distinct(StringComparer.Ordinal).ToArray();
        var activeSet = active.ToHashSet(StringComparer.Ordinal);
        lock (gate)
        {
            SelectSource(snapshot);
            foreach (var entry in tails.Values)
            {
                if (entry.Active && !activeSet.Contains(entry.Id)) entry.Touched = clock.GetTimestamp();
                entry.Active = activeSet.Contains(entry.Id);
            }
        }
        // Reserve the legacy observation order before scheduling. Equal-time LRU
        // selection must not depend on which worker or identity check wins.
        var count = Math.Min(32, active.Length);
        var firstOrder = Interlocked.Add(ref tailOrder, count) - count + 1;
        var options = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = lifetime.Token };
        await Parallel.ForEachAsync(Enumerable.Range(0, count), options, async (i, ct) =>
        {
            snapshot.RequireCurrent();
            var id = active[i];
            try
            {
                await TailAsync(id, expectedEpoch, ct, snapshot, firstOrder + i).ConfigureAwait(false);
                lock (gate)
                {
                    RequireTailSource(snapshot);
                    if (tails.TryGetValue(Encode(new[] { expectedEpoch, id, "tail" }), out var entry)) entry.Active = true;
                }
            }
            catch (Exception) when (!lifetime.IsCancellationRequested) { /* One failed warm-up does not cancel other observed chats. */ }
        }).ConfigureAwait(false);
        if (await source.IdentityAsync(lifetime.Token).ConfigureAwait(false) != expectedEpoch) throw ApiFault.SourceChanged();
        lock (gate) { RequireTailSource(snapshot); SweepTails(); }
    }

    private void RequireTailSource(SourceSnapshot snapshot)
    {
        snapshot.RequireCurrent();
        if (closed || epoch != snapshot.Epoch || sourceVersion != snapshot.Version) throw ApiFault.SourceChanged();
    }
    private void SweepTails()
    {
        foreach (var pair in tails.Where(pair => !pair.Value.Active && !tailPending.ContainsKey(pair.Key) && clock.GetElapsedTime(pair.Value.Touched) >= TimeSpan.FromMinutes(10)).ToArray())
        { ForgetTail(pair.Value); tails.Remove(pair.Key); }
    }
    private void ForgetTail(TailEntry entry)
    {
        if (source is not ISourceObservations observations) return;
        try { observations.Unwatch(entry.Id, entry.Snapshot); }
        catch (ApiFault error) when (error.Code == "source_changed") { /* A previous incarnation cannot release a new observer. */ }
    }
}
