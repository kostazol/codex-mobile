using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Goals;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Server.Http;

internal static class ChatLifecycleWire
{
    private static ApiFault InvalidName() => new(400, "invalid_chat_name", "Enter a shorter, non-empty, single-line chat name.");
    public static JsonElement Normalize(JsonElement raw, string kind)
    {
        var allowed = kind == "create" ? new[] { "operationId", "projectId", "projectless", "fromThreadId" } : kind == "branch" ? ["operationId", "turnId", "messageId"] : ["operationId", "name"];
        if (kind == "rename")
        {
            if (raw.ValueKind != JsonValueKind.Object || raw.EnumerateObject().Any(field => !allowed.Contains(field.Name, StringComparer.Ordinal)) || !raw.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String) throw InvalidName();
            var value = name.Deserialize<string>(ApiJson.Wire)!;
            if (value.Length == 0 || value != GoalText.Trim(value) || value.Any(c => c <= '\u001f' || c is >= '\u007f' and <= '\u009f' || c is '\u2028' or '\u2029') || Encoding.UTF8.GetByteCount(value) > 160) throw InvalidName();
        }
        else if (raw.ValueKind == JsonValueKind.Array && raw.GetArrayLength() > 0 || kind == "branch" && raw.ValueKind == JsonValueKind.String && raw.Deserialize<string>(ApiJson.Wire)!.Length > 0 || raw.ValueKind == JsonValueKind.Object && raw.EnumerateObject().Any(field => !allowed.Contains(field.Name, StringComparer.Ordinal)))
            throw new ApiFault(400, kind == "create" ? "invalid_creation" : "invalid_branch", kind == "create" ? "Unexpected chat creation fields." : "Unexpected branch fields.");
        if (raw.ValueKind != JsonValueKind.Object) throw ApiFault.InvalidRequest(); var result = new JsonObject();
        foreach (var field in raw.EnumerateObject())
        {
            if (kind == "create" && field.Name == "projectless")
            {
                if (field.Value.ValueKind != JsonValueKind.True) throw ApiFault.InvalidRequest();
                result.Add(field.Name, true); continue;
            }
            var value = RequestFields.CoercedString(field.Value);
            if (field.Name == "operationId") OperationIdentifier.Validate(value);
            else if (field.Name is "projectId" or "fromThreadId" or "turnId") { if (value.Length is < 1 or > 128 || !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')) throw ApiFault.InvalidRequest(); }
            else if (field.Name == "messageId" && value.EnumerateRunes().Count() is < 1 or > 512) throw ApiFault.InvalidRequest();
            result.Add(field.Name, JsonValue.Create(value));
        }
        if (kind == "create")
        {
            if (!result.ContainsKey("operationId") || result.ContainsKey("projectId") == result.ContainsKey("projectless")) throw ApiFault.InvalidRequest();
        }
        else if (allowed.Any(field => !result.ContainsKey(field))) throw ApiFault.InvalidRequest();
        using var document = JsonDocument.Parse(LegacyJson.Stringify(result)); return document.RootElement.Clone();
    }
}
