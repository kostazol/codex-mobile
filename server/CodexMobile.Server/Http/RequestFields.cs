using System.Text.Json;
using System.Text.RegularExpressions;
using CodexMobile.Contracts;
using CodexMobile.Core;
using Microsoft.AspNetCore.Http.Features;
using System.Text;

namespace CodexMobile.Server.Http;

public static partial class RequestFields
{
    public static string Operation(string value) => Uuid(value);
    public static string Text(string value, int minimum, int maximum)
    {
        // JSON Schema maxLength counts Unicode scalar values, not UTF-16 units.
        // Stop after one excess scalar so oversized input stays bounded.
        var length = value.EnumerateRunes().Take(maximum + 1).Count();
        return length >= minimum && length <= maximum ? value : throw ApiFault.InvalidRequest();
    }
    public static string Uuid(string value) => Guid.TryParseExact(value, "D", out _) ? value : throw ApiFault.InvalidRequest();
    public static string CoercedString(JsonElement input)
    {
        var value = input.ValueKind == JsonValueKind.Array && input.GetArrayLength() == 1 ? input[0] : input;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.Deserialize<string>(ApiJson.Wire)!,
            JsonValueKind.Number => double.IsFinite(value.GetDouble()) ? CodexMobile.Core.Persistence.LegacyJson.Stringify(value) : throw ApiFault.InvalidRequest(),
            JsonValueKind.True => "true", JsonValueKind.False => "false", JsonValueKind.Null => "", _ => throw ApiFault.InvalidRequest()
        };
    }

    public static async Task<T> BodyAsync<T>(HttpRequest request, CancellationToken cancellationToken)
    {
        if (!request.HasJsonContentType()) throw new ApiFault(415, "unsupported_media_type", "Use application/json.");
        // Parsing first also rejects duplicate keys instead of accepting a different
        // value from the one another implementation may authorize or hash.
        using var document = await JsonDocument.ParseAsync(request.Body, new JsonDocumentOptions { MaxDepth = 64 }, cancellationToken);
        ValidateUnique(document.RootElement);
        return document.RootElement.Deserialize<T>(ApiJson.Requests) ?? throw ApiFault.InvalidRequest();
    }
    private static void ValidateUnique(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!keys.Add(property.Name)) throw ApiFault.InvalidRequest();
                ValidateUnique(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var child in value.EnumerateArray()) ValidateUnique(child);
    }
    public static async Task<JsonElement> LimitedJsonAsync(HttpRequest request, int maximumBytes, CancellationToken cancellationToken, bool allowDuplicateMembers = false)
    {
        if (request.ContentType?.Split(';', 2)[0].Trim().Equals("text/plain", StringComparison.OrdinalIgnoreCase) == true) throw ApiFault.InvalidRequest();
        if (!request.HasJsonContentType()) throw new ApiFault(415, "unsupported_media_type", "Use application/json.");
        const int bufferBytes = 16384;
        var limit = request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        // Preserve the exact application budget below. One fixed read-buffer of
        // transport margin lets a small overflow return our complete 413 before
        // Kestrel hard-rejection puts the HTTP/1 body into a non-drainable state.
        if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = checked((long)maximumBytes + bufferBytes);
        if (request.ContentLength > maximumBytes) throw new ApiFault(413, "body_too_large", "Request exceeds the size limit.");
        using var bytes = new MemoryStream(); var buffer = new byte[bufferBytes]; int count;
        while ((count = await request.Body.ReadAsync(buffer, cancellationToken)) > 0)
        { if (bytes.Length + count > maximumBytes) throw new ApiFault(413, "body_too_large", "Request exceeds the size limit."); bytes.Write(buffer, 0, count); }
        using var document = JsonDocument.Parse(bytes.ToArray(), new JsonDocumentOptions { MaxDepth = 64 });
        if (!allowDuplicateMembers) ValidateUnique(document.RootElement);
        return document.RootElement.Clone();
    }
    public static async Task EmptyBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var body = await BodyAsync<Dictionary<string, JsonElement>>(request, cancellationToken);
        if (body.Count != 0) throw ApiFault.InvalidRequest();
    }
    public static string RawRouteSegment(HttpContext http, string key, int position)
    {
        var raw = http.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (string.IsNullOrEmpty(raw)) return http.Request.RouteValues[key] as string ?? throw ApiFault.InvalidRequest();
        if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) raw = new Uri(raw).PathAndQuery;
        var segments = raw.Split('?', 2)[0].Split('/'); if (position >= segments.Length) throw ApiFault.InvalidRequest();
        var value = segments[position]; var output = new StringBuilder(value.Length); var utf8 = new UTF8Encoding(false, true);
        try
        {
            for (var index = 0; index < value.Length;)
            {
                if (value[index] != '%') { output.Append(value[index++]); continue; }
                var bytes = new List<byte>();
                while (index < value.Length && value[index] == '%')
                {
                    if (index + 2 >= value.Length || !Uri.IsHexDigit(value[index + 1]) || !Uri.IsHexDigit(value[index + 2])) throw ApiFault.InvalidRequest();
                    bytes.Add(Convert.ToByte(value.Substring(index + 1, 2), 16)); index += 3;
                }
                output.Append(utf8.GetString(bytes.ToArray()));
            }
            return output.ToString();
        }
        catch (DecoderFallbackException) { throw ApiFault.InvalidRequest(); }
    }
}
