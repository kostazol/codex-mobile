using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using static CodexMobile.Core.History.HistoryWire;

namespace CodexMobile.Core.History;

public sealed record HistoryIndexEntry(string Epoch, string ThreadId, string TurnId, string Fingerprint, long At, TimelineEvent[] Root, Dictionary<string, TimelineEvent[]> Groups, int Size, bool Partial)
{
    // Only the window identity travels to the phone. Source cursors stay in the bounded PC index.
    internal HistoryWindow? Window { get; init; }
}

/// <summary>Desktop hierarchy over already projected events. It cannot read or execute a source.</summary>
public static class LazyGroupProjection
{
    public static string? Category(TimelineEvent value, bool live)
    {
        if (value.Kind != "activity" || value.Activity is not { Kind: "tool", Image: null } activity || !live && activity.Status != "completed") return null;
        return activity.Title switch { "File changes" => "files", "Terminal" => "commands", "Web search" => "web", _ => activity.Groupable == true && (live || activity.ActionKind is "computerUse" or "github") ? "tools" : null };
    }
    private static bool ComputerUse(TimelineEvent value) => value.Activity?.ActionKind == "computerUse";
    private static bool Persistent(TimelineEvent value) =>
        value.Activity?.ActionKind == "contextCompaction" ||
        value.Kind == "message" && value.Message is { } message && (message.Role == "user" || message.Questions is { Length: > 0 } || message.QuestionReplies is { Length: > 0 });
    public static TimelineEvent Group(string epoch, string id, string turnId, string key, string kind, int? count, string[] categories, bool partial, object? contents = null)
    {
        var hash = Hash(new object[] { epoch, id, turnId, key, Revision(contents ?? "pending") }); return new(hash, "group") { Group = new(hash, key, kind, count, partial, categories) };
    }
    public static HistoryIndexEntry Build(string epoch, string id, HistoryTurn turn, string fingerprint, TimelineEvent[] source, bool partial, long now,
        IReadOnlyDictionary<string, TimelineSourceEventKind>? sourceEventKinds = null, bool olderWindow = false, bool hasEarlierWindow = false)
    {
        var live = turn.Status != "completed";
        var partialCounts = partial || olderWindow || hasEarlierWindow;
        var events = source.Where(value => !live || value.Kind != "activity" || value.Activity?.Kind != "reasoning").ToArray();
        // A start timestamp alone is not proof of an ongoing operation after the turn ends.
        if (turn.Status != "inProgress")
            for (var i = 0; i < events.Length; i++)
                if (events[i].Activity is { ActionKind: "contextCompaction", Status: "running" } marker)
                    events[i] = events[i] with { Activity = marker with { Status = "unknown" } };
        var groups = new Dictionary<string, TimelineEvent[]>(StringComparer.Ordinal);
        TimelineEvent[] Actions(TimelineEvent[] rows)
        {
            var result = new List<TimelineEvent>();
            for (var index = 0; index < rows.Length;)
            {
                if (Category(rows[index], live) is null) { result.Add(rows[index++]); continue; }
                // A browser step describes its own run, never an adjacent command or integration.
                var computer = ComputerUse(rows[index]);
                var end = index + 1;
                while (end < rows.Length && ComputerUse(rows[end]) == computer && Category(rows[end], live) is not null) end++;
                var members = rows[index..end]; var running = members.Any(value => value.Kind == "activity" && value.Activity?.Status == "running");
                if (members.Length == 1 && !running && !live) result.Add(members[0]);
                else
                {
                    var categories = members.Select(value => Category(value, live)).Where(value => value is not null).Cast<string>().Distinct(StringComparer.Ordinal).ToArray();
                    var group = Group(epoch, id, turn.Id, "work:" + turn.Id + ":" + (live ? members[0] : members[^1]).Id, "actions", members.Length, categories, partialCounts, members);
                    var tools = members.Where(value => Category(value, live) == "tools").ToArray();
                    var github = tools.Length > 0 && tools.All(value => value.Activity?.ActionKind == "github");
                    var step = computer && running ? members.Last(value => value.Activity?.Status == "running")
                        : computer && members.Length == 1 ? members[0] : null;
                    group = group with { Group = group.Group! with
                    {
                        Running = live ? running : null,
                        ActionKind = computer ? "computerUse" : github ? "github" : null,
                        ActionTitle = step?.Activity?.ActionTitle
                    } };
                    groups[group.Id] = members;
                    result.Add(group);
                }
                index = end;
            }
            return result.ToArray();
        }
        var explicitFinal = !live && sourceEventKinds is not null
            ? Array.FindLastIndex(events, value => sourceEventKinds.GetValueOrDefault(value.Id) == TimelineSourceEventKind.FinalAnswer)
            : -1;
        var final = explicitFinal;
        // Older sources may omit phase. Preserve their terminal-assistant behavior.
        if (!live && !olderWindow && final < 0 && events.LastOrDefault() is { Kind: "message", Message.Role: "assistant" } last && sourceEventKinds?.ContainsKey(last.Id) != true)
            final = events.Length - 1;

        TimelineEvent[]? root = null;
        if (final >= 0)
        {
            bool TerminalSubagent(TimelineEvent value) => sourceEventKinds?.GetValueOrDefault(value.Id) == TimelineSourceEventKind.TerminalSubagent;
            var start = Array.FindIndex(events, 0, final, value => !Persistent(value));
            var trailing = events[(final + 1)..];
            var lateWork = explicitFinal >= 0 ? trailing.Where(TerminalSubagent).ToArray() : [];
            if (start >= 0 || lateWork.Length > 0)
            {
                if (start < 0) start = final;
                var preceding = events[start..final];
                TimelineEvent[] members = [..preceding, ..lateWork];
                var count = preceding.Count(value => !Persistent(value)) + lateWork.Length;
                var group = Group(epoch, id, turn.Id, "previous:" + turn.Id + ":" + events[final].Id, "work", count, [], partialCounts, members);
                groups[group.Id] = Actions(members);
                if (lateWork.Length > 0) trailing = trailing.Where(value => !TerminalSubagent(value)).ToArray();
                root = [..events[..start], group, ..preceding.Where(Persistent).Select(value => value with { FoldedBy = group.Id }), events[final], ..Actions(trailing)];
            }
        }
        root ??= Actions(events);
        return new(epoch, id, turn.Id, fingerprint, now, root, groups, Bytes(new { root, groups = groups.Select(pair => new object[] { pair.Key, pair.Value }).ToArray() }), partial);
    }
    public static TimelinePage Response(HistoryIndexEntry entry, TimelineEvent[] nodes, string? cursor = null, string? groupId = null)
    {
        var revision = Revision(nodes); var end = nodes.Length;
        if (cursor is not null)
        {
            try
            {
                var value = Decode(cursor);
                if (Text(value, "epoch") != entry.Epoch || Text(value, "thread") != entry.ThreadId || Text(value, "turn") != entry.TurnId || Text(value, "group") != (groupId ?? "") || Text(value, "revision") != revision || !value.TryGetProperty("end", out var position) || position.ValueKind != JsonValueKind.Number || !position.TryGetDouble(out var number) || !double.IsFinite(number) || number != Math.Truncate(number) || number < 1 || number > nodes.Length) throw new InvalidDataException();
                end = (int)number;
            }
            catch { throw Changed("This history group changed. Reload it."); }
        }
        var start = end; var used = 2; var maximum = groupId is null ? 60 : 512;
        while (start > 0 && end - start < maximum)
        {
            var size = Bytes(nodes[start - 1]) + (start < end ? 1 : 0); if (used + size > 120000 && start < end) break; used += size; start--;
        }
        var events = Clone(nodes[start..end]);
        if (Bytes(events) > 120000 && events.All(value => value.Message is null) || Bytes(events) > HistoryReadLimits.ResponseBytes - 8192) throw Unavailable();
        var olderCursor = start > 0 ? Encode(new { epoch = entry.Epoch, thread = entry.ThreadId, turn = entry.TurnId, group = groupId ?? "", revision, end = start }) : null;
        if (groupId is null && entry.Window is { } window)
        {
            if (olderCursor is not null) olderCursor = "w." + window.Token + "." + olderCursor;
            else if (window.NextSource is not null) olderCursor = "w." + window.Token;
        }
        var page = new TimelinePage(1, entry.ThreadId, entry.TurnId, events, olderCursor, entry.Partial, "", entry.At) { Grouped = true, GroupId = groupId };
        // Anonymous data retains the legacy revision object's conditional field order.
        var data = new Dictionary<string, object?> { ["schemaVersion"] = 1, ["threadId"] = entry.ThreadId, ["turnId"] = entry.TurnId, ["events"] = events, ["olderCursor"] = olderCursor, ["truncated"] = page.Truncated, ["grouped"] = true }; if (groupId is not null) data["groupId"] = groupId;
        return page with { Revision = Revision(data) };
    }
    public static ApiFault Unavailable() => new(503, "history_index_unavailable", "This history group could not be prepared. Open it to retry.", true);
    public static ApiFault Changed(string message) => new(409, "group_changed", message, true);
}
