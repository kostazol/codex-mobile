using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Push;

public sealed record PushEvent(string Kind, string? ThreadId, string EventId, string? ThreadTitle = null);

public static partial class PushSealing
{
    // ECMAScript whitespace, including BOM and excluding U+0085.
    [GeneratedRegex("[\\u0009-\\u000d\\u0020\\u00a0\\u1680\\u2000-\\u200a\\u2028\\u2029\\u202f\\u205f\\u3000\\ufeff]+")]
    private static partial Regex Space();
    [GeneratedRegex("[\\u0000-\\u001f\\u007f-\\u009f\\u202a-\\u202e\\u2066-\\u2069]")]
    private static partial Regex Controls();
    public static string? Title(string? value)
    {
        var text = Space().Replace(Controls().Replace(value ?? "", " "), " ").Trim(' ');
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length > 240) { text = Encoding.UTF8.GetString(bytes, 0, 240); if (text.EndsWith('\ufffd')) text = text[..^1]; }
        return text.Length == 0 ? null : text;
    }
    public static string Seal(string key, string bindingId, PushEvent value, string serverId, long now)
    {
        var plain = Encoding.UTF8.GetBytes(LegacyJson.Stringify(new JsonObject
        {
            ["v"] = 1, ["kind"] = value.Kind, ["threadId"] = value.ThreadId, ["eventId"] = value.EventId,
            ["threadTitle"] = Title(value.ThreadTitle), ["occurredAt"] = now, ["serverId"] = serverId, ["expiresAt"] = now + 3600000
        }));
        var output = new byte[12 + plain.Length + 16]; RandomNumberGenerator.Fill(output.AsSpan(0, 12));
        using var cipher = new AesGcm(PushProtocol.Decode(key), 16);
        cipher.Encrypt(output.AsSpan(0, 12), plain, output.AsSpan(12, plain.Length), output.AsSpan(12 + plain.Length), Encoding.UTF8.GetBytes($"codex-mobile-push-v1:{bindingId}:{value.EventId}"));
        return PushProtocol.Encode(output);
    }
}
