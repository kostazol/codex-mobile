using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Queues;

public sealed partial class QueueClaims
{
    private KeyValuePair<string, JsonNode?>[] SnapshotRows() { lock (gate) return committedRows.ToArray(); }
    private JsonNode?[] SnapshotReceipts() { lock (gate) return committedReceipts.ToArray(); }
    public Task<QueueItem[]> PageAsync(string scope, string threadId, string? sourceEpoch = null, CancellationToken ct = default,
        bool allowSharedDesktopRestore = false, bool readOnly = false) => Own(async () =>
    {
        await Initialize().ConfigureAwait(false);
        return SnapshotRows().Select(pair => (JsonObject)pair.Value!).Where(row => Text(row["scope"]) == scope && Text(row["threadId"]) == threadId).Select(row =>
        {
            var native = Native(row["native"]); var text = string.Join("\n", ((JsonArray)native["input"]!).OfType<JsonObject>().Where(part => Text(part["type"]) == "text").Select(part => JoinText(part["text"])));
            if (text.Length == 0) text = "[Attachment or rich input]";
            var recoverable = Text(row["stage"]) == "recoverable" && (sourceEpoch is null || Source(row, sourceEpoch));
            var sharedRestore = !readOnly && allowSharedDesktopRestore && recoverable && CanRestoreNativeInput(Element(native));
            var message = new MessageRequest(Required(native, "clientUserMessageId"), Clip(text, 2048), null, null, [], [], Delivery: "queue");
            var status = !recoverable ? "Delivery is being checked against the shared queue and session history. The original message is saved."
                : readOnly ? "Not delivered. The original message is saved."
                : allowSharedDesktopRestore && !sharedRestore ? "The original message is saved and still needs its original Desktop context."
                : "Not delivered. The original message is saved and can be restored to the shared queue.";
            return new QueueItem("claimed-" + Required(row, "operationId"), message, [], recoverable ? "queued" : "uncertain",
                status, checked((long)Number(row["createdAt"])), false, !readOnly && recoverable && !allowSharedDesktopRestore)
            {
                CanMutate = readOnly ? false : null,
                CanRestoreToSharedQueue = sharedRestore
            };
        }).ToArray();
    }, ct);

    public static bool CanRestoreNativeInput(JsonElement original)
    {
        if (original.ValueKind != JsonValueKind.Object || original.EnumerateObject().Any(field =>
                field.Name is not ("id" or "clientUserMessageId" or "input" or "responsesapiClientMetadata" or "recoveryClientId") &&
                (field.Name != "desktopRestore" || field.Value.ValueKind != JsonValueKind.Null)))
            return false;
        if (!original.TryGetProperty("id", out var itemId) || itemId.ValueKind != JsonValueKind.String || Text(LegacyJson.Own(itemId)) is not { Length: > 0 } originalId ||
            !original.TryGetProperty("clientUserMessageId", out var client) || client.ValueKind != JsonValueKind.String || Text(LegacyJson.Own(client)) is not { Length: > 0 } clientId ||
            originalId == clientId || !original.TryGetProperty("input", out var input) || input.ValueKind != JsonValueKind.Array || input.GetArrayLength() == 0)
            return false;
        return !original.TryGetProperty("responsesapiClientMetadata", out var metadata) || metadata.ValueKind == JsonValueKind.Null ||
            metadata.ValueKind == JsonValueKind.Object && metadata.EnumerateObject().All(field => field.Value.ValueKind == JsonValueKind.String);
    }
    public Task<string[]> ClientIdsAsync(string threadId, CancellationToken ct = default) => Own(async () =>
    {
        await Initialize().ConfigureAwait(false);
        return SnapshotRows().Select(pair => (JsonObject)pair.Value!).Where(row => Text(row["threadId"]) == threadId).Select(row => Required(Native(row["native"]), "clientUserMessageId")).ToArray();
    }, ct);
    public Task<bool> ContainsSubmissionAsync(string accountEpoch, string threadId, string clientId, CancellationToken ct = default) => Own(async () =>
    {
        await Initialize().ConfigureAwait(false);
        var account = accountEpoch + ":";
        return SnapshotRows().Select(pair => (JsonObject)pair.Value!).Any(row =>
        {
            if (Text(row["scope"])?.StartsWith(account, StringComparison.Ordinal) != true || Text(row["threadId"]) != threadId) return false;
            var native = Native(row["native"]);
            return Text(native["clientUserMessageId"]) == clientId || Text(native["recoveryClientId"]) == clientId;
        });
    }, ct);
    public Task<QueueResolution[]> ResolutionsAsync(string scope, string threadId, string? sourceEpoch = null, CancellationToken ct = default) => Own(async () =>
    {
        await Initialize().ConfigureAwait(false);
        return SnapshotReceipts().OfType<JsonObject>().Where(row => Text(row["scope"]) == scope && Text(row["threadId"]) == threadId && Source(row, sourceEpoch)).TakeLast(20).Select(row => new QueueResolution(Required(row, "operationId"), Required(row, "outcome"))).ToArray();
    }, ct);
    private static string Clip(string value, int maximum)
    {
        var data = Encoding.UTF8.GetBytes(value); if (data.Length <= maximum) return value;
        var text = Encoding.UTF8.GetString(data, 0, maximum); return text.EndsWith('\ufffd') ? text[..^1] : text;
    }
    private static string JoinText(JsonNode? value)
    {
        if (value is null) return "";
        if (Text(value) is { } text) return text;
        if (value is JsonArray array) return string.Join(",", array.Select(StringText));
        if (value is JsonObject) return "[object Object]";
        var scalar = Element(value);
        return scalar.ValueKind switch { System.Text.Json.JsonValueKind.False => "", System.Text.Json.JsonValueKind.True => "true", System.Text.Json.JsonValueKind.Number => scalar.GetDouble() == 0 ? "" : Persistence.LegacyJson.Stringify(scalar), _ => "" };
    }
    private static string StringText(JsonNode? value)
    {
        if (value is null) return "";
        if (Text(value) is { } text) return text;
        if (value is JsonArray array) return string.Join(",", array.Select(StringText));
        if (value is JsonObject) return "[object Object]";
        var scalar = Element(value); return scalar.ValueKind == System.Text.Json.JsonValueKind.False ? "false" : Persistence.LegacyJson.Stringify(scalar);
    }
}
