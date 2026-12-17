using System.Text.Json;
using CodexMobile.Contracts;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Composer;

/// <summary>Only a small projection of the named turn's visible text reaches cold prediction.</summary>
internal static class NativePredictionHistory
{
    private const int PageLimit = 12;
    private const int PageBytes = 256 * 1024;

    internal static async Task<string?> ReadAsync(NativeSourceContext context, string id, string turnId, NativeReadScope scope, CancellationToken ct)
    {
        var tail = await ReadPage("desc").ConfigureAwait(false);
        if (tail is null) return null;
        var assistant = tail.Where(item => Text(Field(item, "type")) == "agentMessage" &&
            Text(Field(item, "phase")) is null or "final_answer")
            .Select(item => Text(Field(item, "text"))).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));
        if (assistant is null) return null;
        var user = LastUserText(tail);
        if (user is null)
        {
            var head = await ReadPage("asc").ConfigureAwait(false);
            if (head is null) return null;
            user = LastUserText(head.Reverse());
        }
        return JsonSerializer.Serialize(new { user, assistant = Clip(assistant.Trim(), 4096) }, ApiJson.Wire);

        async Task<JsonElement[]?> ReadPage(string direction)
        {
            var response = await context.ReadAsync(scope, "thread/items/list",
                new { threadId = id, turnId, limit = PageLimit, sortDirection = direction }, ct).ConfigureAwait(false);
            var data = Field(response, "data");
            if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > PageLimit || Bytes(response) > PageBytes) return null;
            var rows = data.EnumerateArray().ToArray();
            if (rows.Any(row => Text(Field(row, "turnId")) != turnId)) return null;
            return rows.Select(row => Field(row, "item")).ToArray();
        }
    }

    private static string? LastUserText(IEnumerable<JsonElement> items)
    {
        foreach (var item in items)
        {
            var type = Text(Field(item, "type"));
            if (type != "userMessage" && !(type == "steeringUserMessage" && Text(Field(item, "status")) == "accepted")) continue;
            var content = Field(item, "content");
            if (content.ValueKind != JsonValueKind.Array) continue;
            var parts = content.EnumerateArray().ToArray();
            var text = string.Join("\n", parts.Where(part => Text(Field(part, "type")) == "text")
                .Select(part => Text(Field(part, "text"))).OfType<string>()
                .Where(value => !parts.Any(attachment => IsAttachmentLabel(attachment, value)))
                .Take(4).Select(value => Clip(value, 2048))).Trim();
            if (text.Length != 0) return Clip(text, 2048);
        }
        return null;
    }

    private static bool IsAttachmentLabel(JsonElement part, string text) => Text(Field(part, "type")) == "mention" &&
        Text(Field(part, "name")) is { } name && Text(Field(part, "path")) is { } path && text == $"Attached file: {name}\n{path}";
}
