using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Persistence;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public sealed partial class NativeProjectIndex
{
    // Only the active, verified source has a RAM view. Disk rows never grant write authority.
    private readonly ProjectCacheWriter? writer = cacheSettings is null ? null : new(cacheSettings, clock);
    private readonly Dictionary<string, CachedMembership> known = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> confirmed = new(StringComparer.Ordinal);
    private string? profile;
    private CachedProject[] directory = [];
    private CachedThread[] savedThreads = [];
    private long maintainedAt;
    private long metadataGeneration;
    private long evidenceVersion;
    private readonly HashSet<string> reconcile = new(StringComparer.Ordinal);
    private readonly HashSet<string> pendingRemoval = new(StringComparer.Ordinal);
    private Task<bool>? visiblePending;
    private readonly Dictionary<string, (long At, int Failures)> attempted = new(StringComparer.Ordinal);
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    internal bool NeedsRefresh(string id)
    {
        lock (gate) return Due(id);
    }

    private bool NeedsHistory(Key key, CatalogMembership source, IEnumerable<(string Id, string? Native)> rows)
    {
        lock (gate)
        {
            if (!Current(key)) throw ApiFault.SourceChanged();
            return rows.Any(row => NeedsHistory(source, row.Id, row.Native));
        }
    }

    private bool NeedsHistory(CatalogMembership source, string id, string? native) =>
        NeedsDesktopAssignment(source, id, native) && (!Verified(id) || known.GetValueOrDefault(id)?.Source != "desktop");

    internal void Maintain()
    {
        lock (gate)
        {
            if (profile is null || Now - maintainedAt < 86400000) return;
            maintainedAt = Now;
            foreach (var row in known.Values.Where(row => maintainedAt - row.SeenAt >= 90L * 86400000).ToArray())
                Forget(row.ThreadId);
            writer?.Queue(profile);
        }
    }

    internal string[] ReconcileBatch(NativeReadScope scope)
    {
        lock (gate) return scope.Version == sourceVersion ? reconcile.Take(100).ToArray() : [];
    }

    internal void Reconciled(NativeReadScope scope, long revision, string[] ids, HashSet<string> absent)
    {
        lock (gate)
        {
            if (scope.Version != sourceVersion || revision != Volatile.Read(ref fence)) return;
            foreach (var id in ids)
            {
                reconcile.Remove(id);
                if (!absent.Contains(id) && profile is not null && known.TryGetValue(id, out var row) && Now - row.SeenAt >= 86400000)
                {
                    known[id] = row with { SeenAt = Now };
                    writer?.Queue(profile, row: known[id]);
                }
            }
        }
    }

    internal bool DropAbsent(NativeReadScope scope, long revision, HashSet<string> ids)
    {
        var key = Prepare(scope);
        if (key.Fence != revision) throw ApiFault.SourceChanged();
        lock (gate)
        {
            if (!Current(key)) throw ApiFault.SourceChanged();
            if (!ids.Any(known.ContainsKey))
            {
                if (profile is null) foreach (var id in ids) Forget(id);
                return false;
            }
            Clear();
            foreach (var id in ids) Forget(id);
            return true;
        }
    }

    private void ResetCache()
    {
        profile = null; directory = []; savedThreads = []; known.Clear(); confirmed.Clear(); attempted.Clear(); reconcile.Clear();
        desktopMembership = null; desktopMembershipPending = null; visiblePending = null; maintainedAt = 0;
        evidenceVersion++;
    }

    private void BindCache(NativeReadScope scope, Key key, JsonElement saved, Catalog value)
    {
        string? identity = null;
        if (value.Membership is not null && !value.IdentityConflict && DesktopProjectIdentity.TryAliasOwner(saved, scope, out var owner))
        {
            var home = Path.TrimEndingDirectorySeparator(state.ProfileHome);
            if (OperatingSystem.IsWindows()) home = home.Replace('\\', '/').ToLowerInvariant();
            identity = NativeReadJson.Hash(new { host = cacheSettings?.Identity(), home, scope.Epoch, scope.AccountId,
                mode = cacheSettings?.Mode, scope.VerifiedLocalCodexLb, owner, value.HasPersistedAssignments });
        }
        bool restore;
        lock (gate) { if (!Current(key)) throw ApiFault.SourceChanged(); restore = identity != profile; }
        var disk = restore && identity is not null ? writer?.Load(identity) : null;
        var now = Now;
        var aliases = value.Membership?.LegacyIds.Where(pair => pair.Key != pair.Value && CatalogCodec.Identifier(pair.Key))
            .GroupBy(pair => pair.Value).Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().Key);
        var projects = value.Projects.Select(p => new CachedProject(p.Id, p.Name, aliases?.GetValueOrDefault(p.Id), now)).ToArray();
        context.Check(scope);
        lock (gate)
        {
            if (!Current(key)) throw ApiFault.SourceChanged();
            if (restore || identity is null)
            {
                // A profile may gain or lose its assignments table without an account epoch change.
                // Reject outstanding reads taken before the transition, including full Desktop scans.
                if (restore && (profile is not null || catalog is not null)) Clear();
                ResetCache(); profile = identity;
                if (disk is not null)
                {
                    directory = disk.Projects;
                    savedThreads = disk.Threads;
                    foreach (var row in disk.Assignments) { known[row.ThreadId] = row; reconcile.Add(row.ThreadId); }
                }
            }
            if (identity is not null && value.Membership is { } source)
            {
                foreach (var id in pendingRemoval) Forget(id);
                pendingRemoval.Clear();
                var oldAliases = directory.ToDictionary(row => row.Id, row => row.Alias, StringComparer.Ordinal);
                foreach (var (id, row) in known.ToArray())
                {
                    if (row.ProjectId is { } project && (!source.Names.ContainsKey(project) ||
                            oldAliases.GetValueOrDefault(project) != aliases?.GetValueOrDefault(project)) ||
                        source.Assigned.Contains(id) && !source.Assignments.ContainsKey(id) ||
                        source.Projectless.Contains(id) && row.ProjectId is not null ||
                        source.Assignments.TryGetValue(id, out var savedId) && row.ProjectId != savedId)
                        Forget(id);
                }
                if (!directory.Select(p => (p.Id, p.Name, p.Alias)).SequenceEqual(projects.Select(p => (p.Id, p.Name, p.Alias))) ||
                    now - maintainedAt >= TimeSpan.FromDays(1).TotalMilliseconds)
                {
                    directory = projects; maintainedAt = now;
                    writer?.Queue(identity, projects);
                }
            }
            catalog = value;
        }
    }

    private void Forget(string id)
    {
        reconcile.Remove(id);
        if (profile is null && pendingRemoval.Count < 10000) pendingRemoval.Add(id);
        confirmed.Remove(id); attempted.Remove(id);
        if (known.Remove(id) && profile is not null) writer?.Queue(profile, remove: id);
    }

    internal void ForgetThread(NativeReadScope scope, string id)
    {
        var key = Prepare(scope);
        lock (gate)
        {
            if (!Current(key)) throw ApiFault.SourceChanged();
            Clear(); Forget(id);
        }
    }

    internal void InvalidateMetadata(NativeReadScope scope)
    {
        var key = Prepare(scope);
        lock (gate)
        {
            if (!Current(key)) throw ApiFault.SourceChanged();
            metadataGeneration++; metadata = null; metadataPending = null; metadataFailure = null;
            // Existing continuations retain their pinned membership until expiry. Source,
            // membership and archive invalidations still discard affected snapshots.
        }
    }

    internal void Changed(NativeReadScope scope, HashSet<string> ids, HashSet<string> reverted, HashSet<string> deletedProjects, bool lost)
    {
        var key = Prepare(scope);
        lock (gate)
        {
            if (!Current(key)) throw ApiFault.SourceChanged();
            Clear();
            if (lost) { foreach (var id in known.Keys.ToArray()) Forget(id); }
            foreach (var id in ids) Forget(id);
            foreach (var id in reverted) { confirmed.Remove(id); attempted.Remove(id); }
            if (deletedProjects.Count > 0)
                foreach (var (id, row) in known.ToArray())
                    if (row.ProjectId is { } project && deletedProjects.Contains(project)) Forget(id);
        }
    }

    private void Remember(string id, string? project, string source)
    {
        if (profile is null) return;
        var now = Now;
        confirmed[id] = clock.GetTimestamp(); attempted.Remove(id);
        if (known.TryGetValue(id, out var previous) && previous.ProjectId == project && previous.Source == source &&
            now - previous.VerifiedAt is >= 0 and < 60000) return;
        if (known.Count >= 10000 && !known.ContainsKey(id))
            foreach (var old in known.Values.OrderBy(r => r.SeenAt).Take(100).ToArray()) Forget(old.ThreadId);
        known[id] = new(id, project, source, now, now);
        writer?.Queue(profile, row: known[id]);
    }

    private bool Verified(string id) => confirmed.TryGetValue(id, out var at) && Fresh(at, 60);

    // Known null is an explicit negative. Unknown emits no projectId even when a last-good label is available.
    private readonly record struct Resolution(bool Known, string? Id, string? Label = null, bool Incomplete = false);

    private Resolution Resolve(CatalogMembership source, string id, string? native, bool nativeNone,
        DesktopProjectSnapshot? history, bool persist, bool allowNativeNone = true)
    {
        var direct = ProjectId(source, id, native, NoDesktopAssignments);
        if (direct is not null || source.Projectless.Contains(id))
        {
            if (persist) Remember(id, direct, source.Projectless.Contains(id) || source.Assignments.ContainsKey(id) ? "profile" : "native");
            return new(true, direct);
        }
        if (source.Assigned.Contains(id) || native is not null || history?.Unknown.Contains(id) == true)
        {
            if (persist) Forget(id);
            return default;
        }
        if (history is not null && history.Assignments.TryGetValue(id, out var assignment))
        {
            var target = ResolveProjectAlias(source, assignment);
            if (target is null) { if (persist) Forget(id); return default; }
            if (persist) Remember(id, target, "desktop");
            return new(true, target);
        }
        if (history?.Projectless.Contains(id) == true)
        {
            if (persist) Remember(id, null, "desktop");
            return new(true, null);
        }
        if (known.TryGetValue(id, out var cached))
        {
            if (cached.Source == "desktop" && Verified(id))
                return new(true, cached.ProjectId);
            if (cached.ProjectId is { } last && source.Names.TryGetValue(last, out var label))
            {
                if (persist && Now - cached.SeenAt >= 86400000 && profile is not null)
                {
                    known[id] = cached with { SeenAt = Now };
                    writer?.Queue(profile, row: known[id]);
                }
                return new(false, null, label, true);
            }
        }
        if (allowNativeNone && nativeNone && (projectAssignments is null || history?.Complete == true))
            return new(true, null);
        return new(false, null, null, projectAssignments is not null && history is null);
    }
}
