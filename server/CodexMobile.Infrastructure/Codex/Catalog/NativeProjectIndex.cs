using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Observation;

namespace CodexMobile.Infrastructure.Codex.Catalog;

/// <summary>Bounded explicit project membership and metadata snapshots for one source.</summary>
public sealed partial class NativeProjectIndex(NativeSourceContext context, IProjectStateReader state, TimeProvider clock,
    IDesktopThreadActivityTool? projectAssignments = null, ProjectCacheSettings? cacheSettings = null) : IAsyncDisposable
{
    private static readonly IReadOnlyDictionary<string, string> NoDesktopAssignments = new Dictionary<string, string>();
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly HashSet<Task> workers = [];
    private long sourceVersion = -1, generation;
    private bool closed;
    private Task? disposal;
    private Catalog? catalog;
    private Task<Catalog>? catalogPending;
    private long? failedAt;
    private Metadata? metadata;
    private Task<Metadata>? metadataPending;
    private (long At, Exception Error)? metadataFailure;
    private DesktopMembership? desktopMembership;
    private Task<DesktopMembership>? desktopMembershipPending;
    private readonly Dictionary<string, Snapshot> snapshots = new(StringComparer.Ordinal);
    private sealed record Key(long SourceVersion, long Generation, long Fence);
    private long fence;
    internal void Fence() => Interlocked.Increment(ref fence);
    internal long CaptureRevision(NativeReadScope scope) => Prepare(scope).Fence;
    private sealed record NativeProjects(List<Project> Projects, Dictionary<string, string> Names, Dictionary<string, string> Aliases, bool IdentityConflict);
    private sealed record Catalog(Project[] Projects, CatalogMembership? Membership, bool HasPersistedAssignments, bool IdentityConflict, string Revision, long At);
    private sealed record CatalogMembership(Dictionary<string, string> Names, Dictionary<string, string> LegacyIds, Dictionary<string, string> Assignments, HashSet<string> Assigned, HashSet<string> Projectless, string Revision);
    private sealed record Metadata(CatalogThread[] Rows, string[] DesktopSeeds, long At);
    private sealed record DesktopMembership(DesktopProjectSnapshot? History, long At);
    private sealed record Snapshot(ThreadSummary[] Rows, long At, string Filter);
    private static ApiFault Unavailable() => new(503, "projects_unavailable", "Desktop project membership is unavailable. Refresh after checking the PC.");
    private Key Prepare(NativeReadScope scope)
    {
        context.Check(scope);
        lock (gate)
        {
            if (closed || scope.Version < sourceVersion) throw ApiFault.SourceChanged();
            if (sourceVersion != scope.Version) { sourceVersion = scope.Version; Clear(); ResetCache(); pendingRemoval.Clear(); }
            return new(sourceVersion, generation, Volatile.Read(ref fence));
        }
    }
    private void Clear()
    {
        Fence();
        generation++;
        catalog = null; catalogPending = null; failedAt = null;
        metadata = null; metadataPending = null; metadataFailure = null;
        desktopMembership = null; desktopMembershipPending = null;
        visiblePending = null;
        snapshots.Clear();
    }
    private bool Current(Key key) => !closed && sourceVersion == key.SourceVersion && generation == key.Generation && key.Fence == Volatile.Read(ref fence);
    private bool Fresh(long at, int seconds) => clock.GetElapsedTime(at) < TimeSpan.FromSeconds(seconds);
    private Task<T> Start<T>(Func<Task<T>> run)
    {
        if (workers.Count >= 16) throw new ApiFault(503, "source_busy", "Too many project catalog reads are pending.", true);
        var task = Task.Run(run); workers.Add(task);
        _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) workers.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }
    private async Task<Catalog> LoadAsync(NativeReadScope scope, CancellationToken cancellationToken)
    {
        var key = Prepare(scope); Task<Catalog> task;
        lock (gate)
        {
            if (!Current(key)) throw ApiFault.SourceChanged();
            if (catalog is { } cached && Fresh(cached.At, 30)) return cached;
            if (failedAt is { } at && Fresh(at, 30)) throw Unavailable();
            task = catalogPending ??= Start(() => LoadCoreAsync(scope, key));
        }
        var value = await task.WaitAsync(cancellationToken).ConfigureAwait(false); context.Check(scope);
        lock (gate) if (!Current(key)) throw ApiFault.SourceChanged();
        return value;
    }
    private async Task<CatalogMembership> LoadMembershipAsync(NativeReadScope scope, CancellationToken cancellationToken) =>
        await LoadAsync(scope, cancellationToken).ConfigureAwait(false) is { HasPersistedAssignments: true, Membership: { } membership }
            ? membership : throw Unavailable();

    private async Task<Catalog> LoadCoreAsync(NativeReadScope scope, Key key)
    {
        try
        {
            JsonElement saved, assignments;
            try
            {
                saved = await state.ReadAsync(lifetime.Token).ConfigureAwait(false);
                assignments = CatalogCodec.Field(saved, "thread-project-assignments");
                if (saved.ValueKind != JsonValueKind.Object || CatalogCodec.Field(saved, "local-projects").ValueKind != JsonValueKind.Object ||
                    assignments.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined)) throw Unavailable();
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { throw; }
            catch { throw Unavailable(); }
            var hasPersistedAssignments = assignments.ValueKind == JsonValueKind.Object;
            var (projects, names, legacy, identityConflict) = await ReadNativeProjectsAsync(context, scope, lifetime.Token).ConfigureAwait(false);
            CatalogMembership? membership = null;
            if (hasPersistedAssignments || !identityConflict)
            {
                try { membership = ReadMembership(saved, assignments, projects, names, legacy); }
                catch (ApiFault error) when (!hasPersistedAssignments && error.Code == "projects_unavailable") { }
            }
            var revision = hasPersistedAssignments ? membership!.Revision : CatalogCodec.Revision(new { projects, membershipAvailable = false });
            var value = new Catalog(projects.ToArray(), membership, hasPersistedAssignments, identityConflict, revision, clock.GetTimestamp()); context.Check(scope);
            BindCache(scope, key, saved, value);
            return value;
        }
        catch { lock (gate) if (Current(key)) failedAt = clock.GetTimestamp(); throw; }
        finally { lock (gate) if (Current(key)) catalogPending = null; }
    }

    private static async Task<NativeProjects> ReadNativeProjectsAsync(NativeSourceContext context, NativeReadScope scope, CancellationToken ct)
    {
        var projects = new List<Project>();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        var identityConflict = false;
        string? cursor = null;
        var pages = 0;
        do
        {
            var input = new Dictionary<string, object?> { ["limit"] = 100 }; if (cursor is not null) input["cursor"] = cursor;
            var page = await context.ReadAsync(scope, "project/list", input, ct).ConfigureAwait(false); pages++;
            var data = CatalogCodec.Field(page, "data"); if (data.ValueKind != JsonValueKind.Array) throw Unavailable();
            foreach (var entry in data.EnumerateArray())
            {
                if (projects.Count >= 400) throw new ApiFault(503, "project_budget_exceeded", "Project catalog exceeds the audited bound. No partial catalog is shown.");
                var id = CatalogCodec.Text(CatalogCodec.Field(entry, "id")); var name = CatalogCodec.Text(CatalogCodec.Field(entry, "name"));
                if (id is null || !CatalogCodec.Identifier(id) || name is null) throw Unavailable();
                var project = new Project(id, CatalogCodec.Clip(name)); projects.Add(project);
                if (names.ContainsKey(id)) identityConflict = true;
                names[id] = project.Name;
                AddAlias(id, id);
                if (CatalogCodec.Text(CatalogCodec.Field(CatalogCodec.Field(entry, "metadata"), "codex.localProjectId")) is { } oldId)
                    AddAlias(oldId, id);
            }
            var next = CatalogCodec.Field(page, "nextCursor"); cursor = UsageProjection.Truthy(next) ? CatalogCodec.Text(next) ?? throw Unavailable() : null;
            if (cursor is not null && (!cursors.Add(cursor) || projects.Count >= 400 || pages >= 4)) throw new ApiFault(503, "project_budget_exceeded", "Project catalog exceeds the audited bound. No partial catalog is shown.");
        } while (cursor is not null);
        return new(projects, names, aliases, identityConflict);

        void AddAlias(string alias, string canonical)
        {
            if (aliases.TryGetValue(alias, out var existing) && existing != canonical) identityConflict = true;
            aliases[alias] = canonical;
        }
    }

    internal static async Task<IReadOnlyDictionary<string, string>?> ReadNativeAliasesAsync(NativeSourceContext context, NativeReadScope scope,
        JsonElement saved, string profileHome, CancellationToken ct)
    {
        var native = await ReadNativeProjectsAsync(context, scope, ct).ConfigureAwait(false);
        if (native.IdentityConflict) return null;
        ReadHostAliases(saved, profileHome, native.Names, native.Aliases);
        context.Check(scope);
        return native.Aliases;
    }

    private static void ReadHostAliases(JsonElement saved, string profileHome, Dictionary<string, string> names, Dictionary<string, string> legacy)
    {
        var hostMaps = CatalogCodec.Field(saved, "app-server-project-id-by-legacy-project-id-by-host");
        if (hostMaps.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object)) throw Unavailable();
        static string Host(string value) => OperatingSystem.IsWindows() ? CatalogCodec.Lower(value.Replace('\\', '/')) : value;
        var host = Host("local:" + Path.TrimEndingDirectorySeparator(profileHome));
        if (hostMaps.ValueKind == JsonValueKind.Object) foreach (var (name, mappings) in CatalogCodec.Entries(hostMaps))
        {
            if (Host(name) != host) continue;
            if (mappings.ValueKind != JsonValueKind.Object || mappings.EnumerateObject().Count() > 10000) throw Unavailable();
            foreach (var (oldId, newValue) in CatalogCodec.Entries(mappings))
            {
                var newId = CatalogCodec.Text(newValue) ?? throw Unavailable(); if (!names.ContainsKey(newId)) continue;
                if (legacy.TryGetValue(oldId, out var existing) && existing != newId) throw Unavailable();
                legacy[oldId] = newId;
            }
        }
    }

    private CatalogMembership ReadMembership(JsonElement saved, JsonElement persistedAssignments, List<Project> projects,
        Dictionary<string, string> names, Dictionary<string, string> legacy)
    {
        ReadHostAliases(saved, state.ProfileHome, names, legacy);
        var assignments = new Dictionary<string, string>(StringComparer.Ordinal);
        var records = persistedAssignments.ValueKind == JsonValueKind.Undefined ? [] : CatalogCodec.Entries(persistedAssignments).ToArray();
        var hosts = CatalogCodec.Field(saved, "thread-project-membership-host-ids");
        if (hosts.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object)) throw Unavailable();
        var assigned = records.Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        var foreign = new HashSet<string>(StringComparer.Ordinal);
        if (hosts.ValueKind == JsonValueKind.Object)
        {
            if (hosts.EnumerateObject().Count() > 10000) throw Unavailable();
            foreach (var (id, host) in CatalogCodec.Entries(hosts))
                if (CatalogCodec.Text(host) != "local") foreign.Add(id);
        }
        assigned.UnionWith(foreign);
        var explicitNone = CatalogCodec.Field(saved, "projectless-thread-ids");
        if (!UsageProjection.Truthy(explicitNone)) explicitNone = JsonSerializer.SerializeToElement(Array.Empty<string>());
        if (records.Length > 10000 || explicitNone.ValueKind != JsonValueKind.Array || explicitNone.GetArrayLength() > 10000) throw Unavailable();
        var projectless = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in explicitNone.EnumerateArray()) { if (CatalogCodec.Text(entry) is not { Length: > 0 } id) throw Unavailable(); projectless.Add(id); }
        projectless.ExceptWith(foreign);
        foreach (var (id, assignment) in records)
        {
            var kind = CatalogCodec.Text(CatalogCodec.Field(assignment, "projectKind")); var projectId = CatalogCodec.Text(CatalogCodec.Field(assignment, "projectId"));
            if (kind is null || string.IsNullOrEmpty(projectId)) throw Unavailable();
            if (kind == "local" && !foreign.Contains(id) && !projectless.Contains(id) && legacy.TryGetValue(projectId, out var target)) assignments[id] = target;
        }
        var revision = CatalogCodec.Revision(new { projects, assignments = assignments.Select(pair => new[] { pair.Key, pair.Value }).ToArray(), projectless = projectless.ToArray() });
        return new(names, legacy, assignments, assigned, projectless, revision);
    }

    private async Task<DesktopProjectSnapshot?> DesktopHistoryAsync(NativeReadScope scope, string[] seeds, CancellationToken ct,
        bool allowRefresh = true, IReadOnlySet<string>? wanted = null)
    {
        if (projectAssignments is null || seeds.Length == 0) return null;
        var key = Prepare(scope);
        Task<DesktopMembership> task;
        lock (gate)
        {
            if (!Current(key)) throw ApiFault.SourceChanged();
            if (desktopMembership is { } cached && Fresh(cached.At, cached.History is not null ? 60 : 2))
                return cached.History;
            if (!allowRefresh) return null;
            if (desktopMembershipPending is not null) task = desktopMembershipPending;
            else if (wanted is not null) task = Start(() => ReadDesktopHistoryAsync(scope, key, seeds, wanted, ct));
            else task = desktopMembershipPending = Start(() => ReadDesktopHistoryAsync(scope, key, seeds));
        }
        var value = await task.WaitAsync(ct).ConfigureAwait(false);
        context.Check(scope);
        lock (gate) if (!Current(key)) throw ApiFault.SourceChanged();
        return value.History;
    }

    private async Task<DesktopProjectAssignment?> DesktopAssignmentAsync(NativeReadScope scope, string id, CancellationToken ct)
    {
        var key = Prepare(scope);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        DesktopProjectAssignment? assignment = null;
        try
        {
            var turn = await NativeThreadReads.LatestCatalogTurnAsync(context, scope, id, deadline.Token).ConfigureAwait(false);
            if (turn is not null)
                assignment = await projectAssignments!.ReadProjectAssignmentAsync(id, turn, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested && !lifetime.IsCancellationRequested) { }
        catch (ApiFault error) when (DesktopMembershipUnavailable(error)) { }
        context.Check(scope);
        lock (gate) if (!Current(key)) throw ApiFault.SourceChanged();
        return assignment;
    }

    private async Task<DesktopMembership> ReadDesktopHistoryAsync(NativeReadScope scope, Key key, string[] seeds,
        IReadOnlySet<string>? wanted = null, CancellationToken ct = default)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, ct);
        // Leave headroom for the native catalog and Android's eight-second folder deadline.
        deadline.CancelAfter(TimeSpan.FromMilliseconds(6500));
        try
        {
            DesktopProjectSnapshot? history;
            try { history = await LookupDesktopHistoryAsync(scope, seeds, wanted, deadline.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested && !lifetime.IsCancellationRequested) { history = null; }
            catch (ApiFault error) when (DesktopMembershipUnavailable(error)) { history = null; }
            context.Check(scope);
            var value = new DesktopMembership(history, clock.GetTimestamp());
            // Targeted reads belong only to their caller. Resolve caches verified IDs individually.
            if (wanted is not null) return value;
            lock (gate)
            {
                if (!Current(key)) throw ApiFault.SourceChanged();
                if (history is not null) evidenceVersion++;
                return desktopMembership = value;
            }
        }
        finally { lock (gate) if (wanted is null && Current(key)) desktopMembershipPending = null; }
    }
    private static bool DesktopMembershipUnavailable(ApiFault error) => error.Code is "desktop_projects_unavailable" or
        "desktop_project_history_incomplete" or "desktop_unavailable" or "codex_unavailable" or "source_busy" or "codex_read_failed";
    private async Task<DesktopProjectSnapshot?> LookupDesktopHistoryAsync(NativeReadScope scope, string[] seeds,
        IReadOnlySet<string>? wanted, CancellationToken ct)
    {
        foreach (var id in seeds)
        {
            try
            {
                var turn = await NativeThreadReads.LatestCatalogTurnAsync(context, scope, id, ct).ConfigureAwait(false);
                if (turn is null) continue;
                var history = wanted is null
                    ? await projectAssignments!.ProjectHistoryAsync(id, turn, ct).ConfigureAwait(false)
                    : await projectAssignments!.ProjectHistoryForAsync(id, turn, wanted, DesktopProjectTools.ProjectHistoryPageBudget, ct).ConfigureAwait(false);
                context.Check(scope);
                return history;
            }
            catch (ApiFault error) when (DesktopMembershipUnavailable(error)) { context.Check(scope); }
        }
        context.Check(scope);
        return null;
    }
    public void Invalidate(NativeReadScope scope) { var key = Prepare(scope); lock (gate) { if (!Current(key)) throw ApiFault.SourceChanged(); Clear(); } }
    public ValueTask DisposeAsync() { lock (gate) { closed = true; return new(disposal ??= Task.Run(DisposeCoreAsync)); } }
    private async Task DisposeCoreAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false); Task[] active;
        lock (gate) { Clear(); active = workers.ToArray(); }
        try { await Task.WhenAll(active).ConfigureAwait(false); } catch { /* Observed read failures never replay source operations. */ }
        if (writer is not null) await writer.FlushAsync().ConfigureAwait(false);
    }
}
