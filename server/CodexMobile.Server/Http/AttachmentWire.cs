using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Server.Http;

/// <summary>The legacy attachment schemas normalize fields before hashing them.
/// Keep that wire behavior out of the storage use case and preserve input order.</summary>
internal static class AttachmentWire
{
    public static JsonElement Normalize(JsonElement raw, params string[] fields)
    {
        if (raw.ValueKind != JsonValueKind.Object) throw ApiFault.InvalidRequest();
        var result = new JsonObject();
        foreach (var property in raw.EnumerateObject())
        {
            if (!fields.Contains(property.Name, StringComparer.Ordinal)) continue;
            var value = property.Value;
            result.Add(property.Name, property.Name is "size" or "offset"
                ? Integer(value, nullable: property.Name == "size" && fields.Contains("operationId"))
                : JsonValue.Create(RequestFields.CoercedString(value)));
        }
        using var normalized = JsonDocument.Parse(LegacyJson.Stringify(result)); return normalized.RootElement.Clone();
    }
    private static JsonElement Unwrap(JsonElement value) => value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 1 ? value[0] : value;
    internal static JsonNode? IntegerValue(JsonElement value) => Integer(value, false);
    private static JsonNode? Integer(JsonElement input, bool nullable)
    {
        var value = Unwrap(input); var array = input.ValueKind == JsonValueKind.Array;
        // Ajv's legacy union coercion does not accept already typed [number]/[null].
        if (nullable && array && value.ValueKind is JsonValueKind.Number or JsonValueKind.Null) throw ApiFault.InvalidRequest();
        if (nullable && value.ValueKind == JsonValueKind.Null) return null;
        double number;
        switch (value.ValueKind)
        {
            case JsonValueKind.Number: number = value.GetDouble(); break;
            case JsonValueKind.Null: case JsonValueKind.False: number = 0; break;
            case JsonValueKind.True: number = 1; break;
            case JsonValueKind.String:
                var text = value.Deserialize<string>(ApiJson.Wire)!;
                if (text.Length == 0) { if (nullable) return null; throw ApiFault.InvalidRequest(); }
                number = Number(text); break;
            default: throw ApiFault.InvalidRequest();
        }
        // Reject non-finite coercions, including the old validator's Infinity hole.
        // Never normalize an unbounded requested size into the valid null size.
        if (!double.IsFinite(number) || number != Math.Truncate(number) || Math.Abs(number) > 9007199254740991d) throw ApiFault.InvalidRequest();
        return JsonValue.Create((long)number);
    }
    private static double Number(string text)
    {
        // ECMAScript WhiteSpace and LineTerminator, not .NET's broader \s class.
        static bool Space(char c) => c is '\u0009' or '\u000a' or '\u000b' or '\u000c' or '\u000d' or '\u0020' or '\u00a0' or '\ufeff' or '\u2028' or '\u2029' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;
        var start = 0; var end = text.Length; while (start < end && Space(text[start])) start++; while (end > start && Space(text[end - 1])) end--;
        text = text[start..end]; if (text.Length == 0) return 0;
        if (text.Length > 2 && text[0] == '0' && "xXbBoO".Contains(text[1]))
        {
            var radix = char.ToLowerInvariant(text[1]) switch { 'x' => 16, 'b' => 2, _ => 8 }; BigInteger integer = 0;
            foreach (var c in text.AsSpan(2))
            {
                var digit = c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'f' ? c - 'a' + 10 : c is >= 'A' and <= 'F' ? c - 'A' + 10 : -1;
                if (digit < 0 || digit >= radix) return double.NaN;
                integer = integer * radix + digit;
                if (integer > 9007199254740991L) return double.PositiveInfinity;
            }
            return (double)integer;
        }
        return double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var number) ? number : double.NaN;
    }
}
