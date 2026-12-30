using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Tests;

// Current history rules supersede the legacy truncation results below. Keep the
// pinned oracle and every other field and assertion intact.
internal static class CompleteHistoryExpectations
{
    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, ApiJson.Wire);
    private static string Revision<T>(T value) => LegacyJson.Revision(JsonSerializer.SerializeToElement(value, ApiJson.Wire));
    public static string Read(JsonElement row)
    {
        var json = row.GetProperty("expectedJson").Deserialize<string>(ApiJson.Wire)!;
        var name = row.GetProperty("name").GetString();
        if (name == "message-20" && row.GetProperty("kind").GetString() == "message")
        {
            var expected = JsonSerializer.Deserialize<HistoryMessage>(json, ApiJson.Wire)!;
            if (!expected.Truncated || expected.AttachmentsTruncated != true)
                throw new InvalidOperationException("The frozen attachment overflow fixture changed.");
            return Serialize(expected with { Truncated = false });
        }
        if (name == "page-budget")
        {
            var expected = JsonSerializer.Deserialize<HistoryPage>(json, ApiJson.Wire)!;
            var turns = row.GetProperty("input").GetProperty("turns").Deserialize<HistoryTurn[]>(ApiJson.Wire)!
                .Select(turn => turn with { Activity = [], ActivityTruncated = true }).ToArray();
            return Serialize(expected with { Turns = turns, Revision = Revision(new { id = expected.ThreadId, turns, nextCursor = expected.NextCursor }) });
        }
        if (name == "utf16-and-long-summary")
        {
            var expected = JsonSerializer.Deserialize<HistoryPage>(json, ApiJson.Wire)!;
            var text = row.GetProperty("response").GetProperty("data")[0].GetProperty("items")[1].GetProperty("text").Deserialize<string>(ApiJson.Wire)!;
            var turn = expected.Turns.Single(); var messages = turn.Messages.Select(message => message.Role == "assistant" ? message with { Text = text, Truncated = false } : message).ToArray();
            var turns = new[] { turn with { Messages = messages, Truncated = false } };
            return Serialize(expected with { Turns = turns, Truncated = false, Revision = Revision(new { id = expected.ThreadId, turns, nextCursor = expected.NextCursor }) });
        }
        if (row.TryGetProperty("kind", out var kind) && kind.GetString() == "timeline")
        {
            var rows = row.GetProperty("input").GetProperty("rows");
            if (rows.GetArrayLength() == 30 && rows.EnumerateArray().All(value => value.TryGetProperty("item", out var item) && item.GetProperty("type").GetString() == "agentMessage" && item.GetProperty("text").GetString() == new string('\u0001', 8192)))
            {
                var expected = JsonSerializer.Deserialize<TimelinePage>(json, ApiJson.Wire)!;
                var events = expected.Events.Select(value => value with { Message = value.Message! with { Text = new string('\u0001', 8192), Truncated = false } }).ToArray();
                return Timeline(expected with { Events = events, Truncated = false });
            }
        }
        return json;
    }
    public static string Read(JsonElement row, JsonElement response)
    {
        var json = response.GetProperty("expectedJson").Deserialize<string>(ApiJson.Wire)!;
        if (row.GetProperty("name").GetString() != "large-persistent-message") return json;
        var expected = JsonSerializer.Deserialize<TimelinePage>(json, ApiJson.Wire)!;
        var text = row.GetProperty("events")[0].GetProperty("message").GetProperty("text").GetString()!;
        var events = expected.Events.Select(value => value with { Message = value.Message! with { Text = text, Truncated = false } }).ToArray();
        return Timeline(expected with { Events = events, Truncated = false });
    }
    public static TimelinePage SourceEvents(JsonElement row, string turn, string? cursor)
    {
        var page = row.GetProperty("eventPages").GetProperty(turn)[cursor == "p1" ? 1 : 0].Deserialize<TimelinePage>(ApiJson.Wire)!;
        if (row.GetProperty("name").GetString() == "oversized-events-have-readable-retry-outline")
            page = page with { Events = [page.Events[0] with { Message = page.Events[0].Message! with { Text = new string('x', CodexMobile.Core.History.HistoryReadLimits.ResponseBytes) } }] };
        return page;
    }
    public static string ReadLazy(JsonElement row, JsonElement step)
    {
        var json = ReadLazyEnvelope(row, step);
        if (step.GetProperty("op").GetString() != "history") return json;

        // The frozen index included observation times in the history validator.
        // Verify that baseline before changing only the expected revision. The
        // actual timestamps and all other fields still match the oracle exactly.
        var page = JsonNode.Parse(json)!.AsObject();
        var turns = page["turns"]!.DeepClone().AsArray();
        string Digest() => Revision(new { id = page["threadId"], turns, nextCursor = page["nextCursor"] });
        if (page["revision"]!.GetValue<string>() != Digest())
            throw new InvalidOperationException("The legacy history revision no longer describes the expected envelope.");
        foreach (var turn in turns)
            if (turn?["outline"] is JsonObject outline) outline["observedAt"] = 0;
        page["revision"] = Digest();
        return page.ToJsonString();
    }

    private static string ReadLazyEnvelope(JsonElement row, JsonElement step)
    {
        var json = step.GetProperty("expectedJson").Deserialize<string>(ApiJson.Wire)!;
        if (row.GetProperty("name").GetString() != "many-turn-envelope-clips-shared-message-copies") return json;
        TimelinePage Outline(string turn) => JsonSerializer.Deserialize<TimelinePage>(Timeline(SourceEvents(row, turn, null) with { Grouped = true }), ApiJson.Wire)!;
        if (step.GetProperty("op").GetString() == "outline") return Serialize(Outline(step.GetProperty("turnId").GetString()!));
        var expected = JsonSerializer.Deserialize<HistoryPage>(json, ApiJson.Wire)!;
        var turns = expected.Turns.Select(turn =>
        {
            var outline = Outline(turn.Id);
            return turn with { Outline = outline, Messages = outline.Events.Select(value => value.Message!).ToArray() };
        }).ToArray();
        return Serialize(expected with { Turns = turns, Revision = Revision(new { id = expected.ThreadId, turns, nextCursor = expected.NextCursor }) });
    }
    private static string Timeline(TimelinePage page)
    {
        var data = new Dictionary<string, object?> { ["schemaVersion"] = page.SchemaVersion, ["threadId"] = page.ThreadId, ["turnId"] = page.TurnId, ["events"] = page.Events, ["olderCursor"] = page.OlderCursor, ["truncated"] = page.Truncated };
        if (page.Grouped is not null) data["grouped"] = page.Grouped;
        if (page.GroupId is not null) data["groupId"] = page.GroupId;
        return Serialize(page with { Revision = Revision(data) });
    }
}
