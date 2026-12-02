using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Queues;

/// <summary>Only losslessly representable pending context can leave the original Desktop coordinator.</summary>
public static class DesktopPendingInput
{
    private static ApiFault Unavailable() => new(409, "queue_context_unavailable", "This message contains context that cannot be sent immediately here. Keep it queued or use its original client.");
    public static JsonObject Convert(JsonElement message)
    {
        var context = Field(message, "context"); var prompt = Text(Field(context, "prompt"));
        if (context.ValueKind != JsonValueKind.Object || prompt is null || context.EnumerateObject().Any(property => property.Name is not ("prompt" or "addedFiles" or "fileAttachments" or "imageAttachments" or "ideContext") && property.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)) ||
            Field(context, "ideContext").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) || Length(Field(context, "addedFiles"))) throw Unavailable();
        var input = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = prompt, ["text_elements"] = new JsonArray() });
        foreach (var file in Parts(Field(context, "fileAttachments")))
        {
            var path = Field(file, "fsPath"); if (path.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) path = Field(file, "path");
            if (Text(path) is not { Length: > 0 } filePath || Text(Field(file, "label")) is not { } label) throw Unavailable();
            input.Add(new JsonObject { ["type"] = "text", ["text"] = "Attached file: " + label + "\n" + filePath, ["text_elements"] = new JsonArray() });
            input.Add(new JsonObject { ["type"] = "mention", ["name"] = label, ["path"] = filePath });
        }
        foreach (var image in Parts(Field(context, "imageAttachments")))
        {
            if (Text(Field(image, "localPath")) is not { Length: > 0 } imagePath) throw Unavailable();
            input.Add(new JsonObject { ["type"] = "localImage", ["path"] = imagePath });
        }
        var result = new JsonObject(); var id = Field(message, "id");
        if (id.ValueKind != JsonValueKind.Undefined) { result["id"] = NativeJson.Own(id); result["clientUserMessageId"] = NativeJson.Own(id); }
        result["input"] = input;
        if (NativeJson.Serialize(result).Length > 262144) throw Unavailable();
        return result;
    }
    public static bool Sendable(JsonElement message) { try { Convert(message); return true; } catch (Exception error) when (error is ApiFault or InvalidOperationException or InvalidDataException) { return false; } }
    private static bool Length(JsonElement value) => value.ValueKind == JsonValueKind.Array && value.GetArrayLength() != 0 || value.ValueKind == JsonValueKind.String && Text(value)!.Length != 0 || UsageProjection.Truthy(Field(value, "length"));
    private static IEnumerable<JsonElement> Parts(JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return [];
        if (value.ValueKind == JsonValueKind.String) { if (Text(value) == "") return []; throw Unavailable(); }
        return value.EnumerateArray();
    }
}
