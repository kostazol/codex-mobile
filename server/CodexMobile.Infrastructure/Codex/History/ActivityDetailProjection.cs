using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.History;

/// <summary>Explicit inspection exposes selected published command/output text, never arbitrary arguments.</summary>
public static class ActivityDetailProjection
{
    private static int Length(string value) => Encoding.UTF8.GetByteCount(value);
    private static object Data(ActivityDetail value) => new { value.SchemaVersion, value.ThreadId, value.TurnId, value.ItemId, value.Kind, value.Title, value.Status, value.Command, value.Output, value.ExitCode, value.Truncated, value.Available, value.UnavailableReason };
    public static ActivityDetail Project(string threadId, string turnId, string itemId, JsonElement entry, string? turnStatus, long now)
    {
        var detail = new ActivityDetail(1, threadId, turnId, itemId, "tool", "Tool", "unknown", null, null, null, false, false, "This item is outside the available detail window.", "", now);
        ActivityDetail Finish() => detail with { Revision = Revision(Data(detail)) };
        var nested = Field(entry, "item"); var item = UsageProjection.Truthy(nested) ? nested : entry;
        if (Text(Field(item, "id")) != itemId) return Finish();
        var projected = ActivityProjection.Project([entry], 1, turnStatus).Items.FirstOrDefault(); if (projected is null || projected.Kind != "tool") return Finish();
        detail = detail with { Title = Clip(projected.Title, 256), Status = projected.Status };
        string Bounded(string value, int limit) { detail = detail with { Truncated = detail.Truncated || Length(value) > limit }; return Clip(value, limit); }
        string? TextBlocks(JsonElement values, string allowed)
        {
            if (values.ValueKind != JsonValueKind.Array) return null; var parts = new List<string>(); var used = 0; var array = values.EnumerateArray().ToArray();
            for (var index = 0; index < array.Length; index++)
            {
                var value = array[index]; if (Text(Field(value, "type")) != allowed || Text(Field(value, "text")) is not { } text) continue;
                var remaining = 32768 - used - (parts.Count > 0 ? 2 : 0);
                if (remaining <= 0) { detail = detail with { Truncated = true }; break; }
                var part = Bounded(text, remaining); parts.Add(part); used += Length(part) + (parts.Count > 1 ? 2 : 0);
                if (parts.Count >= 64) { detail = detail with { Truncated = detail.Truncated || index + 1 < array.Length }; break; }
            }
            return parts.Count == 0 ? null : string.Join("\n\n", parts);
        }
        switch (Text(Field(item, "type")))
        {
            case "commandExecution":
                if (Text(Field(item, "command")) is { } command) { var value = Bounded(command, 12288); detail = detail with { Command = value }; }
                if (Text(Field(item, "aggregatedOutput")) is { } output) { var value = Bounded(output, 32768); detail = detail with { Output = value }; }
                var exit = Field(item, "exitCode");
                if (exit.ValueKind == JsonValueKind.Number && exit.TryGetDouble(out var code) && double.IsInteger(code) && code >= int.MinValue && code <= int.MaxValue) detail = detail with { ExitCode = (int)code };
                break;
            case "mcpToolCall":
                var result = Field(item, "result"); var blocks = TextBlocks(Field(result, "content"), "text");
                if (blocks is null && Text(Field(Field(item, "error"), "message")) is { } error) blocks = Bounded(error, 32768);
                detail = detail with { Output = blocks, Status = UsageProjection.Truthy(Field(item, "error")) || Field(result, "isError").ValueKind == JsonValueKind.True ? "failed" : detail.Status };
                break;
            case "dynamicToolCall":
                var content = TextBlocks(Field(item, "contentItems"), "inputText"); detail = detail with { Output = content, Status = Field(item, "success").ValueKind == JsonValueKind.False ? "failed" : detail.Status };
                break;
            case "fileChange":
                var changes = Field(item, "changes"); var rows = changes.ValueKind == JsonValueKind.Array ? changes.EnumerateArray().ToArray() : [];
                detail = detail with { Truncated = detail.Truncated || rows.Length > 32 };
                var diffs = rows.Take(32).Where(row => Text(Field(row, "diff")) is not null).Select(row => new { type = "text", text = (Text(Field(row, "path")) is { } path ? Clip(path, 1024) + "\n" : "") + Clip(Text(Field(row, "diff"))!, 32768) }).ToArray();
                var combined = TextBlocks(JsonSerializer.SerializeToElement(diffs, ApiJson.Wire), "text");
                detail = detail with { Output = combined, Truncated = detail.Truncated || rows.Any(row => Text(Field(row, "diff")) is { } diff && Length(diff) > 32768 || Text(Field(row, "path")) is { } path && Length(path) > 1024) };
                break;
        }
        var available = detail.Command is not null || detail.Output is not null;
        detail = detail with { Available = available, UnavailableReason = available ? null : "The source has no readable command or output for this item." };
        while (JsonSerializer.SerializeToUtf8Bytes(detail, ApiJson.Wire).Length > 65000 && (detail.Command is { Length: > 0 } || detail.Output is { Length: > 0 }))
            detail = detail with { Command = detail.Command is { Length: > 0 } cmd ? Clip(cmd, Length(cmd) / 2) : detail.Command, Output = detail.Output is { Length: > 0 } body ? Clip(body, Length(body) / 2) : detail.Output, Truncated = true };
        return Finish();
    }
}
