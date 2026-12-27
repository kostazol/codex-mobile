using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.History;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.History;

public static class HistoryProjection
{
    private static readonly object MissingKey = new(), NullKey = new();
    private static object Key(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => Text(value)!, JsonValueKind.Number => value.GetDouble(), JsonValueKind.True => true, JsonValueKind.False => false,
        JsonValueKind.Null => NullKey, JsonValueKind.Undefined => MissingKey, _ => value
    };
    internal static object ItemKey(JsonElement item) => Key(Field(item, "id"));
    public static HistoryTurn Turn(JsonElement turn, AttachmentContext? context = null, JsonElement[]? itemOverride = null, bool editable = false)
    {
        var source = Field(turn, "items"); if (UsageProjection.Truthy(source) && source.ValueKind != JsonValueKind.Array) throw new ApiFault(502, "history_source_invalid", "The source supplied unavailable turn items.");
        var items = itemOverride ?? (source.ValueKind == JsonValueKind.Array ? source.EnumerateArray().ToArray() : []); var messages = new List<JsonElement>(); var positions = new Dictionary<object, int>();
        foreach (var item in items)
        {
            var type = Text(Field(item, "type")); if (type is not ("userMessage" or "agentMessage") && !(type == "steeringUserMessage" && Text(Field(item, "status")) == "accepted")) continue;
            var serverId = Field(item, "serverUserMessageId"); var key = Key(type == "steeringUserMessage" && UsageProjection.Truthy(serverId) ? serverId : Field(item, "id"));
            if (positions.TryGetValue(key, out var position)) messages[position] = item; else { positions[key] = messages.Count; messages.Add(item); }
        }
        var selected = messages;
        if (messages.Count > 4)
        {
            var first = messages.FindIndex(item => Text(Field(item, "type")) != "agentMessage"); var last = messages.FindLastIndex(item => Text(Field(item, "type")) != "agentMessage"); var keep = new HashSet<int>();
            if (first >= 0) keep.Add(first); if (last >= 0) keep.Add(last);
            for (var index = messages.Count - 1; index >= 0 && keep.Count < 4; index--) keep.Add(index);
            selected = messages.Where((_, index) => keep.Contains(index)).ToList();
        }
        // The native summary explicitly selects the first user input. An item
        // obtained from the clipped descending tail alone cannot prove this.
        var editableStart = editable && NativeEditInput.Terminal(turn) && Text(Field(turn, "itemsView")) is "summary" or "full" &&
            source.ValueKind == JsonValueKind.Array && source.GetArrayLength() > 0 && NativeEditInput.TryRead(source[0], out _)
            ? Text(Field(source[0], "id")) : null;
        var projected = selected.Select((item, index) =>
        {
            var message = MessageProjection.Project(item, String(Field(turn, "id")) + "-" + index, context);
            return editableStart == message.Id && NativeEditInput.TryRead(item, out _) &&
                !message.Truncated && message.AttachmentsTruncated != true ? message with { EditableStart = true } : message;
        }).ToArray();
        var activity = ActivityProjection.Project(items, 2, Text(Field(turn, "status")), 1024, context); var start = Field(turn, "startedAt");
        return new(String(Field(turn, "id")), String(Field(turn, "status")), start.ValueKind == JsonValueKind.Number ? start.GetDouble() * 1000 : null, projected, items.Length != selected.Count || projected.Any(message => message.Truncated || message.AttachmentsTruncated == true))
        { Activity = activity.Items, ActivityTruncated = activity.Truncated };
    }
    private static int Bytes(object value) => JsonSerializer.SerializeToUtf8Bytes(value, ApiJson.Wire).Length;
    internal static HistoryPage WithSettings(HistoryPage page, IReadOnlyDictionary<string, HistoryTurnSettings?> observations)
    {
        var turns = page.Turns.Select(turn => observations.GetValueOrDefault(turn.Id) is { } settings
            ? turn with { Settings = settings } : turn).ToArray();
        if (turns.All(turn => turn.Settings is null)) return page;
        // Supplemental evidence must never displace original messages or activity.
        var result = page with { Turns = turns, Revision = Revision(new { id = page.ThreadId, turns, nextCursor = page.NextCursor }) };
        return Bytes(result) > HistoryReadLimits.ResponseBytes ? page : result;
    }
    public static HistoryPage Page(string id, HistoryTurn[] turns, string? nextCursor, long now)
    {
        var selected = turns.ToArray();
        var page = new HistoryPage(1, id, selected, nextCursor, Revision(new { id, turns, nextCursor }), now,
            turns.Any(turn => turn.Truncated || turn.ActivityTruncated == true || turn.Messages.Any(message => message.Truncated || message.AttachmentsTruncated == true)));
        if (Bytes(page) <= 131072) return page;
        for (var index = 0; index < turns.Length && Bytes(page) > 131072; index++) if (turns[index].Activity is { Length: > 0 })
        { selected[index] = turns[index] with { Activity = [], ActivityTruncated = true }; page = page with { Truncated = true }; }
        if (Bytes(page) > HistoryReadLimits.ResponseBytes) throw new ApiFault(502, "source_budget_exceeded", "History exceeded its response budget; no message was shortened.");
        return page with { Revision = Revision(new { id, turns = selected, nextCursor }) };
    }
}
