using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Persistence;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public sealed partial class NativeProjectIndex
{
    internal string? CurrentProfile => Volatile.Read(ref profile);
    internal async Task<CachedThread[]> RestoreHeadAsync(NativeReadScope scope, CancellationToken ct)
    {
        var key = Prepare(scope);
        await LoadAsync(scope, ct).ConfigureAwait(false);
        lock (gate)
        {
            if (!Current(key)) throw ApiFault.SourceChanged();
            return profile is null ? [] : savedThreads.Take(24).ToArray();
        }
    }
    internal sealed record ThreadBindings(string Profile, long Revision, IReadOnlyDictionary<string, string> Projects,
        ThreadSummary[] Rows, bool Complete);

    // Disk rows are hints, never evidence of current account visibility or membership.
    // Bind only rows returned by the account-scoped metadata read, including explicit nulls.
    internal async Task<ThreadBindings> BindThreadsAsync(NativeReadScope scope, CachedThread[] input, ThreadSummary[] rows,
        string[] seeds, bool full, long expectedFence, CancellationToken ct)
    {
        var key = Prepare(scope);
        if (key.Fence != expectedFence) throw ApiFault.SourceChanged();
        var catalog = await LoadAsync(scope, ct).ConfigureAwait(false);
        if (!catalog.HasPersistedAssignments || catalog.IdentityConflict || catalog.Membership is not { } source)
            throw Unavailable(); // The legacy Desktop-only directory keeps its native path.
        string identity;
        HashSet<string> missing;
        lock (gate)
        {
            if (!Current(key)) throw ApiFault.SourceChanged();
            identity = profile ?? throw Unavailable();
            missing = input.Where(t => NeedsHistory(source, t.Id, t.NativeProjectId))
                .Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        }
        var history = projectAssignments is not null && missing.Count > 0
            ? await DesktopHistoryAsync(scope, seeds, ct, wanted: full ? null : missing).ConfigureAwait(false) : null;
        context.Check(scope);
        lock (gate)
        {
            if (!Current(key) || identity != profile || !ReferenceEquals(this.catalog, catalog)) throw ApiFault.SourceChanged();
            if (!full && desktopMembership is { History: { } latest } snapshot && Fresh(snapshot.At, 60)) history = latest;
            var complete = true;
            for (var i = 0; i < input.Length; i++)
            {
                var t = input[i];
                var resolved = Resolve(source, t.Id, t.NativeProjectId, t.NativeNone, history, true);
                if (resolved.Known)
                    rows[i] = rows[i] with { ProjectId = resolved.Id, Project = resolved.Id is null ? null : source.Names[resolved.Id] };
                else
                {
                    if (resolved.Label is not null) rows[i] = rows[i] with { Project = resolved.Label };
                    if (resolved.Incomplete || missing.Contains(t.Id) && projectAssignments is not null &&
                        history?.Complete != true) complete = false;
                }
            }
            return new(identity, key.Fence, source.Names, rows, complete);
        }
    }

    internal void SaveThreads(NativeReadScope scope, ThreadBindings bindings, CachedThread[] rows, bool full, string[] absent)
    {
        var key = Prepare(scope);
        lock (gate)
        {
            if (!Current(key) || key.Fence != bindings.Revision || profile != bindings.Profile) throw ApiFault.SourceChanged();
            if (full)
            {
                // Only exhaustion with a valid cursor chain establishes absence. No deletion
                // can be inferred from an interrupted scan or the first page of a folder.
                var ids = rows.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
                absent = known.Keys.Concat(savedThreads.Select(t => t.Id)).Where(id => !ids.Contains(id))
                    .Distinct(StringComparer.Ordinal).ToArray();
                reconcile.Clear();
            }
            foreach (var id in absent) Forget(id);
            if (full || !savedThreads.SequenceEqual(rows)) writer?.ReplaceThreads(bindings.Profile, rows);
            savedThreads = rows;
        }
    }

    internal void RemoveSavedThread(NativeReadScope scope, string id)
    {
        lock (gate)
        {
            if (scope.Version != sourceVersion || profile is null) return;
            writer?.RemoveThread(profile, id);
            savedThreads = savedThreads.Where(t => t.Id != id).ToArray();
        }
    }
}
