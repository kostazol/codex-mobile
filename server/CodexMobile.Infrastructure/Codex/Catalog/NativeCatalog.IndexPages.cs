using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public sealed partial class NativeCatalog
{
    private sealed record CatalogPage(CatalogView View, ThreadSummary[] Priority, ThreadSummary[] Recent, string? Next);

    private static ApiFault ExpiredCatalog() => new(409, "project_snapshot_expired",
        "This chat list has changed. Refresh the list before continuing.");

    private async Task<CatalogPage?> IndexedPageAsync(NativeReadScope scope, ThreadFilter filter, string? cursor,
        SessionThreadObservations.CatalogRead? observation)
    {
        if (!Enabled) return null;
        var view = CurrentCatalog(scope);
        var selected = filter.Projectless ? "" : filter.ProjectId;
        var offset = 0;
        var issued = clock.GetUtcNow().ToUnixTimeMilliseconds();
        string[]? excluded = null;
        if (cursor is not null)
        {
            JsonElement payload;
            try { payload = CatalogCodec.Decode(cursor); }
            catch (Exception e) when (e is FormatException or JsonException or InvalidDataException)
            { throw new ApiFault(400, "invalid_cursor", "Invalid chat list cursor."); }
            if (CatalogCodec.Text(CatalogCodec.Field(payload, "kind")) != "catalog") return null;
            if (view is null || CatalogCodec.Text(CatalogCodec.Field(payload, "revision")) != view.Revision ||
                CatalogCodec.Text(CatalogCodec.Field(payload, "folder")) != selected) throw ExpiredCatalog();
            var position = CatalogCodec.Field(payload, "offset");
            var time = CatalogCodec.Field(payload, "issued");
            var ids = CatalogCodec.Field(payload, "excluded");
            if (position.ValueKind != JsonValueKind.Number || !position.TryGetInt32(out offset) || offset <= 0 ||
                offset >= view.Rows.Length || time.ValueKind != JsonValueKind.Number || !time.TryGetInt64(out var created) ||
                created < issued - 300000 || created > issued || ids.ValueKind != JsonValueKind.Array ||
                ids.GetArrayLength() > 32 || selected is not null && ids.GetArrayLength() != 0) throw ExpiredCatalog();
            excluded = ids.EnumerateArray().Select(id => CatalogCodec.Text(id) ?? throw ExpiredCatalog()).ToArray();
            if (excluded.Any(id => !view.ById.ContainsKey(id))) throw ExpiredCatalog();
            issued = created;
        }
        if (view is null) return null;
        if (filter.ProjectId is { } project && !view.Projects.ContainsKey(project)) return null;

        var rows = selected is null ? view.Rows : view.Folders.GetValueOrDefault(selected) ?? [];
        if (view.Restored && rows.Length == 0) return null;
        if (offset > 0 && offset >= rows.Length) throw ExpiredCatalog();
        ThreadSummary[] priority = [];
        Dictionary<string, string>? loadedPhases = null;
        if (selected is null)
        {
            var observed = await LoadedAsync(scope).ConfigureAwait(false);
            var loaded = observed.Where(item => !Child(item) && view.ById.ContainsKey(ThreadId(item))).ToArray();
            if (cursor is null && !view.Refreshing && loaded.Length < observed.Length)
                RequestMissingActive(scope, view, observed);
            priority = await LivePriorityAsync(scope, view, loaded).ConfigureAwait(false);
            // An idle loaded chat can also be recent. Its exact read is valid
            // for this page only. Desktop activity has its own refresh path.
            if (desktop is null && observations is SessionThreadObservations)
                loadedPhases = loaded.ToDictionary(ThreadId, SessionThreadObservations.Phase, StringComparer.Ordinal);
        }
        excluded ??= priority.Select(row => row.Id).ToArray();
        // Pin exclusions from the first page even as running chats change.
        var candidates = new List<ThreadSummary>(10);
        while (offset < rows.Length && candidates.Count < 10)
        {
            var row = rows[offset++].Row;
            if (!excluded.Contains(row.Id, StringComparer.Ordinal)) candidates.Add(row);
        }
        while (offset < rows.Length && excluded.Contains(rows[offset].Row.Id, StringComparer.Ordinal)) offset++;
        var next = offset == rows.Length ? null : CatalogCodec.Encode(new
        {
            kind = "catalog", revision = view.Revision, folder = selected, offset, excluded, issued
        });
        var recent = await RefreshFilteredAsync(scope, candidates.ToArray(), observation, loadedPhases).ConfigureAwait(false);
        if (selected is null)
            priority = priority.Concat(recent.Where(HasPriority)).DistinctBy(t => t.Id)
                .OrderByDescending(t => t.UpdatedAt).Take(32).ToArray();
        return new(view, priority, recent, next);
    }

    private async Task<ThreadSummary[]> LivePriorityAsync(NativeReadScope scope, CatalogView view, JsonElement[] loaded)
    {
        await RefreshObservationsAsync(scope, loaded).ConfigureAwait(false);
        var external = await ExternalActivityAsync(scope, loaded).ConfigureAwait(false);
        var priority = Priority(loaded, external);
        if (desktop is not null)
        {
            var seeds = loaded.Length > 0 ? loaded : await MetadataAsync(scope,
                view.Rows.Take(3).Select(t => t.Row.Id).ToArray(), lifetime.Token, desktopCandidates: true).ConfigureAwait(false);
            var discovered = await DiscoverExternalActivityAsync(scope, seeds, priority).ConfigureAwait(false);
            foreach (var row in discovered.Rows) external.Phases[ThreadId(row)] = discovered.Phases[ThreadId(row)];
            priority = Priority(loaded.Concat(discovered.Rows).DistinctBy(ThreadId).ToArray(), external);
        }
        return priority.Where(row => view.ById.ContainsKey(row.Id)).Select(row =>
            view.ById[row.Id].Row with { Phase = row.Phase, Queued = row.Queued }).ToArray();
    }
}
