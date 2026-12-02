using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Subagents;

namespace CodexMobile.Infrastructure.Codex.Subagents;

/// <summary>Bounded metadata-only discovery, independent of child transcript observations.</summary>
public sealed class NativeSubagents(NativeSourceContext context, IThreadObservations observations, TimeProvider clock) : ISubagentSource, IAsyncDisposable
{
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, (SubagentPage Page, long At)> cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<SubagentPage>> pending = new(StringComparer.Ordinal);
    private readonly HashSet<Task> workers = [];
    private long sourceVersion = -1;
    private bool closed;
    private Task? disposal;
    private bool Current(NativeReadScope scope) => !closed && sourceVersion == scope.Version;
    public async Task<SubagentPage> SubagentsAsync(string threadId, string expectedEpoch, string? cursor, CancellationToken cancellationToken)
    {
        var nativeCursor = SubagentProjection.Cursor(threadId, cursor); var scope = context.Capture(expectedEpoch);
        var key = NativeReadJson.Encode(new { threadId, cursor }); Task<SubagentPage>? task = null; SubagentPage? page = null;
        lock (gate)
        {
            if (closed || scope.Version < sourceVersion) throw ApiFault.SourceChanged();
            if (sourceVersion != scope.Version) { sourceVersion = scope.Version; cache.Clear(); pending.Clear(); }
            if (cache.TryGetValue(key, out var old) && clock.GetElapsedTime(old.At) < TimeSpan.FromSeconds(5)) page = Overlay(old.Page);
            else if (!pending.TryGetValue(key, out task))
            {
                if (workers.Count >= 16) throw new ApiFault(503, "source_busy", "Too many subagent reads are pending.", true);
                task = Task.Run(() => ReadAsync(threadId, scope, nativeCursor, key)); pending[key] = task; workers.Add(task);
                _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) workers.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        page ??= await task!.WaitAsync(cancellationToken).ConfigureAwait(false);
        await context.RequireAsync(scope, cancellationToken).ConfigureAwait(false);
        lock (gate) if (!Current(scope)) throw ApiFault.SourceChanged();
        return page with { Agents = page.Agents.Select(agent => agent with { }).ToArray() };
    }
    private SubagentPage Overlay(SubagentPage page)
    {
        var live = observations.Observed().ToDictionary(row => row.Id, StringComparer.Ordinal);
        var agents = page.Agents.Select(agent => agent with { Phase = live.TryGetValue(agent.Id, out var row) && row.Phase.Length > 0 ? row.Phase : agent.Phase }).ToArray();
        return page with { Agents = agents, Revision = NativeReadJson.Revision(new { page.SchemaVersion, page.ThreadId, page.ParentThreadId, agents, page.NextCursor, page.Truncated }) };
    }
    private async Task<SubagentPage> ReadAsync(string id, NativeReadScope scope, string? cursor, string key)
    {
        try
        {
            var metadata = await context.ReadAsync(scope, "thread/read", new { threadId = id, includeTurns = false }, lifetime.Token).ConfigureAwait(false);
            var parent = NativeReadJson.Field(metadata, "thread");
            if (NativeReadJson.Text(NativeReadJson.Field(parent, "id")) != id || NativeReadJson.Bytes(parent) > 1048576) throw SubagentProjection.Invalid("Codex supplied unavailable or oversized thread metadata.");
            var input = new Dictionary<string, object?> { ["parentThreadId"] = id, ["sourceKinds"] = new[] { "subAgentThreadSpawn" }, ["limit"] = 20, ["sortKey"] = "updated_at", ["sortDirection"] = "desc", ["useStateDbOnly"] = true, ["archived"] = false };
            if (cursor is not null) input["cursor"] = cursor;
            var source = await context.ReadAsync(scope, "thread/list", input, lifetime.Token).ConfigureAwait(false);
            var page = SubagentProjection.Project(id, parent, source, observations.Observed(), clock.GetUtcNow().ToUnixTimeMilliseconds()); context.Check(scope);
            lock (gate)
            {
                if (!Current(scope)) throw ApiFault.SourceChanged();
                if (cache.Count >= 32) cache.Remove(cache.Keys.First()); cache[key] = (page, clock.GetTimestamp());
            }
            return page;
        }
        finally { lock (gate) if (Current(scope)) pending.Remove(key); }
    }
    public ValueTask DisposeAsync() { lock (gate) { closed = true; return new(disposal ??= Task.Run(DisposeCoreAsync)); } }
    private async Task DisposeCoreAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false); Task[] active;
        lock (gate) { cache.Clear(); pending.Clear(); active = workers.ToArray(); }
        try { await Task.WhenAll(active).ConfigureAwait(false); } catch { /* Reads were observed; no command is replayed during shutdown. */ }
    }
}
