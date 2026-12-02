using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Infrastructure.Codex;

// Native-to-native JSON, not an alternative public API serializer. Rich queue
// claim strings and keys must survive restoration byte-for-byte in UTF-16.
public static class NativeJson
{
    private static readonly JsonSerializerOptions Options = Create();
    private static JsonSerializerOptions Create()
    {
        var options = ApiJson.Create(); options.MaxDepth = 128;
        options.Converters.Add(new NodeConverterFactory()); options.Converters.Add(new ElementConverter()); options.Converters.Add(new StringConverter()); return options;
    }
    public static byte[] Serialize(object value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);
    internal static JsonNode? Own(JsonElement value, int depth = 0) => LegacyJson.Own(value, depth);
    private sealed class ElementConverter : JsonConverter<JsonElement>
    {
        public override JsonElement Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, JsonElement value, JsonSerializerOptions options) => writer.WriteRawValue(LegacyJson.Stringify(value, writer.CurrentDepth), skipInputValidation: true);
    }
    private sealed class StringConverter : JsonConverter<string>
    {
        public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteRawValue(LegacyJson.Stringify(JsonValue.Create(value)));
        public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WritePropertyName(value);
    }
    private sealed class NodeConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeof(JsonNode).IsAssignableFrom(typeToConvert);
        public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) => (JsonConverter)Activator.CreateInstance(typeof(NodeConverter<>).MakeGenericType(type))!;
    }
    private sealed class NodeConverter<T> : JsonConverter<T> where T : JsonNode
    {
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            // The canonical writer validates the entire owned node and the
            // combined depth before producing JSON. WriteRawValue's separate
            // validating reader would impose its unrelated default depth 64.
            var generated = LegacyJson.Stringify(value, writer.CurrentDepth);
            writer.WriteRawValue(generated, skipInputValidation: true);
        }
    }
}
