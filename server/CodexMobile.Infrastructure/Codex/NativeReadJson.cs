using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Bounded read projections share legacy JSON/cursor semantics, not source authority.</summary>
internal static class NativeReadJson
{
    public static JsonElement Field(JsonElement value, string name) => UsageProjection.Field(value, name);
    public static string? Text(JsonElement value) => UsageProjection.Text(value);
    public static int Bytes(JsonElement value) => Encoding.UTF8.GetByteCount(LegacyJson.Stringify(value));
    public static string Revision<T>(T value)
    { using var document = JsonDocument.Parse(NativeJson.Serialize(value!), new JsonDocumentOptions { MaxDepth = 128 }); return LegacyJson.Revision(document.RootElement); }
    public static bool Identifier(string value) => value.Length is > 0 and <= 128 && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');
    public static string Clip(string value, int limit)
    {
        var bytes = Encoding.UTF8.GetBytes(value); if (bytes.Length <= limit) return value;
        var result = Encoding.UTF8.GetString(bytes, 0, limit); return result.EndsWith('\ufffd') ? result[..^1] : result;
    }
    public static string Trim(string value)
    {
        static bool Space(char character) => character is '\u0009' or '\u000a' or '\u000b' or '\u000c' or '\u000d' or '\u0020' or '\u00a0' or '\u1680' or '\u2028' or '\u2029' or '\u202f' or '\u205f' or '\u3000' or '\ufeff' || character is >= '\u2000' and <= '\u200a';
        var start = 0; var end = value.Length; while (start < end && Space(value[start])) start++; while (end > start && Space(value[end - 1])) end--;
        return value[start..end];
    }
    public static string Encode<T>(T value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(LegacyJson.Stringify(JsonSerializer.SerializeToElement(value, ApiJson.Wire)))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static JsonElement Decode(string value)
    {
        var text = value.Replace('-', '+').Replace('_', '/'); text = text.PadRight((text.Length + 3) / 4 * 4, '=');
        using var document = JsonDocument.Parse(Convert.FromBase64String(text)); return document.RootElement.Clone();
    }
    public static string Hash<T>(T value) where T : notnull
    {
        using var document = JsonDocument.Parse(NativeJson.Serialize(value));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(LegacyJson.Stringify(document.RootElement))));
    }
    public static string String(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => Text(value)!, JsonValueKind.Null => "null", JsonValueKind.Undefined => "undefined",
        JsonValueKind.True => "true", JsonValueKind.False => "false", JsonValueKind.Number => LegacyJson.Stringify(value),
        JsonValueKind.Array => string.Join(",", value.EnumerateArray().Select(item => item.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? "" : String(item))), _ => "[object Object]"
    };
}
