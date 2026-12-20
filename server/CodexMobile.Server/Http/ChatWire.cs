using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Server.Http;

/// <summary>Normalize the old closed AJV schemas before their ordered command hash is computed.</summary>
internal static class ChatWire
{
    private static string Text(JsonElement value, int minimum, int maximum)
    { var text = RequestFields.CoercedString(value); var length = text.EnumerateRunes().Count(); return length >= minimum && length <= maximum ? text : throw ApiFault.InvalidRequest(); }
    private static JsonNode? Nullable(JsonElement value, int minimum, int maximum)
    {
        // AJV's nullable union does not accept an already-string [value].
        // Numeric/bool/[null] values still enter its string coercion branch.
        if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 1 && value[0].ValueKind == JsonValueKind.String) throw ApiFault.InvalidRequest();
        return value.ValueKind == JsonValueKind.Null ? null : JsonValue.Create(Text(value, minimum, maximum));
    }
    private static string Choice(JsonElement value, params string[] choices) => value.ValueKind == JsonValueKind.String && choices.Contains(value.GetString(), StringComparer.Ordinal) ? value.GetString()! : throw ApiFault.InvalidRequest();
    private static JsonArray Array(JsonElement raw, bool attachments)
    {
        if (raw.ValueKind == JsonValueKind.Object) throw ApiFault.InvalidRequest();
        var items = raw.ValueKind == JsonValueKind.Array ? raw.EnumerateArray().ToArray() : [raw]; if (items.Length > 8) throw ApiFault.InvalidRequest();
        var result = new JsonArray(); var unique = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items) { var value = Text(item, 1, 200); if (attachments) OperationIdentifier.Validate(value); if (!unique.Add(value)) throw ApiFault.InvalidRequest(); result.Add(value); } return result;
    }
    public static JsonElement Normalize(JsonElement raw, string kind)
    {
        if (raw.ValueKind != JsonValueKind.Object) throw ApiFault.InvalidRequest(); var result = new JsonObject();
        var required = new HashSet<string>(kind == "message" ? ["operationId", "text", "model", "effort", "pluginIds", "attachmentIds"] : kind == "queue" ? ["operationId", "expectedRevision", "action"] : ["operationId"], StringComparer.Ordinal);
        foreach (var field in raw.EnumerateObject())
        {
            JsonNode? value;
            if (field.Name == "operationId") { var operation = Text(field.Value, 1, 200); OperationIdentifier.Validate(operation); value = JsonValue.Create(operation); }
            else if (kind == "message") value = field.Name switch
            {
                "text" => JsonValue.Create(Text(field.Value, 0, 16000)), "model" or "effort" => Nullable(field.Value, 0, 200),
                "pluginIds" => Array(field.Value, false), "attachmentIds" => Array(field.Value, true),
                "mode" => JsonValue.Create(Choice(field.Value, "default", "plan")), "delivery" => JsonValue.Create(Choice(field.Value, "queue", "now", "prediction")),
                "predictionTurnId" => field.Value.ValueKind == JsonValueKind.String
                    ? JsonValue.Create(Text(field.Value, 1, 200)) : throw ApiFault.InvalidRequest(),
                "permission" => JsonValue.Create(Choice(field.Value, "default", "auto-review", "read-only", "full-access")), _ => null
            };
            else if (kind == "queue") value = field.Name switch
            {
                "expectedRevision" => JsonValue.Create(Text(field.Value, 1, 128)), "action" => JsonValue.Create(Choice(field.Value, "remove", "move", "edit", "send_now", "migrate", "remove_saved", "send_saved_now")),
                "itemId" => Nullable(field.Value, 1, 128), "text" => JsonValue.Create(Text(field.Value, 0, 16000)), "index" => AttachmentWire.IntegerValue(field.Value), _ => null
            };
            else value = null;
            var known = field.Name == "operationId" || kind == "message" && field.Name is "text" or "model" or "effort" or "pluginIds" or "attachmentIds" or "mode" or "delivery" or "permission" or "predictionTurnId" || kind == "queue" && field.Name is "expectedRevision" or "action" or "itemId" or "text" or "index";
            if (known) { result.Add(field.Name, value); required.Remove(field.Name); }
        }
        if (required.Count != 0) throw ApiFault.InvalidRequest();
        if (kind == "queue" && result["index"] is not null && (result["index"]!.GetValue<long>() is < 0 or > 19)) throw ApiFault.InvalidRequest();
        using var document = JsonDocument.Parse(LegacyJson.Stringify(result)); return document.RootElement.Clone();
    }
}
