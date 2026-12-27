using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Chats;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public sealed record ProjectCreationContext(Project Project, [property: JsonIgnore] string NativeProjectId, string[] Roots,
    [property: JsonIgnore] bool DesktopCatalogSelection);

public sealed partial class NativeProjectIndex
{
    private sealed record DesktopCatalog(Project[] Projects, Dictionary<string, string> NativeProjectIds, string Revision);

    public async Task<ProjectPage> ProjectsAsync(NativeReadScope scope, string? cursor, string query, CancellationToken cancellationToken)
    {
        var key = Prepare(scope);
        var source = await LoadAsync(scope, cancellationToken).ConfigureAwait(false);
        var desktop = await ReadDesktopCatalogAsync(scope, source, cancellationToken).ConfigureAwait(false);
        context.Check(scope);
        lock (gate) if (!Current(key)) throw ApiFault.SourceChanged();
        var sourceRevision = desktop?.Revision ?? source.Revision; var offset = 0;
        var term = CatalogCodec.Lower(CatalogCodec.Trim(query)); var kind = term.Length == 0 ? "projects" : "projects:" + term;
        if (!string.IsNullOrEmpty(cursor))
        {
            var parsed = CatalogCodec.ProjectCursor(cursor);
            if (parsed.Kind != kind || parsed.Revision != sourceRevision) throw new ApiFault(409, "project_snapshot_expired", "The project list or search changed. Refresh it before loading more.");
            offset = parsed.Offset;
        }
        var matches = (desktop?.Projects ?? source.Projects).Where(project => CatalogCodec.Lower(project.Name).Contains(term, StringComparison.Ordinal)).ToArray();
        var projects = matches.Skip(offset).Take(20).ToArray(); var next = offset + projects.Length;
        return new(1, projects, next < matches.Length ? CatalogCodec.Encode(new { kind, revision = sourceRevision, offset = next }) : null,
            CatalogCodec.Revision(new { source = sourceRevision, kind, offset, projects }), clock.GetUtcNow().ToUnixTimeMilliseconds());
    }

    private async Task<DesktopCatalog?> ReadDesktopCatalogAsync(NativeReadScope scope, Catalog catalog, CancellationToken ct)
    {
        if (catalog.HasPersistedAssignments || catalog.Membership is not { } source || projectAssignments is null) return null;
        try
        {
            var metadata = await MetadataAsync(scope, ct).ConfigureAwait(false);
            var history = await DesktopHistoryAsync(scope, metadata.DesktopSeeds, ct).ConfigureAwait(false);
            return DesktopProjects(source, metadata.Rows, history);
        }
        catch (ApiFault error) when (error.Code is "projects_unavailable" or "project_metadata_incomplete" or "catalog_source_invalid" or "codex_unavailable" or "source_busy" or "codex_read_failed")
        {
            return null;
        }
    }

    private static DesktopCatalog? DesktopProjects(CatalogMembership source, CatalogThread[] threads, DesktopProjectSnapshot? history)
    {
        if (history is null || !threads.Any(row => !source.Projectless.Contains(row.Id) && history.Assignments.ContainsKey(row.Id))) return null;
        var catalog = ReadDesktopProjects(source, history);
        if (catalog is null || threads.Any(row => !source.Projectless.Contains(row.Id) && ResolveProjectAlias(source, row.ProjectId) is { } id &&
            !catalog.NativeProjectIds.ContainsKey(id))) return null;
        return catalog;
    }

    private static DesktopCatalog? ReadDesktopProjects(CatalogMembership source, DesktopProjectSnapshot history)
    {
        if (history.Projects.Length == 0) return null;

        var projects = new List<Project>(history.Projects.Length);
        var localIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var project in history.Projects)
        {
            if (project is not { Kind: "local", HostId: "local", Name: { } name } || !CatalogCodec.Identifier(project.Id) ||
                !localIds.Add(project.Id) || string.IsNullOrWhiteSpace(name)) return null;
            projects.Add(new(project.Id, CatalogCodec.Clip(name)));
        }
        if (history.Assignments.Values.Any(id => !localIds.Contains(id))) return null;

