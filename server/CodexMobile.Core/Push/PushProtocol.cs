using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CodexMobile.Core.Persistence;
using CodexMobile.Contracts;

namespace CodexMobile.Core.Push;

/// <summary>The existing public v1 wire identity, JS signing bytes and P1363 signatures.</summary>
public static class PushProtocol
{
    public static string Digest(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static string Encode(ReadOnlySpan<byte> value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static byte[] Decode(string value) => Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/') + new string('=', (4 - value.Length % 4) % 4));
    // Fixed anchored character-class patterns only. NonBacktracking's default
    // automaton budget rejects the protocol's legitimate 2/3 KiB upper bounds.
    public static bool Pattern(string value, string pattern) => Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    public static JsonObject PublicKey(ECDsa key)
    {
        var value = key.ExportParameters(false);
        if (value.Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value || value.Q.X?.Length != 32 || value.Q.Y?.Length != 32) throw new CryptographicException("Expected P-256 push key.");
        return new() { ["kty"] = "EC", ["crv"] = "P-256", ["x"] = Encode(value.Q.X), ["y"] = Encode(value.Q.Y) };
    }
    public static string Identity(JsonObject key) => Digest($"P-256:{Text(key["x"])}:{Text(key["y"])}");
    private static string? Text(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : null;
    private static byte[] Signing(string host, long now, string requestId, string action, string payload) => Encoding.UTF8.GetBytes($"codex-mobile-push-v1\n{host}\n{now.ToString(CultureInfo.InvariantCulture)}\n{requestId}\n{action}\n{payload}");
    public static JsonObject Sign(ECDsa key, string action, JsonNode? payload, long now, string? requestId = null)
    {
        requestId ??= Guid.NewGuid().ToString(); var jwk = PublicKey(key);
        var signature = key.SignData(Signing(Identity(jwk), now, requestId, action, LegacyJson.Stringify(payload)), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return new() { ["v"] = 1, ["publicKey"] = jwk, ["issuedAt"] = now, ["requestId"] = requestId, ["action"] = action, ["payload"] = payload?.DeepClone(), ["signature"] = Encode(signature) };
    }
    public static bool Closed(JsonElement value, params string[] fields) => value.ValueKind == JsonValueKind.Object &&
        value.EnumerateObject().Select(PropertyName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).SequenceEqual(fields.Order(StringComparer.Ordinal));
    public static bool Only(JsonElement value, params string[] fields) => value.ValueKind == JsonValueKind.Object && value.EnumerateObject().All(property => fields.Contains(PropertyName(property), StringComparer.Ordinal));
    private static string PropertyName(JsonProperty property) => JsonSerializer.Deserialize<string>(RawPropertyName(property), ApiJson.Wire)!;
    private static string RawPropertyName(JsonProperty property)
    {
        var raw = property.ToString(); var end = 1;
        for (; end < raw.Length; end++) { if (raw[end] == '\\') end++; else if (raw[end] == '"') break; }
        return raw[..(end + 1)];
    }
    public static string? String(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.Deserialize<string>(ApiJson.Wire) : null;
    // The signed 8 KiB public envelope can contain invalid-but-signed nested
    // payloads. Verify their JS bytes before returning invalid_payload, without
    // consuming the CLR call stack or changing the receipt codec's depth policy.
    private static string CanonicalPayload(JsonElement value)
    {
        var pending = new Stack<object>(); pending.Push(value); var result = new StringBuilder();
        while (pending.TryPop(out var item))
        {
            if (item is string syntax) { result.Append(syntax); continue; }
            var node = (JsonElement)item;
            if (node.ValueKind == JsonValueKind.Array)
            {
                result.Append('['); pending.Push("]"); var children = node.EnumerateArray().ToArray();
                for (var i = children.Length - 1; i >= 0; i--) { pending.Push(children[i]); if (i > 0) pending.Push(","); }
            }
            else if (node.ValueKind == JsonValueKind.Object)
            {
                var fields = new OrderedDictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var property in node.EnumerateObject())
                {
                    using var key = JsonDocument.Parse(RawPropertyName(property)); fields[LegacyJson.Stringify(key.RootElement)] = property.Value;
                }
                static uint? Index(string key) => uint.TryParse(key.AsSpan(1, key.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number != uint.MaxValue && key == "\"" + number.ToString(CultureInfo.InvariantCulture) + "\"" ? number : null;
                var ordered = fields.OrderBy(field => Index(field.Key) is null ? 1 : 0).ThenBy(field => Index(field.Key) ?? 0).ToArray();
                result.Append('{'); pending.Push("}");
                for (var i = ordered.Length - 1; i >= 0; i--) { pending.Push(ordered[i].Value); pending.Push(ordered[i].Key + ":"); if (i > 0) pending.Push(","); }
            }
            else result.Append(LegacyJson.Stringify(node));
        }
        return result.ToString();
    }
    public static VerifiedPushEnvelope? Verify(JsonElement value, long now)
    {
        try
        {
            if (!Closed(value, "v", "publicKey", "issuedAt", "requestId", "action", "payload", "signature") || value.GetProperty("v").ValueKind != JsonValueKind.Number || value.GetProperty("v").GetDouble() != 1) return null;
            var stamp = value.GetProperty("issuedAt"); if (stamp.ValueKind != JsonValueKind.Number) return null;
            var number = stamp.GetDouble();
            if (!double.IsFinite(number) || number != Math.Truncate(number) || Math.Abs(number) > 9007199254740991 || Math.Abs(now - number) > 120000) return null;
            var request = String(value, "requestId"); var action = String(value, "action"); var signature = String(value, "signature"); var jwk = value.GetProperty("publicKey");
            if (request is null || !Pattern(request, "\\A[A-Za-z0-9_-]{16,80}\\z") || action is not ("register" or "confirm" or "send" or "revoke" or "status") ||
                signature is null || !Pattern(signature, "\\A[A-Za-z0-9_-]{86}\\z") || !Closed(jwk, "crv", "kty", "x", "y") || String(jwk, "kty") != "EC" || String(jwk, "crv") != "P-256") return null;
            var x = String(jwk, "x"); var y = String(jwk, "y");
            if (x is null || y is null || !Pattern(x, "\\A[A-Za-z0-9_-]{43}\\z") || !Pattern(y, "\\A[A-Za-z0-9_-]{43}\\z")) return null;
            using var key = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = Decode(x), Y = Decode(y) } });
            var host = Digest($"P-256:{x}:{y}"); var payload = value.GetProperty("payload");
            return key.VerifyData(Signing(host, (long)number, request, action, CanonicalPayload(payload)), Decode(signature), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
                ? new(host, request, action, payload) : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException or CryptographicException or FormatException or InvalidDataException) { return null; }
    }
}

public sealed record VerifiedPushEnvelope(string Host, string RequestId, string Action, JsonElement Payload);
