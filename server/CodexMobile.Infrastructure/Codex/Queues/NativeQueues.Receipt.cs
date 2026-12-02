using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;
using static CodexMobile.Infrastructure.Codex.Composer.NativeMessageInput;

namespace CodexMobile.Infrastructure.Codex.Queues;

public sealed partial class NativeQueues
{
    private async Task<bool> ConfirmConsumedAppend(string id, string nativeId, JsonNode input,
        long dispatchedAt, NativeReadScope scope, CommandContext authority, CancellationToken ct)
    {
        const int limit = 20;
        try
        {
            authority.Check();
            var page = await source.ReadAsync(scope, "thread/items/list", new { threadId = id, limit, sortDirection = "desc" }, ct).ConfigureAwait(false);
            authority.Check();
            var data = Field(page, "data");
            var cursor = Field(page, "nextCursor");
            if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > limit || Bytes(page) > 4 * 1024 * 1024 ||
                cursor.ValueKind != JsonValueKind.Null && Text(cursor) is not { Length: > 0 }) return false;
            // The native client ID is unpredictable before dispatch. Use only
            // positive proof for this append. A prefix cannot establish absence.
            var matches = data.EnumerateArray().Select(row => Field(row, "item"))
                .Where(item => Text(Field(item, "type")) == "userMessage" && Text(Field(item, "clientId")) == nativeId)
                .ToArray();
            if (matches.Length != 1 || Text(Field(matches[0], "id")) is not { Length: > 0 }) return false;
            var item = matches[0];
            var started = Field(item, "startedAtMs");
            var completed = Field(item, "completedAtMs");
            return started.ValueKind == JsonValueKind.Number && started.TryGetInt64(out var began) && began >= dispatchedAt &&
                completed.ValueKind == JsonValueKind.Number && completed.TryGetInt64(out var finished) && finished >= began &&
                JsonElement.DeepEquals(Field(item, "content"), Element(input));
        }
        catch (Exception failure) when (failure is ApiFault or IOException or JsonException or InvalidOperationException or OperationCanceledException)
        {
            return false;
        }
    }
}
