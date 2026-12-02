using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodexMobile.Contracts;

namespace CodexMobile.Core.Attachments;

/// <summary>API-v1 attachment field rules, shared by HTTP and future transports.</summary>
public static class AttachmentRequests
{
    public static void Object(JsonElement input, params string[] fields)
    {
        if (input.ValueKind != JsonValueKind.Object) throw ApiFault.InvalidRequest();
        var properties = input.EnumerateObject().ToArray();
        if (properties.Length != fields.Length || properties.Select(value => value.Name).Distinct(StringComparer.Ordinal).Count() != properties.Length || fields.Any(field => !input.TryGetProperty(field, out _))) throw ApiFault.InvalidRequest();
    }
    public static string Text(JsonElement input, string field, int minimum, int maximum)
    {
        if (!input.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.String) throw ApiFault.InvalidRequest();
        var text = value.Deserialize<string>(ApiJson.Wire)!; var count = text.EnumerateRunes().Count();
        return count >= minimum && count <= maximum ? text : throw ApiFault.InvalidRequest();
    }
    public static string Operation(string value) => Regex.IsMatch(value, "\\A(?:urn:uuid:)?[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)) ? value : throw ApiFault.InvalidRequest();
    public static long Integer(JsonElement input, string field, long minimum, long maximum)
    {
        if (!input.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || !double.IsFinite(number) || number != Math.Truncate(number) || number < minimum || number > maximum) throw ApiFault.InvalidRequest();
        return checked((long)number);
    }
    private static void FileFields(JsonElement input)
    {
        Operation(Text(input, "operationId", 36, 45)); Text(input, "name", 1, 160);
        var mime = Text(input, "mimeType", 1, 120);
        if (!Regex.IsMatch(mime, "^[a-zA-Z0-9.+-]+/[a-zA-Z0-9.+-]+$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))) throw ApiFault.InvalidRequest();
    }
    public static void Begin(JsonElement input) { Object(input, "operationId", "name", "mimeType", "size"); FileFields(input); if (input.GetProperty("size").ValueKind != JsonValueKind.Null) Integer(input, "size", 1, StorageCapacity.MaximumSafeInteger); }
    public static (long Offset, string Data) Chunk(JsonElement input) { Object(input, "offset", "dataBase64"); return (Integer(input, "offset", 0, StorageCapacity.MaximumSafeInteger - AttachmentStore.ChunkBytes), Text(input, "dataBase64", 4, ((AttachmentStore.ChunkBytes + 2) / 3) * 4)); }
    public static (long Size, string Digest) Complete(JsonElement input)
    {
        Object(input, "size", "sha256"); var digest = Text(input, "sha256", 64, 64);
        if (digest.Any(value => !char.IsAsciiHexDigitLower(value))) throw ApiFault.InvalidRequest();
        return (Integer(input, "size", 1, StorageCapacity.MaximumSafeInteger), digest);
    }
}
