using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Queues;

/// <summary>Queue journals retain raw message order and UTF-16 for existing receipt/revision identities.</summary>
internal static class QueueJson
{
    internal static string? Text(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : null;
    internal static string Required(JsonObject value, string key) => Text(value[key]) ?? throw new InvalidDataException("Invalid queue state.");
    internal static JsonElement Element(JsonNode? value) { using var document = JsonDocument.Parse(LegacyJson.Stringify(value), new JsonDocumentOptions { MaxDepth = 128 }); return document.RootElement.Clone(); }
    internal static JsonObject Object(JsonElement value) => LegacyJson.Own(value) as JsonObject ?? throw ApiFault.InvalidRequest();
    internal static int Bytes(JsonNode? value) => Encoding.UTF8.GetByteCount(LegacyJson.Stringify(value));
    internal static string Revision(JsonNode? value) => LegacyJson.Revision(Element(value));
    internal static double Number(JsonNode? value) => Element(value).ValueKind == JsonValueKind.Number ? Element(value).GetDouble() : double.NaN;
    internal static string Clip(string value, int maximum)
    {
        var bytes = Encoding.UTF8.GetBytes(value); if (bytes.Length <= maximum) return value;
        var text = Encoding.UTF8.GetString(bytes, 0, maximum); return text.EndsWith('\ufffd') ? text[..^1] : text;
    }
    internal static string Trim(string value)
    {
        static bool Space(char c) => c is '\u0009' or '\u000a' or '\u000b' or '\u000c' or '\u000d' or '\u0020' or '\u00a0' or '\u1680' or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff' || c is >= '\u2000' and <= '\u200a';
        var start = 0; var end = value.Length; while (start < end && Space(value[start])) start++; while (end > start && Space(value[end - 1])) end--; return value[start..end];
    }
}
