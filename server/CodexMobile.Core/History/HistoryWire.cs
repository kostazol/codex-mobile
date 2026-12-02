using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.History;

internal static class HistoryWire
{
    public static JsonElement Json<T>(T value) => JsonSerializer.SerializeToElement(value, ApiJson.Wire);
    public static string Revision<T>(T value) => LegacyJson.Revision(Json(value));
    public static int Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, ApiJson.Wire).Length;
    public static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value, ApiJson.Wire), ApiJson.Wire)!;
    public static string Hash<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(LegacyJson.Stringify(Json(value)))));
    public static string Encode<T>(T value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(LegacyJson.Stringify(Json(value)))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static JsonElement Decode(string value)
    {
        var raw = value.Replace('-', '+').Replace('_', '/'); raw = raw.PadRight((raw.Length + 3) / 4 * 4, '='); using var json = JsonDocument.Parse(Convert.FromBase64String(raw)); return json.RootElement.Clone();
    }
    public static string? Text(JsonElement value, string field) => value.TryGetProperty(field, out var text) && text.ValueKind == JsonValueKind.String ? text.Deserialize<string>(ApiJson.Wire) : null;
    public static string Clip(string text, int budget)
    {
        var bytes = Encoding.UTF8.GetBytes(text); if (bytes.Length <= budget) return text; var result = Encoding.UTF8.GetString(bytes.AsSpan(0, budget)); return result.EndsWith('\ufffd') ? result[..^1] : result;
    }
}