        var desktopIds = history.Projects.Select(project => (Project: project.Id, Native: ResolveProjectAlias(source, project.Id)))
            .Where(row => row.Native is not null).GroupBy(row => row.Native!, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().Project, StringComparer.Ordinal);
        return new(projects.ToArray(), desktopIds, CatalogCodec.Revision(new { desktopProjects = projects }));
    }
    public async Task<ThreadSummary[]> DecorateAsync(NativeReadScope scope, ThreadSummary[] rows, JsonElement[]? native, CancellationToken cancellationToken,
        bool includeDesktopAssignments = true, bool background = false, long? revision = null)
    {
        var key = Prepare(scope);
        if (revision is not null && key.Fence != revision) throw ApiFault.SourceChanged();
        var catalog = await LoadAsync(scope, cancellationToken).ConfigureAwait(false);
        var source = catalog.Membership ?? throw Unavailable();
        if (!includeDesktopAssignments && !catalog.HasPersistedAssignments) throw Unavailable();
        var nativeProjectIds = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var entry in native ?? [])
            if (CatalogCodec.Text(CatalogCodec.Field(entry, "id")) is { } id)
                nativeProjectIds[id] = CatalogCodec.Text(CatalogCodec.Field(entry, "projectId"));
        DesktopCatalog? desktop = null;
        IReadOnlyDictionary<string, string> assignments = NoDesktopAssignments;
        if (!catalog.HasPersistedAssignments)
        {
            Metadata? current;
            lock (gate)
            {
                if (!Current(key)) throw ApiFault.SourceChanged();
                current = metadata is { } cached && Fresh(cached.At, 30) ? cached : null;
            }
            // Recents can use the exact native rows already read for this page.
            // A project-folder scan may strengthen that evidence when it's cached.
            var historyTask = DesktopHistoryAsync(scope, current?.DesktopSeeds ?? DesktopSeeds(native), cancellationToken,
                allowRefresh: HasDemand?.Invoke() ?? true);
            DesktopProjectSnapshot? history = null;
            bool warm;
            lock (gate) warm = rows.All(row => known.ContainsKey(row.Id));
            try
            {
                history = await historyTask.WaitAsync(TimeSpan.FromMilliseconds(background || warm ? 1 : 1800),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                _ = historyTask.ContinueWith(done =>
                {
                    if (done.IsCompletedSuccessfully && done.Result is not null) OnRefreshed?.Invoke();
                    else _ = done.Exception;
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
            if (history is not null)
            {
                desktop = DesktopProjects(source, current?.Rows ?? (native ?? []).Select(CatalogCodec.Thread).ToArray(), history);
                assignments = history.Assignments;
            }
        }
        else if (includeDesktopAssignments)
            await RefreshVisibleAsync(scope, source, key, rows, nativeProjectIds, native, cancellationToken, background).ConfigureAwait(false);

        var nativeNone = (native ?? []).Where(e => CatalogCodec.Field(e, "projectId").ValueKind == JsonValueKind.Null)
            .Select(e => CatalogCodec.Text(CatalogCodec.Field(e, "id"))).OfType<string>().ToHashSet(StringComparer.Ordinal);
        context.Check(scope);
        lock (gate)
        {
            if (!Current(key)) throw ApiFault.SourceChanged();
            var history = desktopMembership is { } recent && Fresh(recent.At, 15) ? recent.History : null;
            return rows.Select(row =>
            {
                var nativeId = nativeProjectIds.GetValueOrDefault(row.Id);
                if (includeDesktopAssignments && catalog.HasPersistedAssignments)
                {
                    var value = Resolve(source, row.Id, nativeId, nativeNone.Contains(row.Id), history, true);
                    if (!value.Known) return WithoutMembership(row, value.Label);
                    return CatalogCodec.Copy(row) with { ProjectId = value.Id, Project = value.Id is null ? null : source.Names[value.Id] };
                }
                if (!catalog.HasPersistedAssignments) nativeId = ResolveProjectAlias(source, nativeId);
                var id = desktop is null ? ProjectId(source, row.Id, nativeId, assignments) : DesktopProjectId(source, desktop, row.Id, nativeId, assignments);
                if (id is null && !catalog.HasPersistedAssignments && !source.Projectless.Contains(row.Id))
                {
                    if (history?.Projectless.Contains(row.Id) == true || history?.Unknown.Contains(row.Id) == true ||
                        nativeProjectIds.GetValueOrDefault(row.Id) is not null) Forget(row.Id);
                    var last = known.GetValueOrDefault(row.Id)?.ProjectId;
                    return WithoutMembership(row, last is null ? null : source.Names.GetValueOrDefault(last));
                }
                if (!catalog.HasPersistedAssignments && (id is null || ResolveProjectAlias(source, id) is not null))
                    Remember(row.Id, ResolveProjectAlias(source, id), nativeId is null ? "desktop" : "native");
                var name = id is null ? null : desktop is null ? source.Names[id] : desktop.Projects.First(project => project.Id == id).Name;
                return CatalogCodec.Copy(row) with { ProjectId = id, Project = name };
            }).ToArray();
        }
    }

    private static ThreadSummary WithoutMembership(ThreadSummary row, string? label) =>
        new(row.Id, row.Title, row.UpdatedAt, row.Phase, row.Queued, label) { Additional = CatalogCodec.Copy(row).Additional };

    private static string[] DesktopSeeds(JsonElement[]? native) => (native ?? []).Where(NativeCatalog.Interactive)
        .Select(entry => CatalogCodec.Text(CatalogCodec.Field(entry, "id"))).OfType<string>().Where(CatalogCodec.Identifier)
        .Distinct(StringComparer.Ordinal).Take(3).ToArray();

    private static bool NeedsDesktopAssignment(CatalogMembership source, string id, string? nativeProjectId) =>
        nativeProjectId is null && !source.Projectless.Contains(id) && !source.Assigned.Contains(id);

    private static string? ResolveProjectAlias(CatalogMembership source, string? projectId) =>
        projectId is not null ? source.LegacyIds.GetValueOrDefault(projectId) : null;

    private static string? DesktopProjectId(CatalogMembership source, DesktopCatalog desktop, string id, string? nativeProjectId,
        IReadOnlyDictionary<string, string> assignments)
    {
        if (source.Projectless.Contains(id)) return null;
        return nativeProjectId is null ? assignments.GetValueOrDefault(id) : desktop.NativeProjectIds.GetValueOrDefault(nativeProjectId);
    }

    private static string? ProjectId(CatalogMembership source, string id, string? nativeProjectId, IReadOnlyDictionary<string, string> desktop)
    {
        if (source.Projectless.Contains(id)) return null;
        if (source.Assignments.TryGetValue(id, out var saved)) return saved;
        if (nativeProjectId is not null && source.Names.ContainsKey(nativeProjectId)) return nativeProjectId;
        return NeedsDesktopAssignment(source, id, nativeProjectId) && desktop.TryGetValue(id, out var legacy) &&
            source.LegacyIds.TryGetValue(legacy, out var canonical) ? canonical : null;
    }
    private async Task<Metadata> MetadataAsync(NativeReadScope scope, CancellationToken cancellationToken)
    {
        var key = Prepare(scope); Task<Metadata> task;
        lock (gate)
        {
            if (!Current(key)) throw ApiFault.SourceChanged();
            if (metadata is { } cached && Fresh(cached.At, 30)) return cached;
            if (metadataFailure is { } failure && Fresh(failure.At, 30)) throw failure.Error;
            var selected = metadataGeneration;
            task = metadataPending ??= Start(() => MetadataCoreAsync(scope, key, selected));
        }
        var value = await task.WaitAsync(cancellationToken).ConfigureAwait(false); context.Check(scope);
        lock (gate) if (!Current(key)) throw ApiFault.SourceChanged();
        return value;
    }
    private async Task<Metadata> MetadataCoreAsync(NativeReadScope scope, Key key, long selected)
    {
        try
        {
            var rows = new List<CatalogThread>(); var seeds = new List<string>(3);
            var cursors = new HashSet<string>(StringComparer.Ordinal); string? cursor = null; var pages = 0; long bytes = 2;
            do
            {
                var input = new Dictionary<string, object?>
                {
                    ["limit"] = 100, ["sortKey"] = "updated_at", ["sortDirection"] = "desc",
                    ["useStateDbOnly"] = true, ["archived"] = false, ["currentAccountOnly"] = scope.LimitCatalogToCurrentAccount
                };
                if (cursor is not null) input["cursor"] = cursor;
                var result = await context.ReadAsync(scope, "thread/list", input, lifetime.Token).ConfigureAwait(false); pages++;
                var data = CatalogCodec.Field(result, "data"); if (data.ValueKind != JsonValueKind.Array) throw Unavailable();
                foreach (var entry in data.EnumerateArray())
                {
                    if (rows.Count >= 1000) throw MetadataBudget();
                    bytes += CatalogCodec.Bytes(entry) + (rows.Count == 0 ? 0 : 1);
                    if (bytes > 8 * 1024 * 1024) throw MetadataBudget();
                    var row = CatalogCodec.Thread(entry);
                    rows.Add(row);
                    if (seeds.Count < 3 && NativeCatalog.Interactive(entry) && !seeds.Contains(row.Id))
                        seeds.Add(row.Id);
                }
                var next = CatalogCodec.Field(result, "nextCursor"); cursor = UsageProjection.Truthy(next) ? CatalogCodec.Text(next) ?? throw Unavailable() : null;
                if (cursor is not null && (cursors.Contains(cursor) || rows.Count >= 1000 || pages >= 10)) throw MetadataBudget();
                if (cursor is not null) cursors.Add(cursor);
            } while (cursor is not null);
            var value = new Metadata(rows.ToArray(), seeds.ToArray(), clock.GetTimestamp()); context.Check(scope);
            lock (gate) { if (!Current(key) || selected != metadataGeneration) throw ApiFault.SourceChanged(); metadata = value; }
            return value;
        }
        catch (Exception error) { lock (gate) if (Current(key) && selected == metadataGeneration) metadataFailure = (clock.GetTimestamp(), error); throw; }
        finally { lock (gate) if (Current(key) && selected == metadataGeneration) metadataPending = null; }
    }
    private static ApiFault MetadataBudget() => new(503, "project_metadata_incomplete", "The project chat catalog exceeds its read budget. No partial project result is shown.");
    internal async Task<(ThreadSummary[] Recent, string? NextCursor)> FilteredAsync(NativeReadScope scope, ThreadFilter filter, string? cursor, ThreadSummary[] observed, CancellationToken cancellationToken)
    {
        var cacheKey = Prepare(scope); var key = filter.Projectless ? "projectless" : "project:" + filter.ProjectId;
        Snapshot snapshot; string snapshotId; var offset = 0;
        lock (gate) foreach (var (id, value) in snapshots.ToArray()) if (!Fresh(value.At, 300)) snapshots.Remove(id);
        if (!string.IsNullOrEmpty(cursor))
        {
            var parsed = CatalogCodec.ProjectCursor(cursor); offset = parsed.Offset; snapshotId = parsed.Revision;
            lock (gate)
            {
                if (!Current(cacheKey)) throw ApiFault.SourceChanged();
                if (parsed.Kind != key || !snapshots.TryGetValue(snapshotId, out snapshot!) || snapshot.Filter != key) throw new ApiFault(409, "project_snapshot_expired", "This project page expired. Refresh the project list.");
            }
        }
        else
        {
            var catalog = await LoadAsync(scope, cancellationToken).ConfigureAwait(false);
            var source = catalog.Membership ?? throw Unavailable();
            if (filter.Projectless && !catalog.HasPersistedAssignments) throw Unavailable();
            if (catalog.HasPersistedAssignments && !filter.Projectless && (filter.ProjectId is null || !source.Names.ContainsKey(filter.ProjectId))) throw ProjectUnavailable();
            var metadata = await MetadataAsync(scope, cancellationToken).ConfigureAwait(false);
            var threads = metadata.Rows.Select(row => (Thread: row, NativeProject: catalog.HasPersistedAssignments
                ? row.ProjectId : ResolveProjectAlias(source, row.ProjectId))).ToArray();
            var unresolved = threads.Where(row => NeedsDesktopAssignment(source, row.Thread.Id, row.NativeProject)).ToArray();
            var history = catalog.HasPersistedAssignments && !NeedsHistory(cacheKey, source, unresolved.Select(row => (row.Thread.Id, row.NativeProject))) ? null
                : await DesktopHistoryAsync(scope, metadata.DesktopSeeds, cancellationToken).ConfigureAwait(false);
            var desktop = catalog.HasPersistedAssignments ? null : DesktopProjects(source, metadata.Rows, history);
            var assignments = history?.Assignments ?? NoDesktopAssignments;
            var projectName = filter.ProjectId is null ? null : desktop is null ? source.Names.GetValueOrDefault(filter.ProjectId)
                : desktop.Projects.FirstOrDefault(project => project.Id == filter.ProjectId)?.Name;
            if (!catalog.HasPersistedAssignments && unresolved.Any(row => history is null || (assignments.TryGetValue(row.Thread.Id, out var project)
                ? desktop is null && ResolveProjectAlias(source, project) is null : row.Thread.ProjectId is not null))) throw Unavailable();
            if (!filter.Projectless && projectName is null) throw ProjectUnavailable();
            (CatalogThread Thread, Resolution Value)[] resolved;
            lock (gate)
            {
                if (!Current(cacheKey)) throw ApiFault.SourceChanged();
                resolved = threads.Select(row => (row.Thread, catalog.HasPersistedAssignments
                    ? Resolve(source, row.Thread.Id, row.NativeProject, row.Thread.Projectless, history, true)
                    : new Resolution(true, desktop is null ? ProjectId(source, row.Thread.Id, row.NativeProject, assignments)
                        : DesktopProjectId(source, desktop, row.Thread.Id, row.NativeProject, assignments)))).ToArray();
            }
            if (resolved.Any(row => row.Value.Incomplete && (filter.Projectless || row.Value.Label is not null)) ||
                resolved.Any(row => row.Value.Incomplete) && !resolved.Any(row => row.Value.Known && row.Value.Id == filter.ProjectId))
                throw Unavailable();
            var rows = resolved
                .Where(row => row.Value.Known && row.Value.Id == filter.ProjectId)
                .Select(row => new ThreadSummary(row.Thread.Id, row.Thread.Title, row.Thread.UpdatedAt, "unknown", false, projectName) { ProjectId = filter.ProjectId, ProjectIdPrecedesProject = true })
                .OrderByDescending(row => row.UpdatedAt).ThenBy(row => row.Id, StringComparer.Create(CultureInfo.GetCultureInfo("en-US"), false)).ToArray();
            snapshotId = CatalogCodec.Revision(new { key, catalog = desktop?.Revision ?? source.Revision, rows = rows.Select(CatalogCodec.Row).ToArray() }); snapshot = new(rows, clock.GetTimestamp(), key); context.Check(scope);
            lock (gate)
            {
                if (!Current(cacheKey)) throw ApiFault.SourceChanged();
                if (!snapshots.ContainsKey(snapshotId) && snapshots.Count >= 16) snapshots.Remove(snapshots.Keys.First());
                snapshots[snapshotId] = snapshot;
            }
        }
        var live = observed.ToDictionary(row => row.Id, StringComparer.Ordinal);
        var recent = snapshot.Rows.Skip(offset).Take(10).Select(row => CatalogCodec.Copy(row) with { Phase = live.GetValueOrDefault(row.Id)?.Phase ?? "unknown", Queued = live.GetValueOrDefault(row.Id)?.Queued ?? false }).ToArray();
        var nextOffset = offset + recent.Length;
        return (recent, nextOffset < snapshot.Rows.Length ? CatalogCodec.Encode(new { kind = key, revision = snapshotId, offset = nextOffset }) : null);
    }
    private static ApiFault ProjectUnavailable() => new(404, "project_unavailable", "This project is unavailable. Refresh the project list.");
    public async Task<ProjectCreationContext> CreationProjectAsync(NativeReadScope scope, string id, CancellationToken cancellationToken)
    {
        Invalidate(scope);
        var key = Prepare(scope);
        var catalog = await LoadAsync(scope, cancellationToken).ConfigureAwait(false);
        var source = catalog.Membership ?? throw Unavailable();
        Project? desktopProject = null;
        var nativeId = id;
        if (catalog.HasPersistedAssignments)
        {
            if (!source.Names.ContainsKey(id)) throw ProjectUnavailable();
        }
        else
        {
            var desktop = await ReadDesktopCatalogAsync(scope, catalog, cancellationToken).ConfigureAwait(false) ?? throw Unavailable();
            desktopProject = desktop.Projects.SingleOrDefault(project => project.Id == id) ?? throw ProjectUnavailable();
            nativeId = ResolveProjectAlias(source, id) ?? throw DesktopProjectMappingUnavailable();
            if (desktop.NativeProjectIds.GetValueOrDefault(nativeId) != id) throw DesktopProjectMappingUnavailable();
        }
        var result = await context.ReadAsync(scope, "project/read", new { projectId = nativeId }, cancellationToken).ConfigureAwait(false);
        var project = CatalogCodec.Field(result, "project");
        var roots = CatalogCodec.Field(project, "roots"); var name = CatalogCodec.Text(CatalogCodec.Field(project, "name"));
        static bool Absolute(string value) => OperatingSystem.IsWindows() ? value.StartsWith('\\') || value.StartsWith('/') || value.Length > 2 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] is '\\' or '/' : value.StartsWith('/');
        if (CatalogCodec.Bytes(result) > 1048576 || CatalogCodec.Text(CatalogCodec.Field(project, "id")) != nativeId || name is null || roots.ValueKind != JsonValueKind.Array || roots.GetArrayLength() is 0 or > 128) throw RootsUnavailable();
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in roots.EnumerateArray()) { var path = CatalogCodec.Text(CatalogCodec.Field(root, "path")); if (path is null || path.Length > 4096 || !Absolute(path)) throw RootsUnavailable(); paths.Add(path); }
        context.Check(scope);
        lock (gate) if (!Current(key)) throw ApiFault.SourceChanged();
        return new(desktopProject ?? new(id, CatalogCodec.Clip(name)), nativeId, paths.ToArray(), desktopProject is not null);
    }

    internal async Task RequireCreationProjectAsync(NativeReadScope scope, ProjectCreationContext project, string id, JsonElement thread, CancellationToken ct)
    {
        var catalog = await LoadAsync(scope, ct).ConfigureAwait(false);
        var source = catalog.Membership ?? throw Unavailable();
        var native = CatalogCodec.Field(thread, "projectId");
        if (!project.DesktopCatalogSelection)
        {
            var nativeId = CatalogCodec.Text(native);
            if (ProjectId(source, id, nativeId, NoDesktopAssignments) == project.Project.Id) return;
            if (catalog.HasPersistedAssignments && !catalog.IdentityConflict && NeedsDesktopAssignment(source, id, nativeId) &&
                native.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null && NativeCatalog.Interactive(thread))
            {
                var history = await DesktopHistoryAsync(scope, [id], ct).ConfigureAwait(false);
                if (ResolveProjectAlias(source, history?.Assignments.GetValueOrDefault(id)) == project.NativeProjectId) return;
            }
            throw CreationProjectChanged();
        }

        if (catalog.HasPersistedAssignments ||
            ResolveProjectAlias(source, project.Project.Id) != project.NativeProjectId || source.Projectless.Contains(id)) throw CreationProjectChanged();
        if (native.ValueKind == JsonValueKind.String && ResolveProjectAlias(source, CatalogCodec.Text(native)) == project.NativeProjectId) return;
        if (native.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null && NativeCatalog.Interactive(thread))
        {
            var history = await DesktopHistoryAsync(scope, [id], ct).ConfigureAwait(false) ?? throw Unavailable();
            if (history.Assignments.GetValueOrDefault(id) == project.Project.Id) return;
        }
        throw CreationProjectChanged();
    }

    internal static ApiFault DesktopProjectMappingUnavailable() => new(409, "desktop_project_changed", "The project's Desktop identity has no unambiguous App Server mapping. No chat was created.", true);
    private static ApiFault CreationProjectChanged() => new(409, "project_changed", "This chat is no longer in the selected project. Refresh before creating a chat.");
    internal async Task RequireProjectlessAsync(NativeReadScope scope, string id, JsonElement thread, CancellationToken ct)
    {
        Invalidate(scope);
        var source = await LoadMembershipAsync(scope, ct).ConfigureAwait(false);
        if (source.Projectless.Contains(id)) return;
        if (source.Assigned.Contains(id) || CatalogCodec.Field(thread, "projectId").ValueKind != JsonValueKind.Null) throw ProjectlessChanged();
        if (projectAssignments is null) return;
        var assignment = await DesktopAssignmentAsync(scope, id, ct).ConfigureAwait(false) ??
            throw new ApiFault(409, "project_membership_unverified", "The source chat's Desktop project membership could not be verified. No chat was created. Refresh and try again.");
        if (assignment.ProjectId is not null) throw ProjectlessChanged();
    }
    private static ApiFault ProjectlessChanged() => new(409, "project_changed", "This chat is no longer explicitly without a project. Refresh before creating a chat.");
    private static ApiFault RootsUnavailable() => new(503, "project_roots_unavailable", "This project has no supported local folders. No chat was created.");
}
