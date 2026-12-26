using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public sealed partial class NativeCatalog
{
    private sealed record Change(NativeReadScope Scope, string? Thread, string? DeletedProject, bool Reverted);
    private readonly Channel<Change> changes = Channel.CreateBounded<Change>(new BoundedChannelOptions(128)
        { SingleReader = true, AllowSynchronousContinuations = false });
    private readonly Task refreshWorker;
    private readonly ProjectCacheSettings? settings;
    private readonly Dictionary<string, long> visible = new(StringComparer.Ordinal);
    private NativeReadScope? activeScope;
    private long? demandAt;
    private int overflow;
    private bool HasDemand()
    {
        lock (gate) return settings is null || demandAt is { } at && clock.GetElapsedTime(at) <= TimeSpan.FromSeconds(75);
    }

    public void ObserveCatalog(string expectedEpoch)
    {
        var scope = context.Capture(expectedEpoch);
        var selected = Prepare(scope);
        lock (gate) if (Current(scope, selected)) demandAt = clock.GetTimestamp();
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

    // Called under NativeRpc's connection lock. Never read the source or enter a catalog lock here.
    private void OnNotification(RpcNotification notice)
    {
        var scope = Volatile.Read(ref activeScope);
        if (scope is null || notice.Parameters is not { ValueKind: JsonValueKind.Object } args) return;
        string? id = null, deleted = null;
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
            default: return;
        }
        projects.Fence();
        if (!changes.Writer.TryWrite(new(scope, id, deleted, notice.Method == "thread/reverted"))) Interlocked.Exchange(ref overflow, 1);
    }

    public void ForgetArchived(string epoch, string id)
    {
        var scope = context.Capture(epoch);
        projects.ForgetThread(scope, id);
        lock (gate) visible.Remove(id);
        Invalidate(epoch, refreshProjects: false);
        settings?.Changed();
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
                var scope = Volatile.Read(ref activeScope);
                var signaled = incoming.IsCompleted;
                var ids = new HashSet<string>(StringComparer.Ordinal);
                var reverted = new HashSet<string>(StringComparer.Ordinal);
                var deleted = new HashSet<string>(StringComparer.Ordinal);
                if (signaled)
                {
                    if (!await incoming.ConfigureAwait(false)) break;
                    while (changes.Reader.TryRead(out var change))
                    {
                        if (change.Scope.Version != scope?.Version) continue;
                        if (change.Thread is { } id)
                        {
                            if (change.Reverted) reverted.Add(id);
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
                    if (signaled)
                    {
                        projects.Changed(scope, ids, reverted, deleted, Interlocked.Exchange(ref overflow, 0) != 0);
                        ids.UnionWith(reverted);
                        Invalidate(scope.Epoch, refreshProjects: false);
                        settings?.Changed();
                    }
                    projects.Maintain();
                    lock (gate)
                    {
                        if (demandAt is not { } last || clock.GetElapsedTime(last) > TimeSpan.FromSeconds(75)) continue;
                        foreach (var (id, at) in visible.ToArray())
                        {
                            if (clock.GetElapsedTime(at) > TimeSpan.FromSeconds(75)) visible.Remove(id);
                            else if (signaled || projects.NeedsRefresh(id)) ids.Add(id);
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
            limit = 100, includedThreadIds = ids, currentAccountOnly = true, archived = false, useStateDbOnly = true,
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
        if (wanted.Count != 0)
        {
            if (projects.DropAbsent(scope, revision, wanted))
            {
                lock (gate) { cache.Clear(); searches.Clear(); }
                settings?.Changed();
            }
            lock (gate) foreach (var id in wanted) visible.Remove(id);
        }
        context.Check(scope);
        lock (gate) if (!Current(scope, selected)) throw ApiFault.SourceChanged();
        return rows;
    }
}
