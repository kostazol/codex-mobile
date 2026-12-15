using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.History;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.History;

/// <summary>Bounded explicit event reads. Only directly linked child metadata is resolved.</summary>
public sealed class NativeTimeline(NativeSourceContext context, IThreadObservations observations, TimeProvider clock, NativeHistoryAttachments? attachments = null) : ITimelineSource, IAsyncDisposable
{
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, (TimelinePage Page, long At)> pages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (SubagentSummary? Agent, long At)> agents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<TimelinePage>> pending = new(StringComparer.Ordinal);
    private readonly HashSet<Task> workers = [];
    private long version = -1;
    private bool closed;
    private Task? disposal;
    private bool Current(NativeReadScope scope) => !closed && scope.Version == version;
    public Task<TimelinePage> EventsAsync(string id, string turnId, string epoch, string? cursor, CancellationToken ct) =>
        EventsAsync(id, turnId, epoch, cursor, null, ct);

    public async Task<TimelinePage> EventsAsync(string id, string turnId, string epoch, string? cursor, string? completedRevision, CancellationToken ct)
    {
        TimelineQuery.Validate(id, turnId, cursor); var nativeCursor = TimelineProjection.Cursor(id, turnId, cursor); var scope = context.Capture(epoch);
        var key = Encode(new { id, turnId, cursor, completedRevision });
        Task<TimelinePage>? task = null; TimelinePage? page = null;
        lock (gate)
        {
            if (closed || scope.Version < version) throw ApiFault.SourceChanged();
            if (version != scope.Version) { version = scope.Version; pages.Clear(); agents.Clear(); pending.Clear(); }
            if (pages.TryGetValue(key, out var old) && clock.GetElapsedTime(old.At) < TimeSpan.FromSeconds(2)) page = old.Page;
            else if (!pending.TryGetValue(key, out task))
            {
                if (workers.Count >= 16) throw new ApiFault(503, "source_busy", "Too many timeline reads are pending.", true);
                task = Task.Run(() => ReadAsync(id, turnId, nativeCursor, key, scope)); pending[key] = task; workers.Add(task);
                _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) workers.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        page ??= await task!.WaitAsync(ct).ConfigureAwait(false); await context.RequireAsync(scope, ct).ConfigureAwait(false);
        lock (gate) if (!Current(scope)) throw ApiFault.SourceChanged();
        // Callers may mutate nested message arrays; never lend the cached graph.
        var copy = JsonSerializer.Deserialize<TimelinePage>(JsonSerializer.SerializeToUtf8Bytes(page, ApiJson.Wire), ApiJson.Wire)!;
        return copy with { SourceEventKinds = page.SourceEventKinds };
    }
    private async Task<TimelinePage> ReadAsync(string id, string turnId, string? cursor, string key, NativeReadScope scope)
    {
        try
        {
            var input = new Dictionary<string, object?> { ["threadId"] = id, ["turnId"] = turnId, ["limit"] = 30, ["sortDirection"] = "desc" }; if (cursor is not null) input["cursor"] = cursor;
            var source = await context.ReadAsync(scope, "thread/items/list", input, lifetime.Token).ConfigureAwait(false); var data = Field(source, "data");
            if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > 30 || Bytes(source) > 4 * 1024 * 1024) throw new ApiFault(502, "source_budget_exceeded", "Turn events exceeded their source budget.");
            var rows = data.EnumerateArray().Reverse().ToArray(); TimelineProjection.ValidateTurnScope(turnId, rows); var children = new List<SubagentSummary>(); var metadataBytes = 0;
            foreach (var child in LiveActivityProjection.Events(rows).Events.Keys.Take(20))
            {
                if (!Identifier(child) || child == id) continue; var agentKey = Encode(new { id, child });
                lock (gate)
                {
                    if (!Current(scope)) throw ApiFault.SourceChanged();
                    if (agents.TryGetValue(agentKey, out var old) && clock.GetElapsedTime(old.At) < TimeSpan.FromSeconds(old.Agent is null ? 5 : 30)) { if (old.Agent is { } known) children.Add(known); continue; }
                }
                SubagentSummary? value = null;
                try
                {
                    var metadata = await context.ReadAsync(scope, "thread/read", new { threadId = child, includeTurns = false }, lifetime.Token).ConfigureAwait(false); var thread = Field(metadata, "thread");
                    if (Text(Field(thread, "id")) != child || Bytes(thread) > 1048576) throw SubagentProjection.Invalid("Codex supplied unavailable or oversized thread metadata.");
                    metadataBytes += Bytes(thread); if (metadataBytes > 1048576) break;
                    using var linked = JsonDocument.Parse("{\"data\":[" + CodexMobile.Core.Persistence.LegacyJson.Stringify(thread) + "]}", new JsonDocumentOptions { MaxDepth = 128 });
                    value = SubagentProjection.Project(id, JsonSerializer.SerializeToElement(new { id }), linked.RootElement, observations.Observed(), clock.GetUtcNow().ToUnixTimeMilliseconds()).Agents.FirstOrDefault();
                    if (value is not null) children.Add(value);
                }
                catch (Exception error) when (error is not OperationCanceledException && error is not ApiFault { Code: "source_changed" }) { context.Check(scope); }
                lock (gate)
                {
                    if (!Current(scope)) throw ApiFault.SourceChanged();
                    if (agents.Count >= 64) agents.Remove(agents.Keys.First()); agents[agentKey] = (value, clock.GetTimestamp());
                }
            }
            var mediaContext = attachments is not null ? await attachments.ContextAsync(id, rows, scope, lifetime.Token).ConfigureAwait(false) : new AttachmentContext();
            if (attachments is not null) await attachments.RetainAsync(rows, mediaContext, scope, lifetime.Token).ConfigureAwait(false);
            var page = TimelineProjection.Project(id, turnId, rows, Field(source, "nextCursor"), children.ToArray(), mediaContext, clock.GetUtcNow().ToUnixTimeMilliseconds()); context.Check(scope);
            lock (gate)
            {
                if (!Current(scope)) throw ApiFault.SourceChanged();
                if (pages.Count >= 32) pages.Remove(pages.Keys.First()); pages[key] = (page, clock.GetTimestamp());
            }
            return page;
        }
        finally { lock (gate) if (Current(scope)) pending.Remove(key); }
    }
    public ValueTask DisposeAsync() { lock (gate) { closed = true; return new(disposal ??= Task.Run(DrainAsync)); } }
    private async Task DrainAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false); Task[] active; lock (gate) { pages.Clear(); agents.Clear(); pending.Clear(); active = workers.ToArray(); }
        try { await Task.WhenAll(active).ConfigureAwait(false); } catch { }
    }
}
