using CodexMobile.Contracts;
using CodexMobile.Infrastructure.Persistence;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public sealed record ProjectCacheSettings(SqliteProjectCache Storage, Func<HostIdentity> Identity, string Mode,
    Action Changed, Action Failure)
{
    public bool EnableCatalog { get; init; }
}

/// <summary>Coalesces changes by profile and thread. No SQLite work runs on the RPC or HTTP reader.</summary>
internal sealed class ProjectCacheWriter(ProjectCacheSettings settings, TimeProvider clock)
{
    // At most one replacement and one removal per cached chat can arrive during a flush.
    private const int MaxPending = 2 * SqliteProjectCache.MaxThreads;
    private sealed class Batch
    {
        public CachedProject[]? Projects;
        public CachedThread[]? Threads;
        public readonly HashSet<string> Deleted = new(StringComparer.Ordinal);
        public bool Replace, Scheduled;
        public int Failures;
        public readonly Dictionary<string, CachedMembership?> Rows = new(StringComparer.Ordinal);

        public void RetireMissingProjects()
        {
            if (Projects is null || Rows.Count == 0) return;
            var ids = Projects.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var (id, row) in Rows)
                if (row?.ProjectId is { } project && !ids.Contains(project)) Rows[id] = null;
        }

        public void Bound()
        {
            while (Rows.Count > MaxPending) Rows.Remove(Rows.Keys.First());
        }
    }

    private readonly object gate = new(), disk = new();
    private readonly Dictionary<string, Batch> scopes = new(StringComparer.Ordinal);
    private Task? worker;

    private Batch GetOrAdd(string scope)
    {
        if (scopes.TryGetValue(scope, out var value)) return value;
        if (scopes.Count == SqliteProjectCache.MaxProfiles)
        {
            var idle = scopes.FirstOrDefault(pair => !pair.Value.Scheduled && pair.Value.Rows.Count == 0 &&
                pair.Value.Threads is null && pair.Value.Deleted.Count == 0);
            scopes.Remove(idle.Key ?? scopes.Keys.First());
        }
        return scopes[scope] = new();
    }

    // Called only by the background catalog loader. Overlay any still-buffered updates on reconnect.
    public CachedProjectState Load(string scope)
    {
        lock (disk)
        {
            CachedProjectState? saved;
            var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
            try { saved = settings.Storage.Load(scope, now); }
            catch { settings.Failure(); saved = null; }
            lock (gate)
            {
                var changes = GetOrAdd(scope);
                if (!changes.Replace && saved is not null) changes.Projects = saved.Projects;
                saved ??= new(changes.Projects ?? [], []);
                if (changes.Threads is not null || changes.Deleted.Count > 0)
                    saved = saved with { Threads = (changes.Threads ?? saved.Threads)
                        .Where(row => !changes.Deleted.Contains(row.Id)).ToArray() };
                if (!changes.Replace && changes.Rows.Count == 0) return saved;
                var rows = saved.Assignments.ToDictionary(row => row.ThreadId, StringComparer.Ordinal);
                foreach (var (id, value) in changes.Rows)
                    if (value is null) rows.Remove(id); else rows[id] = value;
                var projects = changes.Projects ?? saved.Projects;
                var ids = projects.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
                return new(projects, rows.Values.Where(row => row.SeenAt > now - SqliteProjectCache.Retention &&
                    (row.ProjectId is null || ids.Contains(row.ProjectId))).OrderByDescending(row => row.SeenAt)
                    .Take(SqliteProjectCache.MaxThreads).ToArray()) { Threads = saved.Threads };
            }
        }
    }

    public void Queue(string scope, CachedProject[]? projects = null, CachedMembership? row = null, string? remove = null)
        => Enqueue(scope, projects, row, remove, null, false);

    public void ReplaceThreads(string scope, CachedThread[] threads)
        => Enqueue(scope, null, null, null, SqliteProjectCache.Newest(threads).ToArray(), false);

    // Dropping a project link alone does not retire the chat. An archive or confirmed absence retires both.
    public void RemoveThread(string scope, string id) => Enqueue(scope, null, null, id, null, true);

    private void Enqueue(string scope, CachedProject[]? projects, CachedMembership? row, string? remove,
        CachedThread[]? threads, bool deleted)
    {
        lock (gate)
        {
            var batch = GetOrAdd(scope);
            batch.Scheduled = true;
            batch.Failures = 0;
            if (projects is not null)
            {
                batch.Projects = projects;
                batch.Replace = true;
                batch.RetireMissingProjects();
            }
            if (row is not null) batch.Rows[row.ThreadId] = row;
            if (remove is not null) batch.Rows[remove] = null;
            if (threads is not null)
            {
                batch.Threads = threads;
                batch.Deleted.Clear();
            }
            if (deleted)
            {
                batch.Deleted.Add(remove!);
                if (batch.Deleted.Count > MaxPending) batch.Deleted.Remove(batch.Deleted.First());
            }
            batch.Bound();
            worker ??= Task.Run(DrainAsync);
        }
    }

    private async Task DrainAsync()
    {
        var delay = 150;
        while (true)
        {
            await Task.Delay(delay).ConfigureAwait(false);
            lock (disk)
            {
                KeyValuePair<string, Batch>[] batches;
                lock (gate)
                {
                    batches = scopes.Where(pair => pair.Value.Scheduled).ToArray();
                    foreach (var (scope, batch) in batches) scopes[scope] = new() { Projects = batch.Projects };
                }
                foreach (var (scope, batch) in batches)
                {
                    try
                    {
                        settings.Storage.Apply(scope, batch.Replace ? batch.Projects : null, batch.Rows.Values.OfType<CachedMembership>().ToArray(),
                            batch.Rows.Where(pair => pair.Value is null).Select(pair => pair.Key).ToArray(),
                            clock.GetUtcNow().ToUnixTimeMilliseconds(), fallbackProjects: batch.Projects,
                            threads: batch.Threads, deleted: batch.Deleted.ToArray());
                    }
                    catch
                    {
                        settings.Failure();
                        // Keep tombstones and retry twice. Newer writes win, including a newer catalog.
                        // Persistent failures wait for the next update rather than holding shutdown open.
                        lock (gate)
                        {
                            if (!scopes.TryGetValue(scope, out var newer)) continue;
                            newer.Replace |= batch.Replace;
                            if (newer.Threads is null)
                            {
                                newer.Threads = batch.Threads;
                                foreach (var id in batch.Deleted)
                                {
                                    if (newer.Deleted.Count >= MaxPending) break;
                                    newer.Deleted.Add(id);
                                }
                            }
                            foreach (var (id, row) in batch.Rows)
                            {
                                if (newer.Rows.Count >= MaxPending) break;
                                newer.Rows.TryAdd(id, row);
                            }
                            newer.RetireMissingProjects();
                            if (!newer.Scheduled)
                            {
                                newer.Failures = batch.Failures + 1;
                                newer.Scheduled = newer.Failures < 3;
                            }
                        }
                    }
                }
            }
            lock (gate)
            {
                var next = scopes.Values.Where(batch => batch.Scheduled).ToArray();
                if (next.Length == 0) { worker = null; return; }
                delay = 150 << next.Min(batch => batch.Failures);
            }
        }
    }

    public Task FlushAsync() { lock (gate) return worker ?? Task.CompletedTask; }
}
