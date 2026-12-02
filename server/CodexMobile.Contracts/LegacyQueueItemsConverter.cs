using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodexMobile.Contracts;

/// <summary>Preserves parsed legacy evidence, including escaped lone UTF-16 surrogates.</summary>
public sealed class LegacyQueueItemsConverter : JsonConverter<JsonElement>
{
    public override JsonElement Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        return document.RootElement.Clone();
    }

    public override void Write(Utf8JsonWriter writer, JsonElement value, JsonSerializerOptions options)
    {
        // Only this opaque legacy field uses its already parsed JSON. Walking
        // JsonElement strings would reject valid JS JSON with clipped UTF-16.
        writer.WriteRawValue(value.GetRawText());
    }
}
