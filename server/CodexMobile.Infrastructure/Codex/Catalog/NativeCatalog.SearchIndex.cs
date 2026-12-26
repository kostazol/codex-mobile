using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public sealed partial class NativeCatalog
{
    // Keep ordinals and bounded activity evidence, never a second copy of the
    // catalog or a reference to a retired generation for each device's cursor.
    private sealed record IndexedSearch(string Revision, bool Refreshing, bool TaskCoverage, bool Complete,
        int[] Positions, Dictionary<string, (string Phase, bool Queued)> Activity, int Offset = 0)
    {
        public bool Current(CatalogView? view) => view is not null && view.Revision == Revision &&
            view.Refreshing == Refreshing && view.TaskCoverage == TaskCoverage;
    }

    private CatalogView RequireSearchView(NativeReadScope scope, IndexedSearch index)
    {
        var view = CurrentCatalog(scope);
        return index.Current(view) ? view! : throw ExpiredSearch();
    }

    private async Task<IndexedSearch> MatchCatalogAsync(NativeReadScope scope, CatalogView view, ThreadSearch search, CancellationToken ct)
    {
        var filter = search.Filter;
        var filtered = filter.Projectless || filter.ProjectId is not null;
        if (filter.ProjectId is { } selected && !view.Projects.ContainsKey(selected) && !view.Refreshing)
            throw new ApiFault(404, "project_unavailable", "This project is unavailable. Refresh the project list.");
        var matchingProjects = view.Projects.Where(pair => !filter.Projectless &&
            (filter.ProjectId is null || pair.Key == filter.ProjectId) &&
            CatalogCodec.Lower(pair.Value).Contains(search.Term, StringComparison.Ordinal))
            .Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        var complete = !view.Refreshing && view.TaskCoverage;
        var positions = new List<int>();
        for (var i = 0; i < view.Rows.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var entry = view.Rows[i];
            var row = entry.Row;
            if (row.HasProjectId && filtered && filter.ProjectId != row.ProjectId) continue;
            // A last-known label without a verified ID cannot match a folder
            // or turn a missing association into an explicit projectless row.
            var matches = row.ProjectId is { } id && matchingProjects.Contains(id) ||
                MatchesTitleOrTask(row, entry.Name, search.Term);
            if (!row.HasProjectId)
            {
                if (matches || matchingProjects.Count > 0) complete = false;
                if (filtered) continue;
            }
            if (!matches) continue;
            if (positions.Count >= MaxSearchMatches) { complete = false; break; }
            positions.Add(i);
        }

        var activity = new Dictionary<string, (string Phase, bool Queued)>(StringComparer.Ordinal);
        if (positions.Count > 0)
        {
            try { await SearchActivityAsync(scope, view, positions, activity, ct).ConfigureAwait(false); }
            catch (ApiFault error) when (error.Code is "source_budget_exceeded" or "catalog_source_invalid")
            { complete = false; }
        }
        // The source is already in recency order. Only partition priority
        // matches once, so activity changes cannot shift a continuation.
        bool PriorityAt(int i) => activity.TryGetValue(view.Rows[i].Row.Id, out var item) &&
            (item.Phase is "running" or "waiting" || item.Queued);
        return new(view.Revision, view.Refreshing, view.TaskCoverage, complete, positions.OrderByDescending(PriorityAt).ToArray(), activity);
    }

    private async Task SearchActivityAsync(NativeReadScope scope, CatalogView view, List<int> positions,
        Dictionary<string, (string Phase, bool Queued)> activity, CancellationToken ct)
    {
        var wanted = positions.Select(i => view.Rows[i].Row.Id).ToHashSet(StringComparer.Ordinal);
        var loaded = (await LoadedAsync(scope, ct, wanted).ConfigureAwait(false)).Where(SearchVisible).ToArray();
        var live = Project(loaded, null, null).Concat(CatalogObservations().Where(row => wanted.Contains(row.Id)))
            .DistinctBy(row => row.Id, StringComparer.Ordinal).ToArray();
        foreach (var row in live) activity[row.Id] = (row.Phase, row.Queued);
        if (desktop is null) return;

        // Separate Desktop writers need a current read before they can be
        // promoted. A persisted row never supplies activity.
        using var deadline = new CancellationTokenSource(DiscoveryBudget, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        var ids = positions.Take(SearchPageSize).Select(i => view.Rows[i].Row.Id).ToArray();
        var metadata = await MetadataAsync(scope, ids, linked.Token, desktopCandidates: true).ConfigureAwait(false);
        var candidates = metadata.Where(SearchVisible).ToArray();
        var external = await ExternalActivityAsync(scope, candidates, linked.Token, includeIdleQueues: false).ConfigureAwait(false);
        foreach (var row in Project(candidates, external, null))
            if (row.Phase != "unknown" || !activity.ContainsKey(row.Id)) activity[row.Id] = (row.Phase, row.Queued);
        var discovered = await DiscoverExternalActivityAsync(scope, candidates, live.Where(HasPriority).Take(32).ToArray(), ct)
            .ConfigureAwait(false);
        foreach (var row in discovered.Rows.Where(SearchVisible))
        {
            var id = ThreadId(row);
            activity[id] = (discovered.Phases[id], activity.GetValueOrDefault(id).Queued);
        }
    }
}
