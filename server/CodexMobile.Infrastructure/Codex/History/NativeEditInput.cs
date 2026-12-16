using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Infrastructure.Codex.Composer;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.History;

internal static class NativeEditInput
{
    internal static bool Terminal(JsonElement turn) => Text(Field(turn, "status")) is "completed" or "failed" or "interrupted";

    internal static bool SupportedThread(JsonElement thread) =>
        Field(thread, "ephemeral").ValueKind == JsonValueKind.False && Text(Field(thread, "historyMode")) == "paginated";

    internal static bool TryRead(JsonElement item, out JsonElement content)
    {
        content = Field(item, "content");
        if (Text(Field(item, "type")) != "userMessage" || !LiveActivityProjection.SourceId(Text(Field(item, "id"))) ||
            content.ValueKind != JsonValueKind.Array || content.GetArrayLength() is < 1 or > 9)
            return false;
        var first = content[0];
        if (Text(Field(first, "type")) != "text" || Text(Field(first, "text")) is not { Length: > 0 and <= 32000 } text ||
            Trim(text).Length == 0 || text.EnumerateRunes().Take(16001).Count() > 16000 || AttachmentText.HasEnvelopeStart(text) ||
            !Only(first, "type", "text", "text_elements", "textElements") ||
            !EmptyElements(Field(first, "text_elements")) || !EmptyElements(Field(first, "textElements")))
            return false;
        return content.EnumerateArray().Skip(1).All(Image);
    }

    internal static JsonArray Replace(JsonElement content, string text)
    {
        var replacement = (JsonArray)NativeJson.Own(content)!;
        replacement[0] = NativeMessageInput.TextInput(text);
        return replacement;
    }

    private static bool EmptyElements(JsonElement value) =>
        value.ValueKind == JsonValueKind.Undefined || value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0;

    private static bool Only(JsonElement value, params string[] keys) => value.ValueKind == JsonValueKind.Object &&
        value.EnumerateObject().All(property => keys.Contains(property.Name, StringComparer.Ordinal));

    private static bool Image(JsonElement value)
    {
        var detail = Field(value, "detail");
        if (detail.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) && Text(detail) is not ("auto" or "low" or "high" or "original"))
            return false;
        return Text(Field(value, "type")) switch
        {
            "localImage" => Only(value, "type", "path", "detail") &&
                Text(Field(value, "path")) is { Length: > 0 and <= 4096 } path && AttachmentPaths.AbsoluteNative(path) &&
                !AttachmentText.Controls(path) && !path.StartsWith("/\\", StringComparison.Ordinal) &&
                !path.AsSpan(path[0] == '/' ? 0 : 2).Contains(':') &&
                !path.Split('/', '\\').Any(segment => segment is "." or ".."),
            "image" => Only(value, "type", "url", "fileId", "detail") &&
                (Text(Field(value, "fileId")) is { Length: > 0 and <= 512 } id && !id.Any(char.IsControl) &&
                    Field(value, "url").ValueKind == JsonValueKind.Undefined ||
                 Field(value, "fileId").ValueKind == JsonValueKind.Undefined && Text(Field(value, "url")) is { } url && ImageUrl(url)),
            _ => false
        };
    }

    private static bool ImageUrl(string url)
    {
        if (url.Length is > 0 and <= 4096 && Uri.TryCreate(url, UriKind.Absolute, out var remote) &&
            remote.Scheme == Uri.UriSchemeHttps && remote.UserInfo.Length == 0) return true;
        if (url.Length > 4 * 1024 * 1024) return false;
        var index = url.IndexOf(',');
        return index > 0 && index < url.Length - 1 &&
            url[..index] is "data:image/png;base64" or "data:image/jpeg;base64" or "data:image/gif;base64" or "data:image/webp;base64" &&
            Base64.IsValid(url.AsSpan(index + 1));
    }
}
