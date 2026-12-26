using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Observation;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public sealed partial class NativeProjectIndex
{
    private bool Due(string id)
    {
        if (Verified(id)) return false;
        if (!attempted.TryGetValue(id, out var retry)) return true;
        return !Fresh(retry.At, retry.Failures switch { 1 => 5, 2 => 15, 3 => 30, 4 => 60, _ => 300 });
    }

    private async Task RefreshVisibleAsync(NativeReadScope scope, CatalogMembership source, Key key, ThreadSummary[] rows,
        Dictionary<string, string?> nativeIds, JsonElement[]? native, CancellationToken ct, bool background)
    {
        if (projectAssignments is null) return;
        var demand = HasDemand?.Invoke() ?? true;
        var seeds = DesktopSeeds(native);
        if (seeds.Length == 0) return;
        var interactive = (native ?? []).Where(NativeCatalog.Interactive).Select(entry =>
            CatalogCodec.Text(CatalogCodec.Field(entry, "id"))).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var candidates = rows.Where(row => interactive.Contains(row.Id) && NeedsDesktopAssignment(source, row.Id, nativeIds.GetValueOrDefault(row.Id)))
            .OrderByDescending(row => row.UpdatedAt).Select(row => row.Id).Distinct(StringComparer.Ordinal).ToArray();
        if (candidates.Length == 0) return;
        Task<bool> task;
        bool cold;
        lock (gate)
        {
            if (!Current(key)) throw ApiFault.SourceChanged();
            if (!demand && (attempted.Count != 0 || confirmed.Count != 0)) return;
            var wanted = candidates.Where(Due).ToHashSet(StringComparer.Ordinal);
            if (wanted.Count == 0) return;
            cold = wanted.Any(id => !known.ContainsKey(id));
            // An existing full read can answer the visible subset without more IPC.
            if (desktopMembership is { History: { } history } snapshot && Fresh(snapshot.At, 15))
            {
                foreach (var id in wanted) Resolve(source, id, null, false, history, true);
                return;
            }
            var rev = evidenceVersion;
            task = visiblePending ??= Start(() => ReadVisibleAsync(scope, key, source, seeds, wanted, candidates, rev));
        }
        // Never block a warm list on Desktop. A cold read may use the first page within a short budget.
        if (cold && !background)
        {
            try { await task.WaitAsync(TimeSpan.FromMilliseconds(1800), ct).ConfigureAwait(false); }
            catch (TimeoutException) { }
        }
        context.Check(scope);
    }

    private async Task<bool> ReadVisibleAsync(NativeReadScope scope, Key key, CatalogMembership source, string[] seeds,
        HashSet<string> wanted, string[] candidates, long revision)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        DesktopProjectSnapshot? result = null;
        var changed = false;
        var moved = new List<string>();
        try
        {
            foreach (var seed in seeds)
            {
                try
                {
                    var turn = await NativeThreadReads.LatestCatalogTurnAsync(context, scope, seed, deadline.Token).ConfigureAwait(false);
                    if (turn is null) continue;
                    result = await projectAssignments!.ProjectHistoryForAsync(seed, turn, wanted, 2, deadline.Token).ConfigureAwait(false);
                    break;
                }
                catch (ApiFault error) when (DesktopMembershipUnavailable(error)) { context.Check(scope); }
            }
            if (result is null || !result.Complete)
            {
                // New misses take precedence over a recheck of previously confirmed rows.
                var missing = candidates.Where(id => result is null || wanted.Contains(id) && !result.Assignments.ContainsKey(id) &&
                    !result.Projectless.Contains(id) && !result.Unknown.Contains(id)).OrderByDescending(wanted.Contains).Take(3);
                var exact = await Task.WhenAll(missing.Select(async id =>
                    (Id: id, Value: await DesktopAssignmentAsync(scope, id, deadline.Token).ConfigureAwait(false)))).ConfigureAwait(false);
                var assigned = new Dictionary<string, string>(result?.Assignments ?? NoDesktopAssignments, StringComparer.Ordinal);
                var projectless = result?.Projectless.ToHashSet(StringComparer.Ordinal) ?? [];
                foreach (var (id, value) in exact)
                    if (value?.ProjectId is { } project) assigned[id] = project;
                    else if (value is not null) projectless.Add(id);
                result = new(result?.Projects ?? [], assigned)
                {
                    Projectless = projectless, Unknown = result?.Unknown ?? new HashSet<string>(), Complete = false
                };
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        finally
        {
            lock (gate)
            {
                if (Current(key))
                {
                    visiblePending = null;
                    if (revision == evidenceVersion && ReferenceEquals(catalog?.Membership, source))
                    {
                        desktopMembership = result?.Complete == true ? new(result, clock.GetTimestamp())
                            : result is null || result.Assignments.Count == 0 && result.Projectless.Count == 0
                                ? new(null, clock.GetTimestamp()) : null;
                        foreach (var id in candidates)
                        {
                            var previous = known.GetValueOrDefault(id);
                            var wasVerified = Verified(id);
                            var current = Resolve(source, id, null, false, result, true);
                            if (!current.Known && wanted.Contains(id))
                            {
                                if (attempted.Count >= 1000) attempted.Remove(attempted.Keys.First());
                                attempted[id] = (clock.GetTimestamp(), Math.Min(5, attempted.GetValueOrDefault(id).Failures + 1));
                            }
                            if (current.Known && (previous is null || previous.ProjectId != current.Id)) moved.Add(id);
                            changed |= wasVerified != current.Known || previous?.ProjectId != known.GetValueOrDefault(id)?.ProjectId;
                        }
                    }
                }
            }
            if (moved.Count != 0) OnMoved?.Invoke(scope, moved);
            if (changed) OnRefreshed?.Invoke();
        }
        return changed;
    }

    internal Action? OnRefreshed { get; init; }
    internal Action<NativeReadScope, List<string>>? OnMoved { get; init; }
    internal Func<bool>? HasDemand { get; init; }
}
