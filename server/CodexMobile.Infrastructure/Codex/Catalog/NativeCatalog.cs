using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Catalog;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Observation;

namespace CodexMobile.Infrastructure.Codex.Catalog;

/// <summary>Project and recent-chat queries, isolated from the source/auth coordinator.</summary>
public sealed partial class NativeCatalog : IProjectCatalogSource, IThreadCatalogSource, IAsyncDisposable
{
    private readonly NativeSourceContext context;
    private readonly IThreadObservations observations;
    private readonly TimeProvider clock;
    private readonly NativeProjectIndex projects;
    private readonly INativeReadOwner? desktop;
    public NativeScheduledTasks? Scheduler { get; init; }
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, (ThreadPage Page, long At)> cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<ThreadPage>> pending = new(StringComparer.Ordinal);
    private readonly HashSet<Task> workers = [];
    private long sourceVersion = -1, generation;
    private bool closed;
    private Task? disposal;
    public NativeCatalog(NativeSourceContext context, IThreadObservations observations, TimeProvider clock, IProjectStateReader state,
        INativeReadOwner? desktop = null, IDesktopThreadActivityTool? projectAssignments = null, ProjectCacheSettings? projectCache = null)
    {
        this.context = context; this.observations = observations; this.clock = clock; this.desktop = desktop;
        projects = new(context, state, clock, projectAssignments, projectCache)
            { OnRefreshed = ProjectsRefreshed, OnMoved = ProjectsMoved, HasDemand = HasDemand };
        settings = projectCache;
        context.Notification += OnNotification;
        refreshWorker = Task.Run(RefreshLoopAsync);
    }
    private long Prepare(NativeReadScope scope)
    {
        context.Check(scope);
        lock (gate)
        {
            if (closed || scope.Version < sourceVersion) throw ApiFault.SourceChanged();
            if (scope.Version != sourceVersion)
            {
                if (index is not null) context.RecordCatalogReset("source");
                sourceVersion = scope.Version; generation++; cache.Clear(); pending.Clear(); searches.Clear();
                index = null; lastScan = null; failedScan = null;
                visible.Clear(); demandAt = null;
            }
            Volatile.Write(ref activeScope, scope);
            return generation;
        }
    }
    private bool Current(NativeReadScope scope, long selected) => !closed && sourceVersion == scope.Version && generation == selected;
    private static ThreadPage Copy(ThreadPage page) => page with { Priority = page.Priority.Select(CatalogCodec.Copy).ToArray(), Recent = page.Recent.Select(CatalogCodec.Copy).ToArray() };
    public async Task<ProjectPage> ProjectsAsync(string expectedEpoch, string? cursor, string query, CancellationToken cancellationToken)
    {
        var scope = context.Capture(expectedEpoch); Prepare(scope);
        var page = await projects.ProjectsAsync(scope, cursor, query, cancellationToken).ConfigureAwait(false);
        await context.RequireAsync(scope, cancellationToken).ConfigureAwait(false); return page;
    }
    public Task<ThreadPage> ObserveHeadAsync(string epoch, CancellationToken ct) =>
        ThreadsAsync(context.Capture(epoch).AsBackground(), null, new ThreadFilter(), ct);

    public Task<ThreadPage> ThreadsAsync(string expectedEpoch, string? cursor, ThreadFilter filter, CancellationToken cancellationToken) =>
        ThreadsAsync(context.Capture(expectedEpoch), cursor, filter, cancellationToken);

