using System.Text.Json;
using System.Text.Json.Serialization;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Attachments;

internal sealed record StoredFile(string Id, string Name, string MimeType, long Size, long ExpiresAt, string Path)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Additional { get; init; }
    public UploadedAttachment Public() => new(Id, Name, MimeType, Size, ExpiresAt);
    public override string ToString() => nameof(StoredFile);
}
internal sealed record AttachmentPin(string ThreadId, string ClientUserMessageId, bool Confirmed, string Token)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public AttachmentPinOrigin? Origin { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Additional { get; init; }
}
internal sealed record AttachmentEntry(string Scope, string Hash, StoredFile Data)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Digest { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<AttachmentPin>? Pins { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Retained { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? MigrationGraceUntil { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Additional { get; init; }
}
internal sealed record AttachmentTransfer(string Scope, string Hash, StoredFile Data, long? ExpectedSize)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Additional { get; init; }
}
internal sealed record AttachmentGarbage(string Key, string Path)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Additional { get; init; }
}
internal sealed record AttachmentState(int Schema, Dictionary<string, AttachmentEntry> Entries)
{
    public int? MaintenanceVersion { get; init; }
    public int? RetentionVersion { get; init; }
    public Dictionary<string, AttachmentTransfer>? Transfers { get; init; }
    public Dictionary<string, AttachmentGarbage>? Garbage { get; init; }
}

// This codec belongs to the existing private upload format, not the public API.
// Raw extension values keep the same UTF-16 and JSON.stringify semantics as the
// legacy store while typed fields continue using the shared wire conventions.
internal static class AttachmentStateJson
{
    internal static JsonSerializerOptions Options { get; } = Create();
    private static JsonSerializerOptions Create()
    {
        var options = ApiJson.Create(); options.MaxDepth = 128; options.Converters.Add(new ElementConverter()); return options;
    }
    private sealed class ElementConverter : JsonConverter<JsonElement>
    {
        public override JsonElement Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        { using var document = JsonDocument.ParseValue(ref reader); return document.RootElement.Clone(); }
        public override void Write(Utf8JsonWriter writer, JsonElement value, JsonSerializerOptions options)
            => writer.WriteRawValue(LegacyJson.Stringify(value, writer.CurrentDepth), skipInputValidation: true);
    }
}
