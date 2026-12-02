using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Goals;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Server.Http;

internal static class GoalWire
{
    public static JsonElement Normalize(JsonElement raw)
    {
        // Legacy preValidation observes array indices before AJV rejects the
        // root type. Keep its owned error for a nonempty root array.
        if (raw.ValueKind == JsonValueKind.Array && raw.GetArrayLength() != 0) throw new ApiFault(400, "invalid_goal", "Unexpected goal fields.");
        if (raw.ValueKind != JsonValueKind.Object) throw ApiFault.InvalidRequest();
        var writing = raw.TryGetProperty("action", out var action) && action.ValueKind == JsonValueKind.String && action.GetString() is "create" or "edit";
        if (raw.EnumerateObject().Any(field => field.Name is not ("operationId" or "expectedRevision" or "action" or "objective")) || !writing && raw.TryGetProperty("objective", out _)) throw new ApiFault(400, "invalid_goal", "Unexpected goal fields.");
        if (writing && (!raw.TryGetProperty("objective", out var objective) || objective.ValueKind != JsonValueKind.String || GoalText.Trim(objective.Deserialize<string>(ApiJson.Wire)!).Length == 0 || Encoding.UTF8.GetByteCount(objective.Deserialize<string>(ApiJson.Wire)!) > 16000)) throw new ApiFault(400, "invalid_goal", "Enter a goal of at most 16000 UTF-8 bytes.");
        var result = new JsonObject();
        foreach (var field in raw.EnumerateObject())
        {
            var text = RequestFields.CoercedString(field.Value); var count = text.EnumerateRunes().Count();
            switch (field.Name)
            {
                case "operationId": OperationIdentifier.Validate(text); break;
                case "expectedRevision": if (count is < 1 or > 128) throw ApiFault.InvalidRequest(); break;
                case "action": if (field.Value.ValueKind != JsonValueKind.String || text is not ("create" or "edit" or "pause" or "resume" or "remove")) throw ApiFault.InvalidRequest(); break;
                case "objective": if (count is < 1 or > 16000) throw ApiFault.InvalidRequest(); break;
            }
            result.Add(field.Name, JsonValue.Create(text));
        }
        if (!result.ContainsKey("operationId") || !result.ContainsKey("expectedRevision") || !result.ContainsKey("action")) throw ApiFault.InvalidRequest();
        using var document = JsonDocument.Parse(LegacyJson.Stringify(result)); return document.RootElement.Clone();
    }
}
