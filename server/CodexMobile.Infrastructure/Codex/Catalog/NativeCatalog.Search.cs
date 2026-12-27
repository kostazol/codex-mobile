using System.Globalization;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Observation;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public sealed partial class NativeCatalog
{
    private const int SearchPageSize = 10;
    private const int NativeSearchPageSize = 100;
    private const int NativePagesPerRequest = 3;
    private const int NativePagesPerSearch = 2048;
    private const int MaxSearchMatches = 50000;
    private static readonly TimeSpan SearchLifetime = TimeSpan.FromMinutes(5);
    private readonly Dictionary<Guid, ThreadSearch> searches = [];
    private readonly HashSet<Task> searchWorkers = [];

    private sealed record SearchMatch(ThreadSummary Row, bool Priority);

    private sealed class ThreadSearch(string device, ThreadFilter filter, string term, long barrier)
    {
        public long Barrier { get; } = barrier;
        public Guid Id { get; } = Guid.NewGuid();
        public string Device { get; } = device;
        public ThreadFilter Filter { get; } = filter;
        public string Term { get; } = term;
        public SemaphoreSlim Access { get; } = new(1, 1);
        public long At { get; set; }
        public int Step { get; set; }
        public ThreadPage? Previous { get; set; }
        public IndexedSearch? Index { get; set; }
        public SearchState State { get; set; } = new(null, true, true, null, null, []);
        public HashSet<string> NativeCursors { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Seen { get; } = new(StringComparer.Ordinal);
        public string[] Seeds { get; set; } = [];
    }

    private sealed record SearchState(string? Cursor, bool HasMore, bool Complete, string? ProjectRevision, string? DesktopRevision,
        SearchMatch[] Buffered);

    public Task<ThreadPage> SearchThreadsAsync(string expectedEpoch, string deviceId, string? cursor, ThreadFilter filter,
        string query, CancellationToken ct)
    {
        var term = CatalogCodec.Lower(CatalogCodec.Trim(query));
        if (term.Length == 0) return ThreadsAsync(expectedEpoch, cursor, filter, ct);
        var scope = context.Capture(expectedEpoch);
        var selected = Prepare(scope);
        lock (gate)
        {
            if (!Current(scope, selected)) throw ApiFault.SourceChanged();
            if (searchWorkers.Count >= 4) throw new ApiFault(503, "source_busy", "Too many chat catalog searches are pending.", true);
            foreach (var (id, expired) in searches.ToArray())
                if (clock.GetElapsedTime(expired.At) >= SearchLifetime) searches.Remove(id);
            ThreadSearch search;
            var step = 0;
            if (cursor is null) search = new(deviceId, filter, term, Interlocked.Read(ref catalogBarrier));
            else
            {
                var (id, offset) = DecodeSearchCursor(cursor);
                if (!searches.TryGetValue(id, out search!) || search.Device != deviceId || search.Filter != filter || search.Term != term)
                    throw ExpiredSearch();
                step = offset;
            }
            var task = Task.Run(() => ReadSearchAsync(scope, selected, search, step, ct));
            searchWorkers.Add(task);
            _ = task.ContinueWith(done =>
            {
                _ = done.Exception;
                lock (gate) searchWorkers.Remove(done);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }

    private async Task<ThreadPage> ReadSearchAsync(NativeReadScope scope, long selected, ThreadSearch search, int step, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, ct);
        await search.Access.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            if (step > 0) EnsureSearchCurrent(scope, selected, search, step);
            if (step == search.Step - 1 && search.Previous is { } previous)
            {
                await context.RequireAsync(scope, linked.Token).ConfigureAwait(false);
                EnsureSearchCurrent(scope, selected, search, step);
                return Copy(previous);
            }

            var state = search.State;
            var cursors = new HashSet<string>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var buffered = new List<SearchMatch>(state.Buffered);
            var seeds = search.Seeds;
            // A continuation stays on its original source, even if the first
            // catalog synchronization finished while a native search was open.
            var index = search.Index;
            var view = step == 0 ? CurrentCatalog(scope) : index is null ? null : RequireSearchView(scope, index);
            if (view?.Restored == true) view = null; // A restart head has no full search coverage.
            if (view is not null)
            {
                index ??= await MatchCatalogAsync(scope, view, search, linked.Token).ConfigureAwait(false);
                foreach (var position in index.Positions.Skip(index.Offset).Take(SearchPageSize))
                {
                    var row = view.Rows[position].Row;
                    if (index.Activity.TryGetValue(row.Id, out var live)) row = row with { Phase = live.Phase, Queued = live.Queued };
                    buffered.Add(new(row, HasPriority(row)));
                }
                state = state with { HasMore = index.Offset + buffered.Count < index.Positions.Length, Complete = index.Complete };
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(9), clock);
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, timeout.Token);
            // Return verified hits immediately. Only empty batches need to scan ahead.
            for (var batch = 0; index is null && state.HasMore && buffered.Count == 0 && batch < NativePagesPerRequest; batch++)
            {
                try
                {
                    var first = step == 0 && batch == 0;
                    var membershipRevision = projects.CaptureRevision(scope);
                    var (native, next) = await NativeSearchPageAsync(scope, state.Cursor, budget.Token).ConfigureAwait(false);
                    var loaded = first ? await LoadedAsync(scope, budget.Token).ConfigureAwait(false) : [];
                    var validLoaded = loaded.Where(SearchVisible).ToArray();
                    var loadedPhases = validLoaded.ToDictionary(ThreadId, SessionThreadObservations.Phase, StringComparer.Ordinal);
                    var loadedPriority = Project(validLoaded, null, loadedPhases).Where(HasPriority).Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
                    var additions = validLoaded.Where(row => loadedPriority.Contains(ThreadId(row))).ToArray();
                    if (settings is not null && additions.Length != 0)
                        additions = await ConfirmSearchAdditionsAsync(scope, native, additions, budget.Token).ConfigureAwait(false);
                    native = native.Concat(additions).DistinctBy(ThreadId, StringComparer.Ordinal).ToArray();
                    var external = first ? await ExternalActivityAsync(scope, native, budget.Token, includeIdleQueues: false).ConfigureAwait(false) : null;
                    if (first)
                    {
                        var discovered = await DiscoverExternalActivityAsync(scope, native, Project(native, external, loadedPhases)
                            .Where(HasPriority).Take(32).ToArray(), budget.Token).ConfigureAwait(false);
                        var discoveredRows = discovered.Rows.Where(SearchVisible).ToArray();
                        if (settings is not null && discoveredRows.Length != 0)
                            discoveredRows = await ConfirmSearchAdditionsAsync(scope, native, discoveredRows, budget.Token).ConfigureAwait(false);
                        foreach (var row in discoveredRows) external!.Phases[ThreadId(row)] = discovered.Phases[ThreadId(row)];
                        native = native.Concat(discoveredRows).DistinctBy(ThreadId, StringComparer.Ordinal).ToArray();
                    }
                    var nextSeeds = seeds.Concat(native.Where(Interactive).Select(ThreadId)).Distinct(StringComparer.Ordinal).Take(3).ToArray();
                    var rows = Project(native, external, loadedPhases);
                    var (decorated, taskCoverage) = Scheduler is null ? (rows, true)
                        : await Scheduler.DecorateForSearchAsync(scope.Epoch, rows, budget.Token).ConfigureAwait(false);
                    var names = native.ToDictionary(ThreadId, row => CatalogCodec.Text(CatalogCodec.Field(row, "name")), StringComparer.Ordinal);
                    bool Matches(ThreadSummary row) => MatchesSearch(row, names[row.Id], search.Term);
                    var membership = await projects.SearchMembershipAsync(scope, search.Filter, decorated, native, nextSeeds,
                        membershipRevision, search.Term, Matches, budget.Token).ConfigureAwait(false);
                    if (ChangedRevision(state.ProjectRevision, membership.Revision) || ChangedRevision(state.DesktopRevision, membership.DesktopRevision) ||
                        membership.Revision is null && (search.Filter.ProjectId is not null || search.Filter.Projectless))
                    {
                        state = state with { HasMore = false, Complete = false };
                        break;
                    }
                    var matches = membership.Rows.Where(Matches);
                    if (first) matches = matches.OrderByDescending(HasPriority);
                    foreach (var row in matches)
                        if (!search.Seen.Contains(row.Id) && seen.Add(row.Id)) buffered.Add(new(row, first && HasPriority(row)));

                    seeds = nextSeeds;
                    var complete = state.Complete && membership.Complete && taskCoverage;
                    var hasMore = next is not null;
                    if (next is not null)
                    {
                        var fingerprint = CatalogCodec.Revision(next);
                        if (search.NativeCursors.Count + cursors.Count >= NativePagesPerSearch ||
                            search.Seen.Count + seen.Count > MaxSearchMatches ||
                            search.NativeCursors.Contains(fingerprint) || !cursors.Add(fingerprint))
                        { hasMore = false; complete = false; }
                    }
                    state = new(next, hasMore, complete, state.ProjectRevision ?? membership.Revision,
                        state.DesktopRevision ?? membership.DesktopRevision, []);
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested && !linked.IsCancellationRequested)
                {
                    if (cursors.Count == 0 && buffered.Count == 0)
                        { throw new ApiFault(503, "thread_search_incomplete", "The chat search could not read a source page in time. Retry the search.", true); }
                    break;
                }
                catch (ApiFault error) when (error.Code is "thread_search_incomplete" or "source_budget_exceeded" or "catalog_source_invalid")
                {
                    state = state with { HasMore = false, Complete = false };
                    break;
                }
            }

            var results = SearchResults(buffered);
            var remaining = buffered.Skip(results.Length).ToArray();
            var nextCursor = state.HasMore || remaining.Length != 0 ? SearchCursor(search.Id, step + 1) : null;
            var coverage = nextCursor is not null ? "partial" : state.Complete ? "complete" : "incomplete";
            var priority = results.Where(match => step == 0 && match.Priority).Select(match => match.Row).ToArray();
            var recent = results.Where(match => step != 0 || !match.Priority).Select(match => match.Row).ToArray();
            var revision = CatalogCodec.Revision(new
            {
                scope.Epoch, scope.Version, selected, search.Device, search.Filter, search.Term, step, nextCursor, coverage,
                state.ProjectRevision, state.DesktopRevision, priority = priority.Select(CatalogCodec.Row), recent = recent.Select(CatalogCodec.Row)
            });
            var catalogState = view is null ? null : view.Refreshing ? "refreshing" : "current";
            if (view is not null) revision = CatalogCodec.Revision(new { revision, catalog = view.Revision, catalogState });
            var page = new ThreadPage(1, priority, recent, nextCursor, "observed", revision, clock.GetUtcNow().ToUnixTimeMilliseconds())
                { SearchCoverage = coverage, CatalogState = catalogState };
            await context.RequireAsync(scope, linked.Token).ConfigureAwait(false);
            linked.Token.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (!Current(scope, selected)) throw ApiFault.SourceChanged();
                if (search.Barrier != Interlocked.Read(ref catalogBarrier)) throw ExpiredSearch();
                if (step > 0) EnsureSearchCurrent(scope, selected, search, step);
                else if (index is not null && !index.Current(CurrentCatalog(scope))) throw ApiFault.SourceChanged();
                if (step == 0 && nextCursor is not null)
                {
                    if (searches.Count >= 12) searches.Remove(searches.MinBy(pair => pair.Value.At).Key);
                    searches.Add(search.Id, search);
                }
                search.At = clock.GetTimestamp();
                search.Step = step + 1;
                search.State = state with { Buffered = index is null ? remaining : [] };
                if (index is not null) search.Index = index with { Offset = index.Offset + results.Length };
                search.Previous = page;
                search.Seen.UnionWith(seen);
                search.NativeCursors.UnionWith(cursors);
                search.Seeds = seeds;
            }
            return Copy(page);
        }
        finally { search.Access.Release(); }
    }

    private void EnsureSearchCurrent(NativeReadScope scope, long selected, ThreadSearch search, int step)
    {
        lock (gate)
        {
            if (!Current(scope, selected)) throw ApiFault.SourceChanged();
            if (!searches.ContainsKey(search.Id) || step != search.Step && step != search.Step - 1 ||
                step == search.Step && search.Previous?.NextCursor is null) throw ExpiredSearch();
            if (search.Barrier != Interlocked.Read(ref catalogBarrier)) throw ExpiredSearch();
            if (search.Index is { } index) RequireSearchView(scope, index);
        }
    }

    private async Task<JsonElement[]> ConfirmSearchAdditionsAsync(NativeReadScope scope, JsonElement[] listed,
        JsonElement[] additions, CancellationToken ct)
    {
        // Loaded and Desktop activity establish phase only. Before a cold search
        // admits another row, require the same native listing as the feed.
        var visible = listed.Select(ThreadId).ToHashSet(StringComparer.Ordinal);
        var missing = additions.Select(ThreadId).Where(id => !visible.Contains(id)).Distinct(StringComparer.Ordinal).ToArray();
        if (missing.Length == 0) return additions;
        visible.UnionWith(await ConfirmVisibleAsync(scope, missing, ct).ConfigureAwait(false));
        return additions.Where(row => visible.Contains(ThreadId(row))).ToArray();
    }

    private async Task<(JsonElement[] Rows, string? Next)> NativeSearchPageAsync(NativeReadScope scope, string? cursor, CancellationToken ct)
    {
        var input = new Dictionary<string, object?>
        {
            ["limit"] = NativeSearchPageSize, ["sortKey"] = "updated_at", ["sortDirection"] = "desc",
            // The default interactive source set uses the fast indexed path.
            // Explicit sourceKinds makes App Server 0.180 scan the same catalog much more slowly.
            ["useStateDbOnly"] = true, ["archived"] = false, ["currentAccountOnly"] = scope.LimitCatalogToCurrentAccount
        };
        if (cursor is not null) input["cursor"] = cursor;
        var page = await context.ReadAsync(scope, "thread/list", input, ct).ConfigureAwait(false);
        var rows = CatalogCodec.Field(page, "data");
        var next = CatalogCodec.Field(page, "nextCursor");
        if (CatalogCodec.Bytes(page) > 4 * 1024 * 1024 || rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > NativeSearchPageSize ||
            next.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) && CatalogCodec.Text(next) is not { Length: > 0 and <= 4096 })
            throw new ApiFault(502, "thread_search_incomplete", "Codex supplied an unavailable search page.");
        return (rows.EnumerateArray().Where(SearchVisible).ToArray(), CatalogCodec.Text(next));
    }

    private static bool SearchVisible(JsonElement row) => !Child(row) && !UsageProjection.Truthy(CatalogCodec.Field(row, "archived")) &&
        !UsageProjection.Truthy(CatalogCodec.Field(row, "ephemeral")) &&
        (CatalogCodec.Field(row, "source").ValueKind == JsonValueKind.Undefined || Interactive(row));

    private static string ThreadId(JsonElement row) => CatalogCodec.Thread(row).Id;
    private static bool ChangedRevision(string? previous, string? current) => previous is not null && current is not null && current != previous;
    private static bool HasPriority(ThreadSummary row) => row.Phase is "running" or "waiting" || row.Queued;
    private static bool MatchesSearch(ThreadSummary row, string? name, string term) =>
        MatchesTitleOrTask(row, name, term) || row.Project is { } project && CatalogCodec.Lower(project).Contains(term, StringComparison.Ordinal);
    private static bool MatchesTitleOrTask(ThreadSummary row, string? name, string term)
    {
        return Match(string.IsNullOrEmpty(name) ? row.Title : name) ||
            (row.Additional?.TryGetValue("automationName", out var automation) == true && Match(CatalogCodec.Text(automation)));
        bool Match(string? text) => text is not null && CatalogCodec.Lower(text).Contains(term, StringComparison.Ordinal);
    }

    private static SearchMatch[] SearchResults(List<SearchMatch> matches)
    {
        var result = new List<SearchMatch>(SearchPageSize);
        var bytes = 0;
        foreach (var match in matches.Take(SearchPageSize))
        {
            bytes += JsonSerializer.SerializeToUtf8Bytes(match.Row, ApiJson.Wire).Length + 1;
            if (bytes > 60 * 1024)
            {
                if (result.Count == 0) throw new ApiFault(502, "thread_search_incomplete", "A chat result exceeded its response budget.");
                break;
            }
            result.Add(match);
        }
        return result.ToArray();
    }

    private static string SearchCursor(Guid id, int step) => FormattableString.Invariant($"search.{id:N}.{step}");
    private static (Guid Id, int Step) DecodeSearchCursor(string cursor)
    {
        var pieces = cursor.Split('.');
        if (pieces.Length != 3 || pieces[0] != "search" || !Guid.TryParseExact(pieces[1], "N", out var id) ||
            !int.TryParse(pieces[2], NumberStyles.None, CultureInfo.InvariantCulture, out var step) || step < 1)
            throw new ApiFault(400, "invalid_cursor", "Invalid chat search cursor.");
        return (id, step);
    }

    private static ApiFault ExpiredSearch() => new(409, "thread_search_expired", "This search page expired. Start the chat search again.", true);
}
