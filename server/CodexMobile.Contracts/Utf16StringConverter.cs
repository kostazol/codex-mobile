using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodexMobile.Contracts;

/// <summary>API v1 retains JSON string UTF-16 units, including a clipped surrogate, like its JS producer.</summary>
public sealed class Utf16StringConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String) throw new JsonException("Expected a JSON string.");
        using var document = JsonDocument.ParseValue(ref reader); var raw = document.RootElement.GetRawText(); var output = new StringBuilder(raw.Length);
        for (var index = 1; index < raw.Length - 1; index++)
        {
            var character = raw[index]; if (character != '\\') { output.Append(character); continue; }
            character = raw[++index];
            if (character == 'u') { output.Append((char)ushort.Parse(raw.AsSpan(index + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)); index += 4; }
            else output.Append(character switch { 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', _ => character });
        }
        return output.ToString();
    }
    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        var output = new StringBuilder(value.Length + 2); output.Append('"');
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            switch (character)
            {
                case '"': output.Append("\\\""); break; case '\\': output.Append("\\\\"); break;
                case '\b': output.Append("\\b"); break; case '\f': output.Append("\\f"); break; case '\n': output.Append("\\n"); break; case '\r': output.Append("\\r"); break; case '\t': output.Append("\\t"); break;
                default:
                    if (char.IsHighSurrogate(character) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1])) output.Append(character).Append(value[++index]);
                    else if (character < 32 || char.IsSurrogate(character)) output.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    else output.Append(character);
                    break;
            }
        }
        output.Append('"'); writer.WriteRawValue(output.ToString());
    }
}
