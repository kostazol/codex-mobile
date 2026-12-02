using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodexMobile.Contracts;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.History;

public sealed record ParticipantEvent(string EventId, string Event);
public sealed record ParticipantEventsResult(Dictionary<string, ParticipantEvent> Events, bool Truncated);
public sealed record ParticipantsResult(ActivityParticipant[] Participants, bool ParticipantsTruncated);

public static class LiveActivityProjection
{
    internal const string White = @"\u0009-\u000d\u0020\u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff";
    internal static JsonElement Item(JsonElement row) { var item = Field(row, "item"); return UsageProjection.Truthy(item) ? item : row; }
    internal static bool SourceId(string? value) => value is { Length: > 0 and <= 512 };
    private static string Replace(string value, string pattern, string replacement) => Regex.Replace(value, pattern, replacement, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    public static ActivityProgress? Progress(JsonElement[] rows)
    {
        foreach (var row in rows.Reverse())
        {
            var item = Item(row); var id = Text(Field(item, "id")); var summary = Field(item, "summary");
            if (Text(Field(item, "type")) != "reasoning" || !SourceId(id) || summary.ValueKind != JsonValueKind.Array) continue;
            var parts = summary.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String).Select(value => Text(value)!).Where(value => Trim(value).Length > 0).ToArray();
            if (parts.Length == 0) continue;
            var source = string.Join("\n\n", parts.Select((part, index) => index == 0 && parts.Length > 1 && !part.StartsWith("**", StringComparison.Ordinal) ? "**" + part + "**" : part));
            var lines = Regex.Split(source, "\\r?\\n", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)).Select(Trim).Where(line => line.Length > 0 && !line.StartsWith("<!--", StringComparison.Ordinal)).ToArray();
            var headings = new List<string>();
            foreach (var line in lines)
            {
                var match = Regex.Match(line, "^#{1,6}[" + White + "]+([^\\r\\n\\u2028\\u2029]+?)[" + White + "]*#*$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                if (!match.Success) match = Regex.Match(line, @"^\*\*([^\r\n\u2028\u2029]+)\*\*$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                if (match.Success && match.Groups[1].Value.Length > 0) headings.Add(match.Groups[1].Value);
            }
            var selected = headings.LastOrDefault() ?? (parts.Length > 1 ? lines.FirstOrDefault() : lines.LastOrDefault()); if (string.IsNullOrEmpty(selected)) continue;
            var text = Replace(selected, @"!?(?:\[([^\]]*)\])\([^)]*\)", "$1"); text = Replace(text, @"<[^>]*>", ""); text = Replace(text, "[*_`~]", ""); text = Trim(Replace(text, "[" + White + "]+", " "));
            if (text.Length == 0) continue;
            return new(id!, Clip(text, 240), Encoding.UTF8.GetByteCount(text) > 240);
        }
        return null;
    }
    public static ParticipantEventsResult Events(JsonElement[] rows)
    {
        var events = new Dictionary<string, ParticipantEvent>(StringComparer.Ordinal); var truncated = false;
        foreach (var row in rows)
        {
            var item = Item(row); var id = Text(Field(item, "id")); if (!SourceId(id)) continue;
            var type = Text(Field(item, "type"));
            if (type == "subAgentActivity" && Text(Field(item, "agentThreadId")) is { } threadId)
            {
                var kind = Text(Field(item, "kind")); var state = kind == "interacted" ? "updated" : kind is "started" or "completed" or "interrupted" ? kind : "unknown";
                events[threadId] = new(id!, state);
            }
            else if (type == "collabAgentToolCall" && Field(item, "receiverThreadIds") is { ValueKind: JsonValueKind.Array } receivers)
            {
                truncated |= receivers.GetArrayLength() > 20;
                foreach (var receiver in receivers.EnumerateArray().Take(20))
                {
                    if (Text(receiver) is not { } child) continue;
                    var state = Text(Field(Field(Field(item, "agentsStates"), child), "status")); var tool = Text(Field(item, "tool"));
                    var kind = state == "completed" ? "completed" : state is "interrupted" or "errored" or "shutdown" or "notFound" || tool is "interruptAgent" or "closeAgent" ? "interrupted" : tool == "spawnAgent" ? "started" : tool is "sendInput" or "resumeAgent" or "sendMessage" or "followupTask" ? "updated" : "unknown";
                    events[child] = new(id!, kind);
                }
            }
        }
        return new(events, truncated);
    }
    public static ParticipantsResult Participants(JsonElement[] rows, SubagentSummary[] agents, string parentId)
    {
        var source = Events(rows); var participants = new List<ActivityParticipant>(); var incomplete = source.Truncated;
        foreach (var (id, value) in source.Events)
        {
            var agent = agents.FirstOrDefault(agent => agent.Id == id && agent.ParentThreadId == parentId);
            if (agent is null) { incomplete = true; continue; }
            participants.Add(new(agent, value.EventId, value.Event));
        }
        return new(participants.TakeLast(20).ToArray(), incomplete || participants.Count > 20);
    }
}
