using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public sealed partial class NativeCatalog
{
    private sealed record Change(NativeReadScope Scope, string? Thread, string? DeletedProject, string Method, string[]? Missing = null);
    private readonly Channel<Change> changes = Channel.CreateBounded<Change>(new BoundedChannelOptions(128)
        { SingleReader = true, AllowSynchronousContinuations = false });
    private readonly Task refreshWorker;
    private readonly ProjectCacheSettings? settings;
    private readonly Dictionary<string, long> visible = new(StringComparer.Ordinal);
    private NativeReadScope? activeScope;
    private long? demandAt;
    private (long Version, long At)? lastDiscovery;
    private readonly Dictionary<string, (long At, int Attempts)> discoveryAttempts = new(StringComparer.Ordinal);
    private int overflow;
    private bool HasDemand()
    {
        lock (gate) return settings is null || demandAt is { } at && clock.GetElapsedTime(at) <= TimeSpan.FromSeconds(75);
    }

    public void ObserveCatalog(string expectedEpoch)
    {
        var scope = context.Capture(expectedEpoch);
        var selected = Prepare(scope);
        lock (gate)
        {
            if (!Current(scope, selected)) return;
            var wasIdle = demandAt is not { } last || clock.GetElapsedTime(last) > TimeSpan.FromSeconds(75);
            demandAt = clock.GetTimestamp();
            if (Enabled && wasIdle && !scanning && ScanDue()) RequestScan(scope);
        }
    }

    private void TrackVisible(NativeReadScope scope, IEnumerable<string> ids)
    {
        lock (gate)
        {
            if (sourceVersion != scope.Version || demandAt is null || clock.GetElapsedTime(demandAt.Value) > TimeSpan.FromSeconds(75)) return;
            foreach (var id in ids) visible[id] = clock.GetTimestamp();
            if (visible.Count > 100)
                foreach (var id in visible.OrderBy(pair => pair.Value).Take(visible.Count - 100).Select(pair => pair.Key).ToArray())
                    visible.Remove(id);
        }
    }

    // A turn can start before its first state DB row is visible. A loaded
    // session only nominates an ID for the ordinary account-scoped list read.
    private void RequestMissingActive(NativeReadScope scope, CatalogView view, JsonElement[] observed)
    {
        var missing = observed.Where(row => SearchVisible(row) && SessionThreadObservations.Phase(row) is "running" or "waiting")
            .Select(ThreadId).Where(id => !view.ById.ContainsKey(id)).ToArray();
        if (missing.Length == 0) return;
        lock (gate)
        {
            if (closed || scope.Version != sourceVersion || !ReferenceEquals(index, view) ||
                lastDiscovery is { } last && last.Version == scope.Version && clock.GetElapsedTime(last.At) < TimeSpan.FromSeconds(2)) return;
            // Some active sessions never belong to this account's catalog.
            // Retry quickly during creation, then back off per ID. Native
            // events always bypass this budget, as do ordinary catalog scans.
            if (lastDiscovery?.Version != scope.Version) discoveryAttempts.Clear();
            var due = missing.Where(id => !discoveryAttempts.TryGetValue(id, out var prior) ||
                clock.GetElapsedTime(prior.At) >= TimeSpan.FromSeconds(prior.Attempts switch { 1 => 2, 2 => 5, _ => 30 })).ToArray();
            if (due.Length == 0 || !changes.Writer.TryWrite(new(scope, null, null, "discovery", due))) return;
            var now = clock.GetTimestamp();
            lastDiscovery = (scope.Version, now);
            // Retain at most the last loaded batch (32 IDs), never chat data.
            foreach (var id in discoveryAttempts.Keys.Except(missing).ToArray()) discoveryAttempts.Remove(id);
            foreach (var id in due) discoveryAttempts[id] = (now, discoveryAttempts.GetValueOrDefault(id).Attempts + 1);
        }
    }

    // Called under NativeRpc's connection lock. Never read the source or enter a catalog lock here.
    private void OnNotification(RpcNotification notice)
    {
        var scope = Volatile.Read(ref activeScope);
        if (scope is null || notice.Parameters is not { ValueKind: JsonValueKind.Object } args) return;
        string? id = null, deleted = null;
        var membership = true;
        switch (notice.Method)
        {
            case "project/changed":
                if (CatalogCodec.Text(CatalogCodec.Field(args, "changeType")) == "deleted")
                    deleted = CatalogCodec.Text(CatalogCodec.Field(args, "projectId"));
                break;
            case "thread/project/updated":
            case "thread/archived":
            case "thread/unarchived":
            case "thread/deleted":
            case "thread/reverted":
                id = CatalogCodec.Text(CatalogCodec.Field(args, "threadId"));
                if (id is null || !CatalogCodec.Identifier(id)) return;
                break;
            case "thread/started":
            case "thread/name/updated":
            case "turn/started":
            case "turn/completed":
            case "thread/status/changed":
            case "thread/queue/changed":
                if (!Enabled) return;
                membership = false;
                id = CatalogCodec.Text(CatalogCodec.Field(args, "threadId")) ??
                    CatalogCodec.Text(CatalogCodec.Field(CatalogCodec.Field(args, "thread"), "id"));
                if (id is null || !CatalogCodec.Identifier(id)) return;
                break;
            default: return;
        }
        if (membership) projects.Fence();
        Enqueue(new(scope, id, deleted, notice.Method), membership);
    }

    private void Enqueue(Change change, bool retire)
    {
        if (retire)
        {
            Interlocked.Increment(ref catalogBarrier);
            context.RecordCatalogReset("membership");
        }
        if (changes.Writer.TryWrite(change)) return;
        Interlocked.Exchange(ref overflow, 1);
        Interlocked.Increment(ref catalogBarrier);
        context.RecordCatalogReset("overflow");
    }

    public void ThreadChanged(string epoch, string id)
    {
        Invalidate(epoch, refreshProjects: false);
        if (Enabled) Enqueue(new(context.Capture(epoch), id, null, "metadata"), false);
    }

    public void ForgetArchived(string epoch, string id)
    {
        var scope = context.Capture(epoch);
        projects.ForgetThread(scope, id);
        if (Enabled)
        {
            projects.RemoveSavedThread(scope, id);
            Enqueue(new(scope, id, null, "thread/archived"), true);
        }
        lock (gate) visible.Remove(id);
        Invalidate(epoch, refreshProjects: false);
        settings?.Changed();
    }

    private void ProjectsMoved(NativeReadScope scope, List<string> ids)
    {
        if (CurrentCatalog(scope) is null) return;
        foreach (var id in ids) Enqueue(new(scope, id, null, "metadata"), false);
    }

    private void ProjectsRefreshed()
    {
        lock (gate)
        {
            if (closed) return;
            cache.Clear();
        }
        settings?.Changed();
    }

    private async Task RefreshLoopAsync()
    {
        var ct = lifetime.Token;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
            var tick = timer.WaitForNextTickAsync(ct).AsTask();
            var incoming = changes.Reader.WaitToReadAsync(ct).AsTask();
            while (!ct.IsCancellationRequested)
            {
                await Task.WhenAny(tick, incoming).ConfigureAwait(false);
                var scope = Volatile.Read(ref activeScope)?.AsBackground();
                var signaled = incoming.IsCompleted;
                var ids = new HashSet<string>(StringComparer.Ordinal);
                var reverted = new HashSet<string>(StringComparer.Ordinal);
                var deleted = new HashSet<string>(StringComparer.Ordinal);
                var updated = new HashSet<string>(StringComparer.Ordinal);
                var retired = new HashSet<string>(StringComparer.Ordinal);
                bool full = false, membership = false, activity = false;
                string[]? missing = null;
                var invalidations = 0;
                if (signaled)
                {
                    if (!await incoming.ConfigureAwait(false)) break;
                    while (changes.Reader.TryRead(out var change))
                    {
                        if (change.Scope.Version != scope?.Version) continue;
                        if (change.Method == "sync") { full = true; continue; }
                        if (change.Method is "thread/queue/changed" or "thread/status/changed") { activity = true; continue; }
                        if (change.Missing is { } candidates) { missing = candidates; continue; }
                        if (change.Thread is { } changed) updated.Add(changed);
                        if (change.Method is "metadata" or "thread/started" or "thread/name/updated" or "turn/started" or "turn/completed")
                            continue;
                        membership = true;
                        invalidations++;
                        if (change.Method == "project/changed") full = true;
                        if (change.Thread is { } id)
                        {
                            if (change.Method is "thread/archived" or "thread/deleted") retired.Add(id);
                            else retired.Remove(id);
                            if (change.Method == "thread/reverted") reverted.Add(id);
                            else ids.Add(id);
                        }
                        if (change.DeletedProject is { } project) deleted.Add(project);
                    }
                    incoming = changes.Reader.WaitToReadAsync(ct).AsTask();
                }
                if (tick.IsCompleted) tick = timer.WaitForNextTickAsync(ct).AsTask();
                if (scope is null) continue;
                try
                {
                    context.Check(scope);
                    var lost = Interlocked.Exchange(ref overflow, 0) != 0;
                    if (membership || lost)
                    {
                        projects.Changed(scope, ids, reverted, deleted, lost);
                        foreach (var id in retired) projects.RemoveSavedThread(scope, id);
                        ids.UnionWith(reverted);
                        Invalidate(scope.Epoch, refreshProjects: false);
                        settings?.Changed();
                    }
                    if (activity)
                    {
                        lock (gate) cache.Clear();
                        settings?.Changed();
                    }
                    projects.Maintain();
                    if (Enabled && (full || lost || updated.Count != 0 || missing is not null || ScanDue()))
                    {
                        // Failed synchronization already requires a full scan. During its
                        // cooldown, coalesce ordinary per-thread hints into that scan.
                        // Membership fences, overflow and explicit reconciliation stay immediate.
                        if (!full && !lost && !membership)
                        {
                            lock (gate) if (failedScan.HasValue && !ScanDue()) continue;
                        }
                        var scan = full || lost || updated.Count == 0 && missing is null;
                        await SynchronizeAsync(scope, scan ? null : updated, ct, invalidations, missing).ConfigureAwait(false);
                        // The synchronization already reconciled every requested ID.
                        continue;
                    }
                    lock (gate)
                    {
                        if (demandAt is not { } last || clock.GetElapsedTime(last) > TimeSpan.FromSeconds(75)) continue;
                        foreach (var (id, at) in visible.ToArray())
                        {
                            if (clock.GetElapsedTime(at) > TimeSpan.FromSeconds(75)) visible.Remove(id);
                            else if (membership || projects.NeedsRefresh(id)) ids.Add(id);
                        }
                    }
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    deadline.CancelAfter(TimeSpan.FromSeconds(7));
                    if (ids.Count > 0) await ReadLookupAsync(scope, ids.Take(100).ToArray(), true, deadline.Token).ConfigureAwait(false);
                    if (!signaled && projects.ReconcileBatch(scope) is { Length: > 0 } batch)
                        await ReadLookupAsync(scope, batch, true, deadline.Token, reconcile: true).ConfigureAwait(false);
                }
                catch (Exception error) when (error is ApiFault or OperationCanceledException) { }
                catch { settings?.Failure(); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    public async Task<ThreadPage> LookupAsync(string expectedEpoch, string[] ids, CancellationToken ct)
    {
        var scope = context.Capture(expectedEpoch);
        Prepare(scope);
        var rows = await ReadLookupAsync(scope, ids, false, ct).ConfigureAwait(false);
        TrackVisible(scope, rows.Select(row => row.Id));
        await context.RequireAsync(scope, ct).ConfigureAwait(false);
        return new(1, [], rows, null, "observed", CatalogCodec.Revision(rows.Select(CatalogCodec.Row).ToArray()), clock.GetUtcNow().ToUnixTimeMilliseconds());
    }

    private async Task<ThreadSummary[]> ReadLookupAsync(NativeReadScope scope, string[] ids, bool background, CancellationToken ct,
        bool reconcile = false)
    {
        var selected = Prepare(scope);
        var revision = projects.CaptureRevision(scope);
        var wanted = ids.ToHashSet(StringComparer.Ordinal);
        var result = await context.ReadAsync(scope, "thread/list", new
        {
            limit = 100, includedThreadIds = ids, currentAccountOnly = scope.LimitCatalogToCurrentAccount,
            archived = false, useStateDbOnly = true,
            sourceKinds = new[] { "cli", "vscode", "appServer" }
        }, ct).ConfigureAwait(false);
        var data = CatalogCodec.Field(result, "data");
        if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > ids.Length || CatalogCodec.Bytes(result) > 4 * 1024 * 1024 ||
            CatalogCodec.Field(result, "nextCursor").ValueKind != JsonValueKind.Null)
            throw new ApiFault(502, "catalog_source_invalid", "The requested chat lookup was incomplete.");
        var native = data.EnumerateArray().ToArray();
        foreach (var item in native)
            if (!Interactive(item) || !SearchVisible(item) || !wanted.Remove(ThreadId(item)))
                throw new ApiFault(502, "catalog_source_invalid", "The requested chat lookup returned unexpected metadata.");
        var rows = native.Select(CatalogCodec.Thread).Select(t => new ThreadSummary(t.Id, t.Title, t.UpdatedAt, "unknown", false, null)).ToArray();
        context.Check(scope);
        lock (gate) if (!Current(scope, selected)) throw ApiFault.SourceChanged();
        if (rows.Length > 0 && !reconcile)
        {
            try { rows = await projects.DecorateAsync(scope, rows, native, ct, background: background, revision: revision).ConfigureAwait(false); }
            catch (ApiFault error) when (error.Code is "projects_unavailable" or "project_budget_exceeded") { }
        }
        if (reconcile) projects.Reconciled(scope, revision, ids, wanted);
        if (!reconcile && CurrentCatalog(scope) is { Restored: false } view)
        {
            foreach (var row in rows)
            {
                if (!view.ById.TryGetValue(row.Id, out var item) || item.Row.UpdatedAt != row.UpdatedAt ||
                    item.Row.Title != row.Title || row.HasProjectId && (item.Row.ProjectId != row.ProjectId ||
                    !item.Row.HasProjectId || item.Row.Project != row.Project))
                    Enqueue(new(scope, row.Id, null, "metadata"), false);
            }
        }
        if (wanted.Count != 0)
        {
            var snapshot = CurrentCatalog(scope);
            if (projects.DropAbsent(scope, revision, wanted))
            {
                lock (gate) { cache.Clear(); searches.Clear(); }
                settings?.Changed();
            }
            if (snapshot is not null)
            {
                foreach (var id in wanted.Where(snapshot.ById.ContainsKey))
                {
                    projects.RemoveSavedThread(scope, id);
                    Enqueue(new(scope, id, null, "thread/deleted"), true);
                }
            }
            lock (gate) foreach (var id in wanted) visible.Remove(id);
        }
        context.Check(scope);
        lock (gate) if (!Current(scope, selected)) throw ApiFault.SourceChanged();
        return rows;
    }
}
