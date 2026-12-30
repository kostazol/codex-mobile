using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Persistence;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public sealed partial class NativeCatalog
{
    private sealed record CatalogEntry(ThreadSummary Row, CachedThread Metadata)
    {
        public string? Name => Metadata.Name;
        public string Source => Metadata.Source;
    }

    // Only the single writer constructs these arrays. Readers never mutate a published generation.
    private sealed record CatalogView(string Revision, CatalogEntry[] Rows, bool Refreshing, bool TaskCoverage,
        IReadOnlyDictionary<string, string> Projects, string Profile, long Barrier, bool Restored = false)
    {
        public readonly Dictionary<string, CatalogEntry> ById = Rows.ToDictionary(t => t.Row.Id, StringComparer.Ordinal);
        public readonly Dictionary<string, CatalogEntry[]> Folders = Rows.Where(t => t.Row.HasProjectId)
            .GroupBy(t => t.Row.ProjectId ?? "", StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
    }

    private readonly SemaphoreSlim synchronizer = new(1, 1);
    private CatalogView? index;
    private long catalogBarrier;
    private long? lastScan, failedScan;
    private bool scanning;
    private bool Enabled => settings?.EnableCatalog == true;

    private CatalogView? CurrentCatalog(NativeReadScope scope)
    {
        lock (gate)
        {
            if (closed || sourceVersion != scope.Version || index is null || index.Profile != projects.CurrentProfile ||
                index.Barrier != Interlocked.Read(ref catalogBarrier) || lastScan is not { } at ||
                clock.GetElapsedTime(at) >= TimeSpan.FromMinutes(30)) return null;
            if (index.Restored && clock.GetElapsedTime(at) > TimeSpan.FromSeconds(35)) return null;
            var refreshing = index.Restored || scanning || failedScan.HasValue;
            return index.Refreshing == refreshing ? index : index with { Refreshing = refreshing };
        }
    }

    private bool ScanDue()
    {
        lock (gate)
        {
            if (scanning) return false;
            if (failedScan is { } retry) return clock.GetElapsedTime(retry) >= TimeSpan.FromSeconds(30);
            return index?.Profile != projects.CurrentProfile || lastScan is not { } at ||
                clock.GetElapsedTime(at) >= TimeSpan.FromMinutes(HasDemand() ? 5 : 30);
        }
    }

    // The host enables automatic synchronization only after acquiring the private state lease.
    private volatile bool started;
    internal void StartCatalog() => started = Enabled;
    internal void WarmCatalog(string epoch)
    {
        if (!started) return;
        var scope = context.Capture(epoch);
        if (Volatile.Read(ref activeScope)?.Version == scope.Version) return;
        Prepare(scope);
        RequestScan(scope);
    }

    private void RequestScan(NativeReadScope scope)
    {
        if (Enabled && !changes.Writer.TryWrite(new(scope, null, null, "sync"))) Interlocked.Exchange(ref overflow, 1);
    }

    internal Task SynchronizeCatalogAsync(string epoch, CancellationToken ct)
    {
        var scope = context.Capture(epoch);
        Prepare(scope);
        return SynchronizeAsync(scope, null, ct);
    }

    private async Task SynchronizeAsync(NativeReadScope scope, HashSet<string>? ids, CancellationToken ct, int invalidations = 0,
        string[]? missing = null)
    {
        if (!Enabled) return;
        scope = scope.AsBackground();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(35));
        await synchronizer.WaitAsync(limit.Token).ConfigureAwait(false);
        var discoveryOnly = false;
        try
        {
            var barrier = Interlocked.Read(ref catalogBarrier);
            var projectFence = projects.CaptureRevision(scope);
            CatalogView? previous;
            lock (gate)
            {
                if (closed || sourceVersion != scope.Version) throw ApiFault.SourceChanged();
                previous = index;
                // A failed batch or a missed invalidation breaks the chain of deltas.
                // A later rename must never resurrect an earlier archived chat.
                if (previous is null || previous.Restored || ids?.Count > 100 || failedScan.HasValue ||
                    previous.Barrier + invalidations != barrier || ScanDue()) ids = null;
                if (ids is not null && missing is not null)
                {
                    // Coalesce only the latest loaded snapshot into spare delta
                    // capacity. Never turn a list of optional IDs into a full scan.
                    discoveryOnly = ids.Count == 0;
                    ids.UnionWith(missing.Where(id => !previous!.ById.ContainsKey(id)).Take(100 - ids.Count));
                    if (ids.Count == 0) return;
                    if (discoveryOnly) limit.CancelAfter(DiscoveryBudget);
                }
                scanning = ids is null;
            }
            var full = ids is null;
            if (previous is null && full)
                await RestoreHeadAsync(scope, barrier, projectFence, limit.Token).ConfigureAwait(false);
            var raw = await ReadCatalogRowsAsync(scope, ids, limit.Token).ConfigureAwait(false);
            // Unlisted sessions can stay loaded. An empty optional probe
            // must not rebuild the index or invalidate the current page.
            if (discoveryOnly && raw.Count == 0) return;
            var records = raw.Values.Select(item => item.Metadata).ToArray();
            var summaries = raw.Values.Select(item => item.Row).ToArray();
            var seeds = records.Select(r => r.Id).Concat(previous?.Rows.Select(r => r.Row.Id) ?? [])
                .Distinct(StringComparer.Ordinal).Take(3).ToArray();
            var bound = await projects.BindThreadsAsync(scope, records, summaries, seeds, full, projectFence, limit.Token).ConfigureAwait(false);
            if (bound.Revision != projectFence || barrier != Interlocked.Read(ref catalogBarrier)) throw ApiFault.SourceChanged();
            if (!bound.Complete) throw new ApiFault(503, "projects_unavailable", "Incomplete project metadata.", true);
            if (!full && (previous!.Profile != bound.Profile ||
                !previous.Projects.OrderBy(p => p.Key, StringComparer.Ordinal).SequenceEqual(bound.Projects.OrderBy(p => p.Key, StringComparer.Ordinal))))
            {
                // A delta cannot establish a changed project namespace.
                Interlocked.Increment(ref catalogBarrier);
                context.RecordCatalogReset("namespace");
                RequestScan(scope);
                return;
            }

            var mapped = full ? new Dictionary<string, CatalogEntry>(StringComparer.Ordinal)
                : new Dictionary<string, CatalogEntry>(previous!.ById, StringComparer.Ordinal);
            if (ids is not null) foreach (var id in ids) mapped.Remove(id);
            var taskCoverage = full || previous!.TaskCoverage;
            // DesktopAutomationStore admits up to 512 IDs per indexed read.
            foreach (var chunk in bound.Rows.Chunk(512))
            {
                var (decorated, complete) = Scheduler is null ? (chunk, true) :
                    await Scheduler.DecorateForSearchAsync(scope.Epoch, chunk, limit.Token).ConfigureAwait(false);
                taskCoverage &= complete;
                foreach (var row in decorated)
                {
                    var data = raw[row.Id].Metadata;
                    if (row.Additional?.TryGetValue("automationName", out var name) == true)
                        data = data with { AutomationName = CatalogCodec.Text(name) };
                    mapped.Add(row.Id, new(row, data));
                }
            }
            if (mapped.Count > SqliteProjectCache.MaxThreads) throw MetadataLimit();
            var sorted = mapped.Values.OrderByDescending(t => t.Row.UpdatedAt).ThenBy(t => t.Row.Id, StringComparer.Ordinal).ToArray();
            var revision = CatalogCodec.Revision(new
            {
                scope.Version, bound.Profile, bound.Projects, taskCoverage,
                rows = sorted.Select(t => new { t.Metadata, t.Row.Title, t.Row.HasProjectId, t.Row.ProjectId, t.Row.Additional })
            });
            var value = new CatalogView(revision, sorted, false, taskCoverage, bound.Projects, bound.Profile, barrier);
            await context.RequireAsync(scope, limit.Token).ConfigureAwait(false);
            limit.Token.ThrowIfCancellationRequested();
            if (barrier != Interlocked.Read(ref catalogBarrier)) throw ApiFault.SourceChanged();
            projects.SaveThreads(scope, bound, sorted.Select(t => t.Metadata).ToArray(), full,
                ids?.Where(id => !mapped.ContainsKey(id)).ToArray() ?? []);
            bool notify;
            lock (gate)
            {
                if (closed || sourceVersion != scope.Version || barrier != Interlocked.Read(ref catalogBarrier))
                    throw ApiFault.SourceChanged();
                notify = index?.Revision != revision || failedScan.HasValue || index.Barrier != barrier;
                index = value;
                scanning = false;
                if (full) lastScan = clock.GetTimestamp();
                failedScan = null;
                cache.Clear();
            }
            if (notify) settings!.Changed();
        }
        catch
        {
            // A failed optional lookup has not lost an invalidation. The next
            // head can retry it without retiring an otherwise current catalog.
            if (!discoveryOnly)
                lock (gate) if (scope.Version == sourceVersion) { failedScan = clock.GetTimestamp(); cache.Clear(); }
            throw;
        }
        finally
        {
            lock (gate) scanning = false;
            synchronizer.Release();
        }
    }

    private static ApiFault MetadataLimit() => new(503, "project_metadata_incomplete", "The active catalog read was incomplete.", true);

    // On restart SQLite supplies a small, ordered working set before the full scan.
    // Recheck all IDs and bindings. No archived, foreign or unverified row may be
    // restored just because it was in yesterday's catalog.
    private async Task RestoreHeadAsync(NativeReadScope scope, long barrier, long fence, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromMilliseconds(1800));
        try
        {
            var saved = await projects.RestoreHeadAsync(scope, budget.Token).ConfigureAwait(false);
            if (saved.Length == 0) return;
            var rows = await ReadCatalogRowsAsync(scope, saved.Select(row => row.Id).ToHashSet(StringComparer.Ordinal),
                budget.Token).ConfigureAwait(false);
            if (rows.Count == 0) return;
            var records = saved.Where(row => rows.ContainsKey(row.Id)).Select(row => rows[row.Id].Metadata)
                .OrderByDescending(row => row.UpdatedAt).ThenBy(row => row.Id, StringComparer.Ordinal).ToArray();
            var bindings = await projects.BindThreadsAsync(scope, records, records.Select(t => rows[t.Id].Row).ToArray(),
                records.Take(3).Select(t => t.Id).ToArray(), false, fence, budget.Token).ConfigureAwait(false);
            if (!bindings.Complete) return;
            var entries = bindings.Rows.Select((row, i) => new CatalogEntry(row, records[i])).ToArray();
            await context.RequireAsync(scope, budget.Token).ConfigureAwait(false);
            lock (gate)
            {
                if (closed || sourceVersion != scope.Version || barrier != Interlocked.Read(ref catalogBarrier)) return;
                index = new(CatalogCodec.Revision(new { scope.Version, bindings.Profile, entries }), entries,
                    true, false, bindings.Projects, bindings.Profile, barrier, true);
                lastScan = clock.GetTimestamp();
                cache.Clear();
            }
            settings!.Changed();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (ApiFault e) when (e.Code != "source_changed") { }
    }

    private async Task<HashSet<string>> ConfirmVisibleAsync(NativeReadScope scope, IEnumerable<string> ids, CancellationToken ct)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in ids.Distinct(StringComparer.Ordinal).Chunk(100))
        {
            var matches = await ReadCatalogRowsAsync(scope, group.ToHashSet(StringComparer.Ordinal), ct).ConfigureAwait(false);
            result.UnionWith(matches.Keys);
        }
        return result;
    }

    private async Task<Dictionary<string, CatalogEntry>> ReadCatalogRowsAsync(NativeReadScope scope, HashSet<string>? ids, CancellationToken ct)
    {
        var result = new Dictionary<string, CatalogEntry>(StringComparer.Ordinal);
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        long bytes = 0;
        do
        {
            var input = new Dictionary<string, object?>
            {
                ["limit"] = 100, ["sortKey"] = "updated_at", ["sortDirection"] = "desc",
                ["archived"] = false, ["currentAccountOnly"] = scope.LimitCatalogToCurrentAccount, ["useStateDbOnly"] = true
            };
            if (ids is not null) input["includedThreadIds"] = ids;
            if (cursor is not null) input["cursor"] = cursor;
            var page = await context.ReadAsync(scope, "thread/list", input, ct).ConfigureAwait(false);
            var data = CatalogCodec.Field(page, "data");
            var next = CatalogCodec.Field(page, "nextCursor");
            if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > 100 ||
                next.ValueKind != JsonValueKind.Null && CatalogCodec.Text(next) is not { Length: > 0 and <= 4096 } ||
                (bytes += CatalogCodec.Bytes(page)) > 64L * 1024 * 1024) throw MetadataLimit();
            foreach (var item in data.EnumerateArray())
            {
                if (!Interactive(item) || !SearchVisible(item)) throw MetadataLimit();
                var t = CatalogCodec.Thread(item);
                var timestamp = CatalogCodec.Field(item, "createdAt");
                var created = timestamp.ValueKind == JsonValueKind.Number ? timestamp.GetDouble() * 1000 : t.UpdatedAt;
                if (!double.IsFinite(created) || ids is not null && !ids.Contains(t.Id)) throw MetadataLimit();
                // Only an explicit name goes to disk. A native preview may be shown in RAM.
                var record = new CachedThread(t.Id, CatalogCodec.Text(CatalogCodec.Field(item, "name")), created, t.UpdatedAt,
                    t.ProjectId, t.Projectless, CatalogCodec.Text(CatalogCodec.Field(item, "source"))!, null);
                if (!result.TryAdd(t.Id, new(new(t.Id, t.Title, t.UpdatedAt, "unknown", false, null), record)) ||
                    result.Count > SqliteProjectCache.MaxThreads) throw MetadataLimit();
            }
            cursor = CatalogCodec.Text(next);
            if (cursor is not null && (ids is not null || !cursors.Add(cursor) || cursors.Count >= 200)) throw MetadataLimit();
        } while (cursor is not null);
        return result;
    }
}
