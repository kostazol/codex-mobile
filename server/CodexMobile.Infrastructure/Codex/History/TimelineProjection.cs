using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.History;
using CodexMobile.Infrastructure.Codex.Catalog;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.History;

public static class TimelineProjection
{
    private static ApiFault Budget(string message) => new(502, "source_budget_exceeded", message);
    private static int Length(string value) => Encoding.UTF8.GetByteCount(value);
    public static string? Cursor(string threadId, string turnId, string? cursor)
    {
        if (string.IsNullOrEmpty(cursor)) return null;
        try
        {
            var value = Decode(cursor); var next = Text(Field(value, "cursor"));
            if (Text(Field(value, "threadId")) != threadId || Text(Field(value, "turnId")) != turnId || next is null || next.Length is 0 or > 2400) throw new InvalidDataException();
            return next;
        }
        catch { throw new ApiFault(400, "invalid_cursor", "This event cursor belongs to another chat or turn, or is invalid."); }
    }
    private static string? EncodeCursor(string threadId, string turnId, JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return null;
        var cursor = Text(value); if (cursor is null || cursor.Length is 0 or > 2400) throw Budget("The source event cursor exceeded its mobile budget.");
        var result = Encode(new { threadId, turnId, cursor }); if (result.Length > 4096) throw Budget("The event cursor exceeded its mobile budget."); return result;
    }
    public static string? TaskLabel(JsonElement path)
    {
        var text = Text(path); if (text is null || Trim(text).Length == 0) return null;
        var leaf = text.Split('/').LastOrDefault(part => part.Length > 0); if (leaf is null) return null;
        leaf = Regex.Replace(leaf, "[_-]+", " ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)); leaf = Trim(Regex.Replace(leaf, "[" + LiveActivityProjection.White + "]+", " ", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));
        return leaf.Length > 0 ? Clip(LegacyText.UpperFirstUnit(leaf), 160) : null;
    }
    public static TimelinePage Project(string threadId, string turnId, JsonElement[] rows, JsonElement cursor, SubagentSummary[] agents, AttachmentContext? context, long now)
    {
        if (rows.Length > 30 || 2L + rows.Sum(row => (long)NativeReadJson.Bytes(row)) + Math.Max(0, rows.Length - 1) > 4 * 1024 * 1024) throw Budget("Turn events exceeded their source budget.");
        ValidateTurnScope(turnId, rows);
        var events = new List<TimelineEvent>(); var seen = new HashSet<string>(StringComparer.Ordinal); var truncated = false;
        var sourceEventKinds = ImmutableDictionary.CreateBuilder<string, TimelineSourceEventKind>(StringComparer.Ordinal);
        void Add(TimelineEvent value, TimelineSourceEventKind? sourceKind = null)
        {
            if (seen.Contains(value.Id)) return;
            if (events.Count >= 60) { truncated = true; return; }
            seen.Add(value.Id);
            events.Add(value);
            if (sourceKind.HasValue) sourceEventKinds.Add(value.Id, sourceKind.Value);
        }
        for (var position = 0; position < rows.Length; position++)
        {
            var entry = rows[position];
            var item = LiveActivityProjection.Item(entry); var itemId = Text(Field(item, "id")); if (!LiveActivityProjection.SourceId(itemId)) { truncated = true; continue; }
            var type = Text(Field(item, "type"));
            if (type is "userMessage" or "agentMessage" || type == "steeringUserMessage" && Text(Field(item, "status")) == "accepted")
            {
                var serverId = Text(Field(item, "serverUserMessageId")); var id = type == "steeringUserMessage" && LiveActivityProjection.SourceId(serverId) ? serverId! : itemId!;
                var message = MessageProjection.Project(item, id, context);
                truncated |= message.Truncated || message.AttachmentsTruncated == true;
                var phase = type == "agentMessage" ? Text(Field(item, "phase")) : null;
                TimelineSourceEventKind? sourceKind = phase switch
                {
                    "final_answer" => TimelineSourceEventKind.FinalAnswer,
                    "commentary" or "partial_answer" => TimelineSourceEventKind.NonFinalAssistantMessage,
                    _ => null
                };
                Add(new(id, "message") { Message = message }, sourceKind);
                continue;
            }
            if (type is "subAgentActivity" or "collabAgentToolCall")
            {
                var source = LiveActivityProjection.Events([entry]); var capacity = Math.Max(1, 60 - events.Count - (rows.Length - position - 1)); truncated |= source.Truncated || source.Events.Count > capacity;
                if (source.Events.Count > 0)
                {
                    foreach (var (childId, value) in source.Events.Take(capacity))
                    {
                        var agent = agents.FirstOrDefault(agent => agent.Id == childId && agent.ParentThreadId == threadId);
                        var title = TaskLabel(type == "subAgentActivity" ? Field(item, "agentPath") : default) ?? (agent?.AgentPath is { } path ? TaskLabel(JsonSerializer.SerializeToElement(path, ApiJson.Wire)) : null) ?? agent?.Title;
                        if (string.IsNullOrEmpty(title)) title = "Agent";
                        var id = source.Events.Count == 1 ? itemId! : itemId + ":" + childId;
                        TimelineSourceEventKind? sourceKind = value.Event is "completed" or "interrupted" ? TimelineSourceEventKind.TerminalSubagent : null;
                        if (agent is not null) Add(new(id, "subagent") { Participant = new(value.EventId, value.Event, agent with { Title = title }) }, sourceKind);
                        else Add(new(id, "activity") { Activity = new(id, "tool", Clip(title + " · " + char.ToUpperInvariant(value.Event[0]) + value.Event[1..], 200), "Child chat link unavailable.", value.Event == "completed" ? "completed" : value.Event == "interrupted" ? "failed" : "unknown", false) }, sourceKind);
                    }
                    continue;
                }
            }
            var projected = ActivityProjection.Project([entry], 1, null, 2048, context);
            if (projected.Items.FirstOrDefault() is { } activity) { truncated |= projected.Truncated; Add(new(itemId!, "activity") { Activity = activity }); }
            else if (!(type is "reasoning" or "steeringUserMessage" || Text(Field(item, "tool")) == "update_running_summary")) truncated = true;
        }
        var next = EncodeCursor(threadId, turnId, cursor);
        object Data() => new { schemaVersion = 1, threadId, turnId, events, olderCursor = next, truncated };
        int Bytes() => JsonSerializer.SerializeToUtf8Bytes(Data(), ApiJson.Wire).Length;
        while (Bytes() > 130000)
        {
            var reduced = false;
            for (var index = 0; index < events.Count; index++)
            {
                var value = events[index];
                if (value.Activity is { } activity && Length(activity.Text) > 128) { value = value with { Activity = activity with { Text = Clip(activity.Text, Length(activity.Text) / 2), Truncated = true } }; reduced = true; }
                events[index] = value;
            }
            if (!reduced) break; truncated = true;
        }
        if (Bytes() > HistoryReadLimits.ResponseBytes) throw Budget("Turn events exceeded their response budget; no message was shortened.");
        return new(1, threadId, turnId, events.ToArray(), next, truncated, Revision(Data()), now) { SourceEventKinds = sourceEventKinds.ToImmutable() };
    }
    public static void ValidateTurnScope(string turnId, JsonElement[] rows)
    {
        foreach (var row in rows)
        {
            var turn = Field(row, "turnId");
            if (turn.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) && Text(turn) != turnId) throw new ApiFault(502, "timeline_source_invalid", "Codex supplied an event from another turn.");
        }
    }
}