    private async Task<ThreadPage> ThreadsAsync(NativeReadScope scope, string? cursor, ThreadFilter filter, CancellationToken cancellationToken)
    {
        try { return await ReadPageAsync(scope, cursor, filter, cancellationToken).ConfigureAwait(false); }
        catch (ApiFault error) when (Enabled && cursor is null && error.Code is "project_snapshot_expired" or "source_changed")
        {
            // A generation can finish while the visible activity probes are running.
            // Retry the head once, never a continuation or a different account.
            context.Check(scope);
            return await ReadPageAsync(scope, null, filter, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<ThreadPage> ReadPageAsync(NativeReadScope scope, string? cursor, ThreadFilter filter, CancellationToken cancellationToken)
    {
        var selected = Prepare(scope);
        var barrier = Interlocked.Read(ref catalogBarrier);
        var key = CatalogCodec.Encode(new { scope.Version, selected, cursor, filter.ProjectId, filter.Projectless }); Task<ThreadPage>? task = null; ThreadPage? page = null;
        var view = CurrentCatalog(scope);
        if (Enabled) key += "." + barrier + "." + view?.Revision + "." + view?.Refreshing;
        lock (gate)
        {
            if (!Current(scope, selected)) throw ApiFault.SourceChanged();
            if (cache.TryGetValue(key, out var old) && clock.GetElapsedTime(old.At) < TimeSpan.FromSeconds(2)) page = old.Page;
            else if (!pending.TryGetValue(key, out task))
            {
                if (pending.Count >= 8 || workers.Count >= 16) throw new ApiFault(503, "source_busy", "Too many chat list reads are pending.", true);
                task = Task.Run(() => ReadListAsync(scope, selected, key, cursor, filter)); pending[key] = task; workers.Add(task);
                Observe(task);
            }
        }
        page ??= await task!.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (cursor is null) TrackVisible(scope, page.Priority.Concat(page.Recent).Select(row => row.Id));
        await context.RequireAsync(scope, cancellationToken).ConfigureAwait(false);
        lock (gate) if (!Current(scope, selected) || barrier != Interlocked.Read(ref catalogBarrier)) throw ApiFault.SourceChanged();
        if (page.CatalogState is not null && view is not null && view.Profile != projects.CurrentProfile) throw ApiFault.SourceChanged();
        return Copy(page);
    }
    private void Observe(Task task) => _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) workers.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    private async Task<ThreadPage> ReadListAsync(NativeReadScope scope, long selected, string key, string? cursor, ThreadFilter filter)
    {
        try
        {
            ThreadSummary[] priority, recent; string? next;
            var observation = (observations as SessionThreadObservations)?.BeginCatalogRead();
            var local = await IndexedPageAsync(scope, filter, cursor, observation).ConfigureAwait(false);
            if (local is not null)
            {
                (priority, recent, next) = (local.Priority, local.Recent, local.Next);
            }
            else if (filter.ProjectId is not null || filter.Projectless)
            {
                var result = await projects.FilteredAsync(scope, filter, cursor, CatalogObservations(), lifetime.Token).ConfigureAwait(false);
                priority = []; recent = await RefreshFilteredAsync(scope, result.Recent, observation).ConfigureAwait(false); next = result.NextCursor;
            }
            else
            {
                // The unconfigured legacy adapter retains its original wire format.
                // A paired server always supplies settings, including during index warm-up.
                var source = settings is null ? null : CatalogCodec.Revision(new { scope.Epoch, scope.Version });
                string[]? excluded = null;
                string? nativeCursor = null;
                if (!string.IsNullOrEmpty(cursor))
                {
                    JsonElement decoded;
                    try { decoded = CatalogCodec.Decode(cursor); }
                    catch (Exception e) when (e is FormatException or JsonException or InvalidDataException)
                    { throw new ApiFault(400, "invalid_cursor", "Invalid recent-list cursor."); }
                    nativeCursor = CatalogCodec.Text(CatalogCodec.Field(decoded, "cursor"));
                    var values = CatalogCodec.Field(decoded, "excluded");
                    if (nativeCursor is null || values.ValueKind != JsonValueKind.Array || values.GetArrayLength() > 32 ||
                        values.EnumerateArray().Any(value => value.ValueKind != JsonValueKind.String))
                        throw new ApiFault(400, "invalid_cursor", "Invalid recent-list cursor.");
                    if (source is not null && CatalogCodec.Text(CatalogCodec.Field(decoded, "source")) != source) throw ExpiredCatalog();
                    excluded = values.EnumerateArray().Select(value => value.GetString()!).ToArray();
                }
                // Native loaded IDs are independent of recent pagination. Acquire
                // their metadata and current Desktop authority before exclusions.
                var membershipRevision = projects.CaptureRevision(scope);
                var loaded = await LoadedAsync(scope).ConfigureAwait(false);
                var allowed = settings is not null ? await ConfirmVisibleAsync(scope, loaded.Where(SearchVisible).Select(ThreadId)
                    .Concat(CatalogObservations().Select(t => t.Id)), lifetime.Token).ConfigureAwait(false) : null;
                if (allowed is not null) loaded = loaded.Where(t => allowed.Contains(ThreadId(t))).ToArray();
                await RefreshObservationsAsync(scope, loaded).ConfigureAwait(false);
                priority = Priority(loaded);
                if (allowed is not null) priority = priority.Where(t => allowed.Contains(t.Id)).ToArray();
                var loadedPhases = loaded.ToDictionary(row => CatalogCodec.Text(CatalogCodec.Field(row, "id"))!,
                    SessionThreadObservations.Phase, StringComparer.Ordinal);
                excluded ??= priority.Select(thread => thread.Id).ToArray();
                var input = new Dictionary<string, object?>
                {
                    ["limit"] = 10, ["sortKey"] = "updated_at", ["sortDirection"] = "desc",
                    ["useStateDbOnly"] = true, ["archived"] = false, ["currentAccountOnly"] = scope.LimitCatalogToCurrentAccount,
                    ["sourceKinds"] = new[] { "cli", "vscode", "appServer" }, ["excludedThreadIds"] = excluded
                };
                if (!string.IsNullOrEmpty(nativeCursor)) input["cursor"] = nativeCursor;
                var result = await context.ReadAsync(scope, "thread/list", input, lifetime.Token).ConfigureAwait(false); var data = CatalogCodec.Field(result, "data");
                if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > 10) throw new ApiFault(502, "source_budget_exceeded", "Chat list exceeded its source page budget.");
                var rows = data.EnumerateArray().Select(value => value.Clone()).ToArray();
                if (allowed is not null) allowed.UnionWith(rows.Select(ThreadId));
                await RefreshObservationsAsync(scope, rows).ConfigureAwait(false);
                var native = loaded.Concat(rows).ToArray();
                var external = await ExternalActivityAsync(scope, native).ConfigureAwait(false);
                priority = Priority(native, external, loadedPhases);
                var discovered = await DiscoverExternalActivityAsync(scope, native, priority).ConfigureAwait(false);
                if (discovered.Rows.Length > 0)
                {
                    if (allowed is not null)
                    {
                        allowed.UnionWith(await ConfirmVisibleAsync(scope, discovered.Rows.Select(ThreadId)
                            .Where(id => !allowed.Contains(id)), lifetime.Token).ConfigureAwait(false));
                        discovered.Rows = discovered.Rows.Where(t => allowed.Contains(ThreadId(t))).ToArray();
                    }
                    var nativeIds = native.Select(row => CatalogCodec.Text(CatalogCodec.Field(row, "id"))).ToHashSet(StringComparer.Ordinal);
                    foreach (var row in discovered.Rows)
                    {
                        var id = CatalogCodec.Text(CatalogCodec.Field(row, "id"))!;
                        external.Phases[id] = discovered.Phases[id];
                    }
                    native = native.Concat(discovered.Rows.Where(row => !nativeIds.Contains(CatalogCodec.Text(CatalogCodec.Field(row, "id"))))).ToArray();
                    priority = Priority(native, external, loadedPhases);
                }
                if (allowed is not null) priority = priority.Where(t => allowed.Contains(t.Id)).ToArray();
                recent = Project(rows, external, loadedPhases);
                var decorated = await DecorateReadableAsync(scope, recent.Concat(priority).ToArray(), native, membershipRevision).ConfigureAwait(false);
                priority = decorated[recent.Length..];
                recent = decorated[..recent.Length];
                var nextValue = CatalogCodec.Field(result, "nextCursor"); var nextText = UsageProjection.Truthy(nextValue) ? CatalogCodec.Text(nextValue) ?? throw new ApiFault(502, "catalog_source_invalid", "Codex supplied an invalid chat cursor.") : null;
                next = nextText is null ? null : source is null
                    ? CatalogCodec.Encode(new { cursor = nextText, excluded })
                    : CatalogCodec.Encode(new { cursor = nextText, excluded, source });
            }
            var ids = priority.Select(thread => thread.Id).ToHashSet(StringComparer.Ordinal); recent = recent.Where(thread => !ids.Contains(thread.Id)).ToArray();
            if (local is null && Scheduler is not null)
            {
                var decoratedRows = await Scheduler.DecorateAsync(scope.Epoch, [.. priority, .. recent], lifetime.Token).ConfigureAwait(false);
                priority = decoratedRows[..priority.Length];
                recent = decoratedRows[priority.Length..];
            }
            var state = local is null ? null : local.View.Refreshing ? "refreshing" : "current";
            var revision = local is null
                ? CatalogCodec.Revision(new { priority = priority.Select(CatalogCodec.Row).ToArray(), recent = recent.Select(CatalogCodec.Row).ToArray(), nextCursor = next, activityCoverage = "observed" })
                : CatalogCodec.Revision(new { local.View.Revision, state, filter, cursor, more = next is not null,
                    priority = priority.Select(CatalogCodec.Row), recent = recent.Select(CatalogCodec.Row) });
            var page = new ThreadPage(1, priority, recent, next, "observed", revision, clock.GetUtcNow().ToUnixTimeMilliseconds())
                { CatalogState = state };
            context.Check(scope);
            lock (gate)
            {
                if (!Current(scope, selected)) throw ApiFault.SourceChanged();
                if (local is not null && CurrentCatalog(scope)?.Revision != local.View.Revision) throw ExpiredCatalog();
                // Shared sessions already supplied this page's native activity.
                // Only independent Desktop follows need separate acquisition.
                if (observations is SessionThreadObservations sessions)
                    sessions.ObserveCatalog(recent, scope.Version, observation!);
                else if (workers.Count < 16)
                {
                    var tracking = Task.Run(() => Track(scope, selected, recent)); workers.Add(tracking); Observe(tracking);
                }
                if (cache.Count >= 8) cache.Remove(cache.Keys.First()); cache[key] = (page, clock.GetTimestamp());
            }
            return page;
        }
        finally { lock (gate) if (Current(scope, selected)) pending.Remove(key); }
    }
    private async Task<ThreadSummary[]> DecorateReadableAsync(NativeReadScope scope, ThreadSummary[] rows, JsonElement[]? native, long revision)
    {
        try { return await projects.DecorateAsync(scope, rows, native, lifetime.Token, revision: revision).ConfigureAwait(false); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { throw; }
        catch (ApiFault error) when (error.Code == "source_changed") { throw; }
        catch { return rows; } // Missing membership cannot hide readable recent chats.
    }
    private void Track(NativeReadScope scope, long selected, ThreadSummary[] rows)
    {
        try
        {
            foreach (var row in rows)
            {
                lifetime.Token.ThrowIfCancellationRequested(); context.Check(scope);
                lock (gate) if (!Current(scope, selected)) return;
                // A new follow starts with undecided phase and queue state.
                // The per-response catalog evidence expires with the page.
                observations.Track(CatalogCodec.Copy(row) with { Phase = "unknown", Queued = false }, scope.Version);
            }
        }
        catch { /* An obsolete optional observation must not replace the list. */ }
    }
    public void Invalidate(string expectedEpoch, bool refreshProjects = true)
    {
        var scope = context.Capture(expectedEpoch); var selected = Prepare(scope);
        lock (gate) { if (!Current(scope, selected)) throw ApiFault.SourceChanged(); generation++; cache.Clear(); pending.Clear(); searches.Clear(); }
        if (refreshProjects)
        {
            projects.Invalidate(scope);
            if (Enabled)
            {
                Interlocked.Increment(ref catalogBarrier);
                context.RecordCatalogReset("projects");
                RequestScan(scope);
            }
        }
        else projects.InvalidateMetadata(scope);
    }
    public async Task<ProjectCreationContext> CreationProjectAsync(string expectedEpoch, string id, CancellationToken cancellationToken)
    {
        var scope = context.Capture(expectedEpoch); Invalidate(expectedEpoch);
        var result = await projects.CreationProjectAsync(scope, id, cancellationToken).ConfigureAwait(false);
        await context.RequireAsync(scope, cancellationToken).ConfigureAwait(false); return result;
    }
    internal async Task<ThreadSummary> DecorateAsync(NativeReadScope scope, ThreadSummary row, JsonElement thread, CancellationToken ct,
        bool includeDesktopAssignments)
    {
        var result = await projects.DecorateAsync(scope, [row], [thread], ct, includeDesktopAssignments).ConfigureAwait(false); context.Check(scope); return result[0];
    }
    internal Task RequireProjectlessAsync(NativeReadScope scope, string id, JsonElement thread, CancellationToken ct) => projects.RequireProjectlessAsync(scope, id, thread, ct);
    internal Task RequireCreationProjectAsync(NativeReadScope scope, ProjectCreationContext project, string id, JsonElement thread, CancellationToken ct) =>
        projects.RequireCreationProjectAsync(scope, project, id, thread, ct);
    public ValueTask DisposeAsync() { lock (gate) { closed = true; return new(disposal ??= Task.Run(DisposeCoreAsync)); } }
    private async Task DisposeCoreAsync()
    {
        context.Notification -= OnNotification;
        changes.Writer.TryComplete();
        await lifetime.CancelAsync().ConfigureAwait(false); var index = projects.DisposeAsync().AsTask(); Task[] active;
        lock (gate) { cache.Clear(); pending.Clear(); searches.Clear(); active = [.. workers, .. searchWorkers]; }
        try { await Task.WhenAll(active).ConfigureAwait(false); } catch { /* Already observed failures of owned reads. */ }
        await index.ConfigureAwait(false);
        await refreshWorker.ConfigureAwait(false);
    }
}
