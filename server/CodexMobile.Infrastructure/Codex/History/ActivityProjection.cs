using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.History;

public sealed record ActivityProjectionResult(ActivityItem[] Items, bool Truncated);

/// <summary>Published reasoning summaries and selected tool metadata only; never raw reasoning/arguments.</summary>
public static class ActivityProjection
{
    private static string State(JsonElement value) => Text(value) == "inProgress" ? "running" : String(value) switch
    { "completed" or "success" => "completed", "failed" or "declined" or "interrupted" or "errored" => "failed", _ => "unknown" };
    public static TurnFailure? Failure(JsonElement turn)
    {
        var id = Text(Field(turn, "id")); if (Text(Field(turn, "status")) != "failed" || id is null || !Identifier(id)) return null;
        return new(id, Text(Field(Field(turn, "error"), "codexErrorInfo")) switch { "serverOverloaded" => "capacity", "usageLimitExceeded" => "usage_limit", _ => "failed" });
    }
    public static ActivityProjectionResult Project(JsonElement[] native, int limit = 20, string? turnStatus = null, int textBytes = 2048, AttachmentContext? context = null)
    {
        var items = new List<ActivityItem>(); var positions = new Dictionary<string, int>(StringComparer.Ordinal); var omitted = false;
        foreach (var entry in native)
        {
            var nested = Field(entry, "item"); var item = UsageProjection.Truthy(nested) ? nested : entry; var id = Text(Field(item, "id")); if (id is null) continue;
            var kind = "tool"; var title = ""; var text = ""; var status = State(Field(item, "status")); var type = Text(Field(item, "type"));
            string Fallback(string property) => String(UsageProjection.Truthy(Field(item, property)) ? Field(item, property) : JsonSerializer.SerializeToElement(""));
            string Label(string first, string second) => string.Join(" / ", new[] { Text(Field(item, first)), Text(Field(item, second)) }.OfType<string>());
            switch (type)
            {
                case "reasoning":
                    kind = "reasoning"; title = "Reasoning summary"; var summary = Field(item, "summary"); text = summary.ValueKind == JsonValueKind.Array ? string.Join("\n\n", summary.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String).Select(value => Text(value)!)) : "";
                    if (text.Length == 0) continue; status = turnStatus == "completed" ? "completed" : "unknown"; break;
                case "plan": kind = "plan"; title = "Plan"; text = Fallback("text"); status = turnStatus == "completed" ? "completed" : "unknown"; break;
                case "commandExecution": title = "Terminal"; text = Fallback("command"); break;
                case "imageView":
                    title = "Viewed an image"; status = Field(entry, "completedAtMs").ValueKind == JsonValueKind.Number || turnStatus == "completed" ? "completed" : Field(entry, "startedAtMs").ValueKind == JsonValueKind.Number && turnStatus == "inProgress" ? "running" : "unknown"; break;
                case "sleep":
                    title = "Clock"; var duration = Field(item, "durationMs"); text = duration.ValueKind == JsonValueKind.Number && duration.TryGetDouble(out var number) && double.IsFinite(number) && number >= 0 ? "Waiting " + String(duration) + " ms" : "Waiting";
                    if (Field(entry, "completedAtMs").ValueKind == JsonValueKind.Number) status = "completed"; else if (Field(entry, "startedAtMs").ValueKind == JsonValueKind.Number && turnStatus == "inProgress") status = "running"; break;
                case "mcpToolCall": title = Label("server", "tool"); break;
                case "dynamicToolCall": title = Label("namespace", "tool"); break;
                case "webSearch": title = "Web search"; text = Fallback("query"); break;
                case "fileChange":
                    title = "File changes"; var changes = Field(item, "changes");
                    if (changes.ValueKind == JsonValueKind.Array) { omitted |= changes.GetArrayLength() > 8; text = string.Join("\n", changes.EnumerateArray().Take(8).Select(change => String(UsageProjection.Truthy(Field(change, "path")) ? Field(change, "path") : JsonSerializer.SerializeToElement("")))); } break;
                case "collabAgentToolCall": title = "Agent · " + (UsageProjection.Truthy(Field(item, "tool")) ? String(Field(item, "tool")) : "activity"); break;
                case "subAgentActivity": title = "Agent · " + (UsageProjection.Truthy(Field(item, "kind")) ? String(Field(item, "kind")) : "activity"); break;
                default: continue;
            }
            if (Text(Field(item, "tool")) == "update_running_summary") continue;
            var projected = new ActivityItem(id, kind, Clip(title, 160), Clip(text, textBytes), status, Encoding.UTF8.GetByteCount(title) > 160 || Encoding.UTF8.GetByteCount(text) > textBytes)
            { Groupable = type is "mcpToolCall" or "dynamicToolCall" ? true : null, Image = type == "imageView" ? MessageMedia.SourceAttachments(item, context).FirstOrDefault()?.Descriptor : null };
            if (positions.TryGetValue(id, out var position)) items[position] = projected; else { positions[id] = items.Count; items.Add(projected); }
        }
        var selected = limit > 0 ? items.TakeLast(limit).ToArray() : limit == 0 ? items.ToArray() : items.Skip(-limit).ToArray();
        return new(selected, omitted || items.Count > limit || items.Any(item => item.Truncated));
    }
}
