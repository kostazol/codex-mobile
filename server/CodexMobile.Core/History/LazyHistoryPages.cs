using System.Text;
using CodexMobile.Contracts;
using static CodexMobile.Core.History.HistoryWire;

namespace CodexMobile.Core.History;

public sealed partial class LazyHistoryIndex
{
    public Task<TimelinePage> OutlineAsync(string id, string turnId, string epoch, string? cursor, CancellationToken ct)
    {
        TimelineQuery.Validate(id, turnId, cursor);
        return Own(id, epoch, ct, async (scope, token) =>
        { var entry = await Entry(scope, id, await FindTurn(scope, id, turnId, token).ConfigureAwait(false)).WaitAsync(token).ConfigureAwait(false); return LazyGroupProjection.Response(entry, entry.Root, cursor); });
    }
    public Task<TimelinePage> GroupAsync(string id, string turnId, string groupId, string epoch, string? cursor, CancellationToken ct)
    {
        TimelineQuery.Validate(id, turnId, cursor); if (groupId.Length != 64 || groupId.Any(value => !char.IsAsciiHexDigitLower(value))) throw ApiFault.InvalidRequest();
        Interlocked.Increment(ref metricGroupReads);
        return Own(id, epoch, ct, async (scope, token) =>
        {
            var entry = await Entry(scope, id, await FindTurn(scope, id, turnId, token).ConfigureAwait(false)).WaitAsync(token).ConfigureAwait(false);
            if (!entry.Groups.TryGetValue(groupId, out var nodes)) throw LazyGroupProjection.Changed("This history group changed. Refresh its outline.");
            return LazyGroupProjection.Response(entry, nodes, cursor, groupId);
        });
    }
    public Task<HistoryPage> HistoryAsync(string id, string epoch, string? cursor, CancellationToken ct)
    {
        HistoryQuery.Validate(id, cursor);
        return Own(id, epoch, ct, async (scope, token) =>
        {
            var page = await history.HistoryAsync(id, scope.Epoch, cursor, true, token).ConfigureAwait(false); Check(scope); ValidateHistory(id, page); foreach (var turn in page.Turns) Remember(scope, id, turn);
            var started = clock.GetTimestamp();
            var turns = await Task.WhenAll(page.Turns.Select(async turn =>
            {
                TimelinePage outline;
                try
                {
                    var remaining = TimeSpan.FromMilliseconds(Math.Max(0, 4500 - clock.GetElapsedTime(started).TotalMilliseconds));
                    var entry = await Entry(scope, id, turn).WaitAsync(remaining, token).ConfigureAwait(false); Check(scope); outline = LazyGroupProjection.Response(entry, entry.Root);
                }
                catch (Exception error) when (error is not OperationCanceledException && error is not ApiFault { Code: "source_changed" }) { Check(scope); outline = UnavailableOutline(scope, id, turn); }
                var messages = outline.Events.Where(value => value.Kind == "message" && value.Message is not null).Select(value => value.Message!).TakeLast(4).ToArray();
                return turn with { Messages = messages, Activity = [], ActivityTruncated = false, Outline = outline };
            })).ConfigureAwait(false);
            Check(scope); var result = page with { Turns = turns };
            if (Bytes(result) > HistoryReadLimits.ResponseBytes) throw LazyGroupProjection.Unavailable(); return result with { Revision = Revision(new { id, turns, nextCursor = page.NextCursor }), ObservedAt = clock.GetUtcNow().ToUnixTimeMilliseconds() };
        });
    }
    private TimelinePage UnavailableOutline(Scope scope, string id, HistoryTurn turn)
    {
        var final = turn.Messages.LastOrDefault(); var visible = turn.Messages.Where(value => value.Role == "user" || value.Questions is { Length: > 0 } || value.QuestionReplies is { Length: > 0 } || ReferenceEquals(value, final)); var live = turn.Status != "completed";
        var group = LazyGroupProjection.Group(scope.Epoch, id, turn.Id, live ? "work:" + turn.Id + ":unavailable" : "previous:" + turn.Id + ":" + (final?.Id ?? "unknown"), live ? "actions" : "work", null, [], true);
        var nodes = visible.Select(message => new TimelineEvent(message.Id, "message") { Message = message }).ToList(); nodes.Insert(Math.Max(0, nodes.Count - 1), group); var events = nodes.ToArray();
        var revision = Revision(new { schemaVersion = 1, threadId = id, turnId = turn.Id, events, olderCursor = (string?)null, truncated = true, grouped = true });
        return new(1, id, turn.Id, events, null, true, revision, clock.GetUtcNow().ToUnixTimeMilliseconds()) { Grouped = true };
    }
}
