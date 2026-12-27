using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.History;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.History;

/// <summary>Ten-turn summaries with an optional newest-turn tail; never an owner read.</summary>
public sealed class NativeHistory(NativeSourceContext context, TimeProvider clock, NativeHistoryAttachments? attachments = null,
    bool editMessages = false, NativeStoredContext? storedContext = null) : IHistorySource, IAsyncDisposable
{
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, Task<HistoryPage>> pending = new(StringComparer.Ordinal);
    private readonly HashSet<Task> workers = [];
    private long version = -1;
    private bool closed;
    private Task? disposal;
    private enum View { Tail, Summary, Lookup }
    private bool Current(NativeReadScope scope) => !closed && scope.Version == version;
    public Task<HistoryPage> HistoryAsync(string id, string epoch, string? cursor, bool summaryOnly, CancellationToken ct) =>
        HistoryAsync(id, epoch, cursor, summaryOnly ? View.Summary : View.Tail, ct, background: false);
    public Task<HistoryPage> LookupHistoryAsync(string id, string epoch, string? cursor, CancellationToken ct) =>
        HistoryAsync(id, epoch, cursor, storedContext is null ? View.Summary : View.Lookup, ct, background: false);
    public Task<HistoryPage> ObserveTailAsync(string id, string epoch, CancellationToken ct) =>
        HistoryAsync(id, epoch, null, View.Tail, ct, background: true);
    private async Task<HistoryPage> HistoryAsync(string id, string epoch, string? cursor, View view, CancellationToken ct, bool background)
    {
        HistoryQuery.Validate(id, cursor);
        var scope = context.Capture(epoch);
        if (background) scope = scope.AsBackground();
        // A foreground waiter can still join the same in-flight page.
        var key = Encode(new { id, cursor, view }); Task<HistoryPage> task;
        lock (gate)
        {
            if (closed || scope.Version < version) throw ApiFault.SourceChanged();
            if (version != scope.Version) { version = scope.Version; pending.Clear(); }
            if (!pending.TryGetValue(key, out task!))
            {
                if (workers.Count >= 16) throw new ApiFault(503, "source_busy", "Too many history reads are pending.", true);
                task = Task.Run(() => ReadAsync(id, cursor, view, key, scope)); pending[key] = task; workers.Add(task);
                _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) workers.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        var page = await task.WaitAsync(ct).ConfigureAwait(false); await context.RequireAsync(scope, ct).ConfigureAwait(false);
        lock (gate) if (!Current(scope)) throw ApiFault.SourceChanged();
        return JsonSerializer.Deserialize<HistoryPage>(JsonSerializer.SerializeToUtf8Bytes(page, ApiJson.Wire), ApiJson.Wire)!;
    }
    private async Task<HistoryPage> ReadAsync(string id, string? cursor, View view, string key, NativeReadScope scope)
    {
        try
        {
            var input = new Dictionary<string, object?> { ["threadId"] = id, ["limit"] = 10, ["sortDirection"] = "desc", ["itemsView"] = "summary" }; if (cursor is not null) input["cursor"] = cursor;
            var source = await context.ReadAsync(scope, "thread/turns/list", input, lifetime.Token).ConfigureAwait(false); var data = Field(source, "data");
            if (data.ValueKind != JsonValueKind.Array) throw new ApiFault(502, "history_source_invalid", "Codex supplied unavailable turn summaries.");
            var turns = data.EnumerateArray().Take(10).ToArray(); var items = turns.Select(Items).ToArray(); var incomplete = false;
            for (var index = 0; index < turns.Length; index++) TimelineProjection.ValidateTurnScope(String(Field(turns[index], "id")), items[index]);
            if (view == View.Tail && cursor is null && turns.Length > 0)
            {
                try
                {
                    var turnId = Field(turns[0], "id");
                    var tail = await context.ReadAsync(scope, "thread/items/list", new { threadId = id, turnId, limit = 20, sortDirection = "desc" }, lifetime.Token).ConfigureAwait(false); var tailData = Field(tail, "data");
                    if (Bytes(tail) > 4 * 1024 * 1024 || tailData.ValueKind != JsonValueKind.Array) throw new ApiFault(502, "source_budget_exceeded", "Latest turn exceeded its source budget.");
                    var rows = tailData.EnumerateArray().Reverse().ToArray(); TimelineProjection.ValidateTurnScope(String(turnId), rows);
                    var more = rows.Select(LiveActivityProjection.Item).ToArray(); var known = more.Select(HistoryProjection.ItemKey).ToHashSet();
                    items[0] = items[0].Where(item => !known.Contains(HistoryProjection.ItemKey(item))).Concat(more).ToArray(); incomplete = UsageProjection.Truthy(Field(tail, "nextCursor"));
                }
                catch (Exception error) when (error is not OperationCanceledException && error is not ApiFault { Code: "source_changed" }) { context.Check(scope); incomplete = true; }
            }
            var all = items.SelectMany(value => value).ToArray(); var mediaContext = attachments is not null ? await attachments.ContextAsync(id, all, scope, lifetime.Token).ConfigureAwait(false) : new AttachmentContext();
            // A cold event/group lookup may traverse 256 summary pages. Only
            // pages displayed in history need a rollout observation.
            var (editable, settings) = await MetadataAsync(id, scope, turns, view).ConfigureAwait(false);
            var projected = turns.Select((turn, index) => HistoryProjection.Turn(turn, mediaContext, items[index], editable)).ToArray();
            if (incomplete && projected.Length > 0) projected[0] = projected[0] with { Truncated = true, ActivityTruncated = true };
            var next = Field(source, "nextCursor"); var nextCursor = UsageProjection.Truthy(next) ? Text(next) ?? throw new ApiFault(502, "history_source_invalid", "Codex supplied an invalid history cursor.") : null;
            if (nextCursor is not null && !CursorRules.WithinBudget(nextCursor)) throw new ApiFault(502, "source_budget_exceeded", "History cursor exceeded its mobile budget.");
            var page = HistoryProjection.Page(id, projected.Reverse().ToArray(), nextCursor, clock.GetUtcNow().ToUnixTimeMilliseconds());
            if (settings is { Count: > 0 }) page = HistoryProjection.WithSettings(page, settings);
            HistoryQuery.ValidatePage(id, page); context.Check(scope);
            if (attachments is not null) await attachments.RetainAsync(all, mediaContext, scope, lifetime.Token).ConfigureAwait(false);
            lock (gate) if (!Current(scope)) throw ApiFault.SourceChanged(); return page;
        }
        finally { lock (gate) if (Current(scope)) pending.Remove(key); }
    }
    private async Task<(bool Editable, IReadOnlyDictionary<string, HistoryTurnSettings?>? Settings)> MetadataAsync(
        string id, NativeReadScope scope, JsonElement[] turns, View view)
    {
        var checkEdit = editMessages && turns.Any(NativeEditInput.Terminal);
        var history = view == View.Summary && turns.Length != 0 ? storedContext : null;
        if (!checkEdit && history is null) return default;
        try
        {
            var thread = await NativeThreadReads.Metadata(context, scope, id, lifetime.Token).ConfigureAwait(false);
            // A retained earlier history page carries the prompt boundary across
            // runtime changes. The current activity and edit RPC gate idleness.
            var editable = checkEdit && NativeEditInput.SupportedThread(thread) && !SubagentProjection.IsSubagent(thread);
            var settings = history is null ? null :
                await history.ReadHistorySettingsAsync(id, thread, scope.Version, turns, lifetime.Token).ConfigureAwait(false);
            return (editable, settings);
        }
        catch (Exception error) when (error is not OperationCanceledException && error is not ApiFault { Code: "source_changed" })
        { context.Check(scope); return default; }
    }
    private static JsonElement[] Items(JsonElement turn)
    {
        var items = Field(turn, "items");
        if (UsageProjection.Truthy(items) && items.ValueKind != JsonValueKind.Array) throw new ApiFault(502, "history_source_invalid", "The source supplied unavailable turn items.");
        return items.ValueKind == JsonValueKind.Array ? items.EnumerateArray().ToArray() : [];
    }
    public ValueTask DisposeAsync() { lock (gate) { closed = true; return new(disposal ??= Task.Run(DrainAsync)); } }
    private async Task DrainAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false); Task[] active; lock (gate) { pending.Clear(); active = workers.ToArray(); }
        try { await Task.WhenAll(active).ConfigureAwait(false); } catch { }
    }
}
