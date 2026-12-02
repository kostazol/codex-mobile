using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CodexMobile.Core.Persistence;

/// <summary>JSON.stringify(JSON.parse(input)) for existing JS receipt identities.</summary>
public static class LegacyJson
{
    /// <summary>Own opaque legacy JSON without replacing unmatched UTF-16 keys or values.</summary>
    public static JsonNode? Own(JsonElement value, int depth = 0)
    {
        if (depth > 128) throw new InvalidDataException("Native JSON exceeds its nesting budget.");
        if (value.ValueKind == JsonValueKind.Object)
        {
            var result = new JsonObject();
            foreach (var property in value.EnumerateObject())
            {
                var raw = property.ToString(); var end = 1;
                for (; end < raw.Length; end++) { if (raw[end] == '\\') end++; else if (raw[end] == '"') break; }
                result[DecodeString(raw[..(end + 1)])] = Own(property.Value, depth + 1);
            }
            return result;
        }
        if (value.ValueKind == JsonValueKind.Array) return new JsonArray(value.EnumerateArray().Select(item => Own(item, depth + 1)).ToArray());
        if (value.ValueKind == JsonValueKind.String) return JsonValue.Create(DecodeString(value.GetRawText()));
        return value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : JsonValue.Create(value.Clone());
    }
    // Native streaming projection builds owned JsonNodes directly. Preserve
    // unmatched UTF-16 units in their strings/keys just as the raw-element path
    // does; ordinary STJ string serialization replaces those units with U+FFFD.
    public static string Stringify(JsonNode? value, int initialDepth = 0)
    {
        if (initialDepth < 0) throw new ArgumentOutOfRangeException(nameof(initialDepth));
        var output = new StringBuilder(); WriteNode(value, output, initialDepth); return output.ToString();
    }
    private static void WriteNode(JsonNode? value, StringBuilder output, int depth)
    {
        if (depth > 128) throw new InvalidDataException("Native JSON exceeds its nesting budget.");
        if (value is null) { output.Append("null"); return; }
        if (value is JsonObject obj)
        {
            if (depth >= 128) throw new InvalidDataException("Native JSON exceeds its nesting budget.");
            output.Append('{'); var comma = false;
            foreach (var key in obj.Select(pair => pair.Key).Where(IsArrayIndex).OrderBy(key => uint.Parse(key, CultureInfo.InvariantCulture)).Concat(obj.Select(pair => pair.Key).Where(key => !IsArrayIndex(key))))
            {
                if (comma) output.Append(','); comma = true; WriteString(key, output); output.Append(':'); WriteNode(obj[key], output, depth + 1);
            }
            output.Append('}'); return;
        }
        if (value is JsonArray array)
        {
            if (depth >= 128) throw new InvalidDataException("Native JSON exceeds its nesting budget.");
            output.Append('['); var comma = false;
            foreach (var item in array) { if (comma) output.Append(','); comma = true; WriteNode(item, output, depth + 1); }
            output.Append(']'); return;
        }
        var scalar = (JsonValue)value;
        if (scalar.TryGetValue<JsonElement>(out var raw)) { Write(raw, output, depth); return; }
        if (scalar.TryGetValue<string>(out var text)) { WriteString(text, output); return; }
        using var document = JsonDocument.Parse(scalar.ToJsonString()); Write(document.RootElement, output, depth);
    }
    public static string Stringify(JsonElement value, int initialDepth = 0)
    {
        if (initialDepth < 0) throw new ArgumentOutOfRangeException(nameof(initialDepth));
        var output = new StringBuilder();
        Write(value, output, initialDepth);
        return output.ToString();
    }
    public static string Revision(JsonElement value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Stringify(value))))[..24];
    public static string Key(string scope, string operationId) => Revision(JsonSerializer.SerializeToElement(new { scope, operationId }));

    private static void Write(JsonElement value, StringBuilder output, int depth)
    {
        if (depth > 128) throw new InvalidDataException("Receipt JSON exceeds its nesting budget.");
        if (depth >= 128 && value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) throw new InvalidDataException("Receipt JSON exceeds its nesting budget.");
        switch (value.ValueKind)
        {
            case JsonValueKind.Null: output.Append("null"); break;
            case JsonValueKind.True: output.Append("true"); break;
            case JsonValueKind.False: output.Append("false"); break;
            case JsonValueKind.Number: WriteNumber(value.GetDouble(), output); break;
            case JsonValueKind.String: WriteString(DecodeString(value.GetRawText()), output); break;
            case JsonValueKind.Array:
                output.Append('['); var separator = false;
                foreach (var item in value.EnumerateArray())
                {
                    if (separator) output.Append(','); separator = true;
                    Write(item, output, depth + 1);
                }
                output.Append(']'); break;
            case JsonValueKind.Object:
                var properties = new OrderedDictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var item in value.EnumerateObject())
                {
                    // GetRawText on the property preserves unmatched UTF-16
                    // escapes, which JS accepts and its well-formed stringify
                    // emits escaped. JsonProperty.Name would reject them.
                    var raw = item.ToString();
                    var end = 1;
                    for (; end < raw.Length; end++) { if (raw[end] == '\\') end++; else if (raw[end] == '"') break; }
                    properties[DecodeString(raw[..(end + 1)])] = item.Value;
                }
                var indexes = properties.Keys.Where(IsArrayIndex).OrderBy(key => uint.Parse(key, CultureInfo.InvariantCulture));
                var keys = indexes.Concat(properties.Keys.Where(key => !IsArrayIndex(key)));
                output.Append('{'); var comma = false;
                foreach (var key in keys)
                {
                    if (comma) output.Append(','); comma = true;
                    WriteString(key, output); output.Append(':'); Write(properties[key], output, depth + 1);
                }
                output.Append('}'); break;
            default: throw new InvalidDataException("A receipt needs a complete JSON value.");
        }
    }
    private static bool IsArrayIndex(string value) => value.Length is > 0 and <= 10 && (value.Length == 1 || value[0] != '0')
        && value.All(char.IsAsciiDigit) && uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number < uint.MaxValue;

    private static string DecodeString(string raw)
    {
        var result = new StringBuilder(raw.Length);
        for (var index = 1; index < raw.Length - 1; index++)
        {
            var character = raw[index];
            if (character != '\\') { result.Append(character); continue; }
            character = raw[++index];
            if (character == 'u')
            {
                result.Append((char)ushort.Parse(raw.AsSpan(index + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)); index += 4;
            }
            else result.Append(character switch { 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', _ => character });
        }
        return result.ToString();
    }
    private static void WriteString(string value, StringBuilder output)
    {
        output.Append('"');
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            switch (character)
            {
                case '"': output.Append("\\\""); break;
                case '\\': output.Append("\\\\"); break;
                case '\b': output.Append("\\b"); break;
                case '\f': output.Append("\\f"); break;
                case '\n': output.Append("\\n"); break;
                case '\r': output.Append("\\r"); break;
                case '\t': output.Append("\\t"); break;
                default:
                    if (char.IsHighSurrogate(character) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1])) output.Append(character).Append(value[++index]);
                    else if (character < 0x20 || char.IsSurrogate(character)) output.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    else output.Append(character);
                    break;
            }
        }
        output.Append('"');
    }
    private static void WriteNumber(double value, StringBuilder output)
    {
        if (!double.IsFinite(value)) { output.Append("null"); return; }
        if (value == 0) { output.Append('0'); return; }
        if (value < 0) output.Append('-');
        var text = Math.Abs(value).ToString("R", CultureInfo.InvariantCulture);
        var exponentStart = text.IndexOf('E');
        var mantissa = exponentStart < 0 ? text : text[..exponentStart];
        var exponent = exponentStart < 0 ? 0 : int.Parse(text.AsSpan(exponentStart + 1), CultureInfo.InvariantCulture);
        var dot = mantissa.IndexOf('.');
        var point = (dot < 0 ? mantissa.Length : dot) + exponent;
        var digits = mantissa.Replace(".", "", StringComparison.Ordinal);
        var leading = digits.TakeWhile(character => character == '0').Count();
        digits = digits[leading..].TrimEnd('0'); point -= leading;
        if (point >= digits.Length && point <= 21) output.Append(digits).Append('0', point - digits.Length);
        else if (point > 0 && point <= 21) output.Append(digits.AsSpan(0, point)).Append('.').Append(digits.AsSpan(point));
        else if (point <= 0 && point > -6) output.Append("0.").Append('0', -point).Append(digits);
        else
        {
            output.Append(digits[0]); if (digits.Length > 1) output.Append('.').Append(digits.AsSpan(1));
            output.Append('e'); if (point - 1 >= 0) output.Append('+'); output.Append((point - 1).ToString(CultureInfo.InvariantCulture));
        }
    }
}
