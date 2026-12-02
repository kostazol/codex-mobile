using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.History;

namespace CodexMobile.Infrastructure.Codex.History;

/// <summary>Explicit, source-fenced read of one tool item; no history prefetch or owner command.</summary>
public sealed class NativeActivityDetails(NativeSourceContext context, TimeProvider clock) : IActivityDetailSource, IAsyncDisposable
{
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, Task<ActivityDetail>> pending = new(StringComparer.Ordinal);
    private readonly HashSet<Task> workers = [];
    private long sourceVersion = -1;
    private bool closed;
    private Task? disposal;
    private bool Current(NativeReadScope scope) => !closed && sourceVersion == scope.Version;
    public async Task<ActivityDetail> ActivityDetailAsync(string id, string turnId, string itemId, string expectedEpoch, CancellationToken cancellationToken)
    {
        var scope = context.Capture(expectedEpoch); var key = NativeReadJson.Encode(new { id, turnId, itemId }); Task<ActivityDetail> task;
        lock (gate)
        {
            if (closed || scope.Version < sourceVersion) throw ApiFault.SourceChanged();
            if (sourceVersion != scope.Version) { sourceVersion = scope.Version; pending.Clear(); }
            if (!pending.TryGetValue(key, out task!))
            {
                if (workers.Count >= 16) throw new ApiFault(503, "source_busy", "Too many activity detail reads are pending.", true);
                task = Task.Run(() => ReadAsync(id, turnId, itemId, scope, key)); pending[key] = task; workers.Add(task);
                _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) workers.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        var page = await task.WaitAsync(cancellationToken).ConfigureAwait(false); await context.RequireAsync(scope, cancellationToken).ConfigureAwait(false);
        lock (gate) if (!Current(scope)) throw ApiFault.SourceChanged();
        return page;
    }
    private async Task<ActivityDetail> ReadAsync(string id, string turnId, string itemId, NativeReadScope scope, string key)
    {
        try
        {
            var source = await context.ReadAsync(scope, "thread/items/read", new { threadId = id, turnId, itemIds = new[] { itemId } }, lifetime.Token).ConfigureAwait(false);
            var data = NativeReadJson.Field(source, "data");
            if (data.ValueKind != System.Text.Json.JsonValueKind.Array || data.GetArrayLength() > 1 || NativeReadJson.Bytes(source) > 4 * 1024 * 1024) throw new ApiFault(502, "source_budget_exceeded", "Activity detail exceeded its source budget.");
            var entry = data.GetArrayLength() == 1 ? data[0] : default;
            if (UsageProjection.Truthy(entry) && (NativeReadJson.Text(NativeReadJson.Field(entry, "turnId")) != turnId || NativeReadJson.Text(NativeReadJson.Field(NativeReadJson.Field(entry, "item"), "id")) != itemId))
                throw new ApiFault(502, "timeline_source_invalid", "Codex supplied detail from another source item or turn.");
            var detail = ActivityDetailProjection.Project(id, turnId, itemId, entry, null, clock.GetUtcNow().ToUnixTimeMilliseconds()); context.Check(scope);
            lock (gate) if (!Current(scope)) throw ApiFault.SourceChanged();
            return detail;
        }
        finally { lock (gate) if (Current(scope)) pending.Remove(key); }
    }
    public ValueTask DisposeAsync() { lock (gate) { closed = true; return new(disposal ??= Task.Run(DisposeCoreAsync)); } }
    private async Task DisposeCoreAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false); Task[] active;
        lock (gate) { pending.Clear(); active = workers.ToArray(); }
        try { await Task.WhenAll(active).ConfigureAwait(false); } catch { /* Already observed reads never replay commands. */ }
    }
}
