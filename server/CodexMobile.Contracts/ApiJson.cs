using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace CodexMobile.Contracts;

public static class ApiJson
{
    // API v1 is case-sensitive and closed to unknown request fields. Durable
    // legacy journal hashes require a separate JS-compatible canonical writer.
    public static JsonSerializerOptions Create(bool requests = false) => new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        MaxDepth = 64,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict,
        Converters = { new Utf16StringConverter() },
        TypeInfoResolver = Resolver(),
        UnmappedMemberHandling = requests ? JsonUnmappedMemberHandling.Disallow : JsonUnmappedMemberHandling.Skip
    };
    private static IJsonTypeInfoResolver Resolver()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(HistoryAttachment))
                foreach (var property in info.Properties)
                    if (property.Name == "size") property.ShouldSerialize = (value, _) => ((HistoryAttachment)value).HasSize;
            if (info.Type == typeof(QueueItem))
                foreach (var property in info.Properties)
                    if (property.Name == "sendNowUnavailableReason") property.ShouldSerialize = (value, _) => ((QueueItem)value).HasSendNowUnavailableReason;
            if (info.Type != typeof(ThreadSummary)) return;
            foreach (var property in info.Properties)
                if (property.Name == "projectId") property.ShouldSerialize = (value, _) => ((ThreadSummary)value).HasProjectId;
        });
        return resolver;
    }
    public static readonly JsonSerializerOptions Wire = Create();
    public static readonly JsonSerializerOptions Requests = Create(true);
}
