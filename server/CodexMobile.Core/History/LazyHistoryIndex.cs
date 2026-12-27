using CodexMobile.Contracts;
using CodexMobile.Core.Codex;
using static CodexMobile.Core.History.HistoryWire;

namespace CodexMobile.Core.History;

/// <summary>PC-side projected history index. Closed HTTP groups never carry their bodies.</summary>
public sealed partial class LazyHistoryIndex(IHistorySource history, ITimelineSource timeline, ICodexSource source, TimeProvider clock) : IAsyncDisposable
{
    private sealed class Scope(SourceSnapshot snapshot, long version, string id)
    {
        public SourceSnapshot Snapshot { get; } = snapshot;
        public long Version { get; } = version;
        public string Id { get; } = id;
        public string Epoch => Snapshot.Epoch;
        public int Owners = 1;
        public bool Invalidated;
    }
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim builders = new(2, 2);
    private sealed record CachedEntry(HistoryIndexEntry Entry, long At, long Order);
    private readonly Dictionary<string, CachedEntry> entries = new(StringComparer.Ordinal);
    private long useOrder;
    private readonly Dictionary<string, HistoryTurn> metadata = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<HistoryIndexEntry>> pending = new(StringComparer.Ordinal);
    private readonly HashSet<Task> builds = [], readers = [];
    private readonly HashSet<Scope> scopes = [];
    private string? epoch;
    private long version;
    private long sourceVersion;
    private bool closed;
    private Task? disposal;
    private long metricBuilds, metricSourcePages, metricGroupReads, metricHits;
    public GroupedHistoryMetrics Metrics => new(Interlocked.Read(ref metricBuilds), Interlocked.Read(ref metricSourcePages), Interlocked.Read(ref metricGroupReads), Interlocked.Read(ref metricHits));
    private void SelectSource(SourceSnapshot snapshot)
    {
        snapshot.RequireCurrent(); if (closed) throw ApiFault.SourceChanged();
        if (epoch != snapshot.Epoch || sourceVersion != snapshot.Version)
        { epoch = snapshot.Epoch; sourceVersion = snapshot.Version; version++; entries.Clear(); metadata.Clear(); pending.Clear(); tails.Clear(); tailPending.Clear(); }
    }
    public void Invalidate(string id)
    {
        HistoryQuery.Validate(id, null);
        lock (gate)
        {
            foreach (var scope in scopes.Where(scope => scope.Id == id)) scope.Invalidated = true;
            static bool Belongs(string key, string thread) => Decode(key)[1].GetString() == thread;
            foreach (var key in entries.Keys.Where(key => Belongs(key, id)).ToArray()) entries.Remove(key);
            foreach (var key in metadata.Keys.Where(key => Belongs(key, id)).ToArray()) metadata.Remove(key);
            foreach (var key in tails.Keys.Where(key => Belongs(key, id)).ToArray()) tails.Remove(key);
            foreach (var key in tailPending.Keys.Where(key => Belongs(key, id)).ToArray()) tailPending.Remove(key);
            foreach (var key in pending.Keys.Where(key => Belongs(Decode(key)[0].GetString()!, id)).ToArray()) pending.Remove(key);
        }
    }
    private void Release(Scope scope) { if (--scope.Owners == 0) scopes.Remove(scope); }
    private static string Key(Scope scope, string id, string turn) => Encode(new[] { scope.Epoch, id, turn });
    private void Check(Scope scope) { scope.Snapshot.RequireCurrent(); lock (gate) if (closed || scope.Invalidated || epoch != scope.Epoch || version != scope.Version) throw ApiFault.SourceChanged(); }
    private async Task Verify(Scope scope, CancellationToken ct)
    { Check(scope); if (await source.IdentityAsync(ct).ConfigureAwait(false) != scope.Epoch) throw ApiFault.SourceChanged(); Check(scope); }
    private Task<T> Own<T>(string id, string requestedEpoch, CancellationToken ct, Func<Scope, CancellationToken, Task<T>> read)
    {
        lock (gate)
        {
            if (closed) throw ApiFault.SourceChanged(); if (readers.Count >= 32) throw LazyGroupProjection.Unavailable();
            var task = Task.Run(async () =>
            {
                Scope? selected = null;
                try
                {
                using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token); var token = canceled.Token;
                if (await source.IdentityAsync(token).ConfigureAwait(false) != requestedEpoch) throw ApiFault.SourceChanged();
                var snapshot = source is ISourceSnapshotProvider provider ? provider.CaptureSnapshot(requestedEpoch) : new SourceSnapshot(requestedEpoch, 0, () => { }); Scope scope;
                lock (gate)
                {
                    if (closed) throw ApiFault.SourceChanged();
                    SelectSource(snapshot);
                    scope = selected = new(snapshot, version, id); scopes.Add(scope);
                }
                var result = await read(scope, token).ConfigureAwait(false); await Verify(scope, token).ConfigureAwait(false); return result;
                }
                finally { if (selected is not null) lock (gate) Release(selected); }
            });
            readers.Add(task); _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) readers.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default); return task;
        }
    }
    private void Remember(Scope scope, string id, HistoryTurn turn)
    {
        var copy = Clone(turn with { Outline = null, Settings = null }); var key = Key(scope, id, turn.Id);
        lock (gate) { Check(scope); metadata.Remove(key); metadata[key] = copy; while (metadata.Count > 128) metadata.Remove(metadata.Keys.First()); }
    }
    private async Task<HistoryTurn> FindTurn(Scope scope, string id, string turnId, CancellationToken ct)
    {
        lock (gate) { Check(scope); if (metadata.TryGetValue(Key(scope, id, turnId), out var old) && old.Status == "completed") return old; }
        var started = clock.GetTimestamp(); var seen = new HashSet<string>(StringComparer.Ordinal); string? cursor = null;
        for (var pageIndex = 0; pageIndex < 256 && clock.GetElapsedTime(started) < TimeSpan.FromSeconds(8); pageIndex++)
        {
            var page = await history.LookupHistoryAsync(id, scope.Epoch, cursor, ct).ConfigureAwait(false); Check(scope); ValidateHistory(id, page);
            foreach (var turn in page.Turns) Remember(scope, id, turn);
            if (page.Turns.FirstOrDefault(turn => turn.Id == turnId) is { } found) return found;
            if (page.NextCursor is null) break; if (!seen.Add(page.NextCursor)) throw LazyGroupProjection.Unavailable(); cursor = page.NextCursor;
        }
        throw new ApiFault(404, "turn_unavailable", "The requested history turn is unavailable.");
    }
    private static void ValidateHistory(string id, HistoryPage page)
    { if (page.ThreadId != id || page.Turns.Length > 10 || Bytes(page) > HistoryReadLimits.ResponseBytes) throw LazyGroupProjection.Unavailable(); }
    private Task<HistoryIndexEntry> Entry(Scope scope, string id, HistoryTurn turn, HistoryWindow? previous = null)
    {
        var startCursor = previous?.NextSource;
        var key = startCursor is null ? Key(scope, id, turn.Id) : Encode(new[] { scope.Epoch, id, turn.Id, "older", Hash(startCursor) });
        // A later rollout observation changes the response, not the event window.
        var fingerprint = Revision(turn with { Outline = null, Settings = null }); var workKey = Encode(new[] { key, fingerprint });
        lock (gate)
        {
            Check(scope);
            if (entries.TryGetValue(key, out var old) && old.Entry.Fingerprint == fingerprint && clock.GetElapsedTime(old.At) < TimeSpan.FromSeconds(startCursor is not null || turn.Status == "completed" ? 600 : 2))
            { entries[key] = old with { Order = ++useOrder }; Interlocked.Increment(ref metricHits); return Task.FromResult(old.Entry); }
            if (pending.TryGetValue(workKey, out var existing)) return existing;
            if (builds.Count >= 32) throw LazyGroupProjection.Unavailable();
            scope.Owners++;
            var task = Task.Run(async () =>
            {
                await builders.WaitAsync(lifetime.Token).ConfigureAwait(false);
                try
                {
                    Check(scope); var value = await Build(scope, id, turn, fingerprint, previous).ConfigureAwait(false); Check(scope);
                    lock (gate)
                    {
                        Check(scope);
                        // Polling can move the live tail while the reader is paging back.
                        // Keep its previous boundary under the same LRU and source fences.
                        if (entries.Remove(key, out var prior) && prior.Entry.Window is { } window &&
                            window.Token != value.Window?.Token && window.Matches(turn, fingerprint))
                            entries[Encode(new[] { scope.Epoch, id, turn.Id, "saved", window.Token })] = prior;
                        entries[key] = new(value, clock.GetTimestamp(), ++useOrder);
                        while (entries.Count > 64 || entries.Values.Sum(item => (long)item.Entry.Size) > 32 * 1024 * 1024)
                            entries.Remove(entries.MinBy(pair => pair.Value.Order).Key);
                    }
                    return value;
                }
                finally { builders.Release(); }
            });
            pending[workKey] = task; builds.Add(task);
            _ = task.ContinueWith(done =>
            {
                _ = done.Exception;
                lock (gate) { Release(scope); builds.Remove(done); if (pending.TryGetValue(workKey, out var current) && ReferenceEquals(done, current)) pending.Remove(workKey); }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default); return task;
        }
    }
    private async Task<HistoryIndexEntry> Build(Scope scope, string id, HistoryTurn turn, string fingerprint, HistoryWindow? previous)
    {
        Interlocked.Increment(ref metricBuilds);
        var started = clock.GetTimestamp(); var cursors = new HashSet<string>(StringComparer.Ordinal); var seen = new HashSet<string>(StringComparer.Ordinal); var pages = new List<TimelineEvent[]>(); var size = 0; var partial = false;
        var cursor = previous?.NextSource;
        if (cursor is not null) cursors.Add(cursor);
        var sourceEventKinds = new Dictionary<string, TimelineSourceEventKind>(StringComparer.Ordinal);
        // An event page read while the turn was running may precede the final answer.
        var completedRevision = turn.Status == "completed" ? fingerprint : null;
        // Bound a single read, not the lifetime of the turn. Leave headroom for
        // projection and serialization within the 4.5 s history deadline.
        const int windowBytes = 8 * 1024 * 1024;
        for (var pageIndex = 0; pageIndex < 32; pageIndex++)
        {
            Check(scope); var page = await timeline.EventsAsync(id, turn.Id, scope.Epoch, cursor, completedRevision, lifetime.Token).ConfigureAwait(false); Interlocked.Increment(ref metricSourcePages); Check(scope);
            var bytes = Bytes(page);
            if (page.ThreadId != id || page.TurnId != turn.Id || page.Events.Length > 60 || bytes > windowBytes || page.Events.Any(value => value.Kind == "group")) throw LazyGroupProjection.Unavailable();
            if (page.OlderCursor is { } next && (!CursorRules.WithinBudget(next) || !cursors.Add(next))) throw LazyGroupProjection.Unavailable();
            if (size + bytes > windowBytes) break; // Resume at this whole page, not its successor.
            size += bytes;
            var events = page.Events.Where(value => seen.Add(value.Id)).ToArray();
            foreach (var value in events)
                if (page.SourceEventKinds.TryGetValue(value.Id, out var sourceKind)) sourceEventKinds.Add(value.Id, sourceKind);
            pages.Add(events); partial |= page.Truncated;
            cursor = page.OlderCursor;
            if (cursor is null || clock.GetElapsedTime(started) >= TimeSpan.FromSeconds(2)) break;
        }
        pages.Reverse();
        var ordered = pages.SelectMany(page => page).ToArray();
        var editable = turn.Messages.FirstOrDefault(message => message.Role == "user" && message.EditableStart);
        if (editable is not null)
        {
            var index = Array.FindIndex(ordered, value =>
                value.Message is { Role: "user" } candidate && candidate.Id == editable.Id && candidate.Text == editable.Text);
            if (index >= 0 && ordered[index].Message is { } message)
                ordered[index] = ordered[index] with { Message = message with { EditableStart = true } };
        }
        var entry = LazyGroupProjection.Build(scope.Epoch, id, turn, fingerprint, Clone(ordered),
            partial, clock.GetUtcNow().ToUnixTimeMilliseconds(), sourceEventKinds,
            olderWindow: previous is not null, hasEarlierWindow: cursor is not null);
        return previous is null && cursor is null ? entry : HistoryWindow.Bind(entry, turn, scope.Version, previous, cursor);
    }
    public ValueTask DisposeAsync() { lock (gate) { closed = true; return new(disposal ??= Task.Run(Drain)); } }
    private async Task Drain()
    {
        await lifetime.CancelAsync().ConfigureAwait(false); Task[] active; lock (gate) { entries.Clear(); metadata.Clear(); pending.Clear(); tails.Clear(); tailPending.Clear(); active = readers.Concat(builds).Concat(tailMaintenance is { } maintenance ? new[] { maintenance } : []).ToArray(); }
        try { await Task.WhenAll(active).ConfigureAwait(false); } catch { }
    }
}
