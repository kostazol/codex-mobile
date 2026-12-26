using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public sealed partial class NativeProjectIndex
{
    internal sealed record SearchMembership(ThreadSummary[] Rows, bool Complete, string? Revision, string? DesktopRevision = null);

    internal async Task<SearchMembership> SearchMembershipAsync(NativeReadScope scope, ThreadFilter filter, ThreadSummary[] rows,
        JsonElement[] native, string[] seeds, long revision, string term, Func<ThreadSummary, bool> matches, CancellationToken ct)
    {
        var key = Prepare(scope);
        if (key.Fence != revision) throw ApiFault.SourceChanged();
        var filtered = filter.ProjectId is not null || filter.Projectless;
        Catalog catalog;
        try { catalog = await LoadAsync(scope, ct).ConfigureAwait(false); }
        catch (ApiFault error) when (error.Code is "projects_unavailable" or "project_budget_exceeded")
        { return new(filtered ? [] : rows, false, null); }
        if (catalog.Membership is not { } source) return new(filtered ? [] : rows, false, null);

        // When a folder name cannot match, only a title or a verified automation label can.
        // Avoid making a single unrelated cache miss block the whole page on Desktop history.
        // Profiles without an assignments table may have a separate Desktop directory.
        var byProject = true;
        if (catalog.HasPersistedAssignments)
        {
            bool MatchesProject(string name) => CatalogCodec.Lower(name).Contains(term, StringComparison.Ordinal);
            byProject = !filter.Projectless && (filter.ProjectId is { } id
                ? source.Names.TryGetValue(id, out var name) && MatchesProject(name)
                : source.Names.Values.Any(MatchesProject));
            if (!byProject) rows = rows.Where(matches).ToArray();
        }

        var threads = native.Select(CatalogCodec.Thread).ToDictionary(row => row.Id, StringComparer.Ordinal);
        var nativeIds = threads.ToDictionary(pair => pair.Key, pair => catalog.HasPersistedAssignments
            ? pair.Value.ProjectId : ResolveProjectAlias(source, pair.Value.ProjectId), StringComparer.Ordinal);
        // Sparse searches can stop as soon as the missing IDs are observed. A broad search
        // benefits from sharing one complete history across its many continuations.
        HashSet<string>? wanted = null;
        if (catalog.HasPersistedAssignments && projectAssignments is not null)
        {
            lock (gate)
            {
                if (!Current(key)) throw ApiFault.SourceChanged();
                wanted = rows.Where(row => NeedsHistory(source, row.Id, nativeIds[row.Id]))
                    .Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
            }
        }
        var needsDesktop = projectAssignments is not null && (!catalog.HasPersistedAssignments || wanted is { Count: > 0 });
        var targeted = !byProject && wanted is { Count: > 0 and <= 10 };
        var history = needsDesktop ? await DesktopHistoryAsync(scope, seeds, ct,
            wanted: targeted ? wanted : null).ConfigureAwait(false) : null;
        var assignments = history?.Assignments ?? NoDesktopAssignments;
        var desktop = !catalog.HasPersistedAssignments && history is not null ? ReadDesktopProjects(source, history) : null;
        var desktopNames = desktop?.Projects.ToDictionary(project => project.Id, project => project.Name, StringComparer.Ordinal);
        var projectName = filter.ProjectId is { } selected ? desktopNames?.GetValueOrDefault(selected) ?? source.Names.GetValueOrDefault(selected) : null;
        if (filter.ProjectId is not null && projectName is null)
        {
            if (needsDesktop && history is null) return new([], false, null);
            throw ProjectUnavailable();
        }

        var result = new List<ThreadSummary>(rows.Length);
        var complete = true;
        foreach (var row in rows)
        {
            var thread = threads[row.Id];
            var nativeId = nativeIds[row.Id];
            if (catalog.HasPersistedAssignments)
            {
                Resolution resolved;
                lock (gate)
                {
                    if (!Current(key)) throw ApiFault.SourceChanged();
                    // A concurrent full scan or visible refresh can finish while a targeted
                    // read is waiting on Desktop. Never overwrite its newer evidence.
                    var evidence = history;
                    if (targeted)
                    {
                        if (desktopMembership is { History: { } latest } snapshot && Fresh(snapshot.At, 60)) evidence = latest;
                        else if (!NeedsHistory(source, row.Id, nativeId)) evidence = null;
                    }
                    resolved = Resolve(source, row.Id, nativeId, thread.Projectless, evidence, true);
                }
                complete &= !resolved.Incomplete && (resolved.Known || wanted?.Contains(row.Id) != true);
                if (filtered && (!resolved.Known || resolved.Id != filter.ProjectId)) continue;
                result.Add(resolved.Known ? row with { ProjectId = resolved.Id, Project = resolved.Id is null ? null : source.Names[resolved.Id] }
                    : WithoutMembership(row, null));
                continue;
            }
            var id = ProjectId(source, row.Id, nativeId, assignments);
            var desktopId = desktop is null ? null : DesktopProjectId(source, desktop, row.Id, nativeId, assignments);
            var unknown = history?.Unknown.Contains(row.Id) == true || assignments.ContainsKey(row.Id);
            var verifiedProjectless = source.Projectless.Contains(row.Id) ||
                !unknown && !source.Assigned.Contains(row.Id) && id is null && desktopId is null &&
                (history?.Projectless.Contains(row.Id) == true || thread.Projectless && (projectAssignments is null || history?.Complete == true));
            var unresolved = id is null && desktopId is null &&
                (needsDesktop && history is null && NeedsDesktopAssignment(source, row.Id, nativeId) ||
                !verifiedProjectless && (thread.ProjectId is not null || unknown));
            complete &= !unresolved;
            if (filter.Projectless && !verifiedProjectless || filter.ProjectId is { } project && id != project && desktopId != project)
                continue;
            id = filter.ProjectId ?? desktopId ?? id;
            var name = id is null ? null : desktopNames?.GetValueOrDefault(id) ?? source.Names.GetValueOrDefault(id);
            result.Add(id is not null || verifiedProjectless ? row with { ProjectId = id, Project = name } : row);
        }

        context.Check(scope);
        lock (gate) if (!Current(key)) throw ApiFault.SourceChanged();
        var desktopRevision = history?.Complete != true ? null : CatalogCodec.Revision(new
        {
            desktop = desktop?.Revision,
            assignments = assignments.OrderBy(row => row.Key, StringComparer.Ordinal),
            projectless = history.Projectless.Order(StringComparer.Ordinal),
            unknown = history.Unknown.Order(StringComparer.Ordinal)
        });
        return new(result.ToArray(), complete, source.Revision, desktopRevision);
    }
}
