using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Server.Http;

internal static class PcQueueWire
{
    public static JsonElement Normalize(JsonElement raw, bool restore)
    {
        if (raw.ValueKind != JsonValueKind.Object) throw ApiFault.InvalidRequest();
        var required = new HashSet<string>(restore ? ["deviceId", "threadId", "operationId", "expectedRevision", "itemId"] : ["deviceId", "threadId"], StringComparer.Ordinal); var result = new JsonObject();
        foreach (var field in raw.EnumerateObject())
        {
            if (!required.Contains(field.Name)) continue;
            if (field.Value.ValueKind != JsonValueKind.String) throw ApiFault.InvalidRequest();
            var text = field.Value.Deserialize<string>(ApiJson.Wire)!;
            if (field.Name is "deviceId" or "operationId") OperationIdentifier.Validate(text);
            else if (field.Name == "expectedRevision") { if (text.EnumerateRunes().Count() is < 1 or > 128) throw ApiFault.InvalidRequest(); }
            else if (field.Name == "itemId") { if (!text.StartsWith("claimed-", StringComparison.Ordinal) || !Identifier(text[8..], 120)) throw ApiFault.InvalidRequest(); }
            else if (!Identifier(text, 128)) throw ApiFault.InvalidRequest();
            result.Add(field.Name, JsonValue.Create(text)); required.Remove(field.Name);
        }
        if (required.Count != 0) throw ApiFault.InvalidRequest(); using var document = JsonDocument.Parse(LegacyJson.Stringify(result)); return document.RootElement.Clone();
    }
    private static bool Identifier(string value, int maximum) => value.Length > 0 && value.Length <= maximum && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}
