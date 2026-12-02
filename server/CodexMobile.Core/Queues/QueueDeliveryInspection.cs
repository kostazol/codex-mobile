using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Queues;

/// <summary>Read-only identity proof. Unknown or incomplete evidence never permits replay.</summary>
public static class QueueDeliveryInspection
{
    // Callers retain immutable native items/pages until the returned task ends.
    public static async Task<QueueEvidence> InspectAsync(JsonElement[] items,
        Func<CancellationToken, Task<QueuePage>> readQueue,
        Func<string?, CancellationToken, Task<JsonElement>> readItems,
        Func<CancellationToken, Task> authorize, TimeProvider? time = null, CancellationToken ct = default)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var restore = Field(item, "desktopRestore"); var message = Field(restore, "message");
            foreach (var id in new[] { Field(item, "id"), Field(item, "clientUserMessageId"), Field(item, "recoveryClientId"), Field(message, "id"), Field(message, "clientUserMessageId"), Field(Field(restore, "serverSubmission"), "clientUserMessageId") })
                if (Text(id) is { Length: > 0 } text) ids.Add(text);
        }
        if (ids.Count == 0) return QueueEvidence.Unknown;
        bool Queued(QueuePage page) => page.Items.Any(item => ids.Contains(item.Id) || ids.Contains(item.Message.OperationId));
        static bool Complete(QueuePage page) => !page.Truncated && !page.Items.Any(item => item.State is "uncertain" or "dispatching");
        async Task Check() { ct.ThrowIfCancellationRequested(); await authorize(ct).ConfigureAwait(false); ct.ThrowIfCancellationRequested(); }
        async Task<QueueEvidence> Confirm(QueueEvidence evidence) { await Check().ConfigureAwait(false); return evidence; }
        try
        {
            await Check().ConfigureAwait(false); var before = await readQueue(ct).ConfigureAwait(false);
            if (Queued(before)) return await Confirm(QueueEvidence.Queued).ConfigureAwait(false);
            if (!Complete(before)) return QueueEvidence.Unknown;
            var clock = time ?? TimeProvider.System; var started = clock.GetTimestamp(); var wallStart = clock.GetUtcNow(); var bytes = 0; var reads = 0;
            bool Expired() => clock.GetElapsedTime(started) >= TimeSpan.FromSeconds(10) || clock.GetUtcNow() - wallStart >= TimeSpan.FromSeconds(10);
            async Task<JsonElement> Read(string? cursor)
            {
                if (++reads > 200 || Expired()) throw new InvalidDataException("Inspection budget exceeded.");
                await Check().ConfigureAwait(false); var page = await readItems(cursor, ct).ConfigureAwait(false); ct.ThrowIfCancellationRequested();
                if (!Valid(page) || (bytes += Encoding.UTF8.GetByteCount(LegacyJson.Stringify(page))) > 32 * 1024 * 1024 || Expired()) throw new InvalidDataException("History is incomplete.");
                return page;
            }
            bool Delivered(JsonElement page) => Data(page).Any(entry => Text(Field(Field(entry, "item"), "type")) == "userMessage" &&
                new[] { "id", "clientId", "clientUserMessageId" }.Any(key => Text(Field(Field(entry, "item"), key)) is { } id && ids.Contains(id)));
            string? cursor = null; string[]? head = null; var cursors = new HashSet<string>(StringComparer.Ordinal);
            for (;;)
            {
                var page = await Read(cursor).ConfigureAwait(false); head ??= Data(page).Select(Identity).ToArray();
                if (Delivered(page)) return await Confirm(QueueEvidence.Delivered).ConfigureAwait(false);
                cursor = Text(Field(page, "nextCursor")); if (cursor is null) break;
                if (!cursors.Add(cursor)) return QueueEvidence.Unknown;
            }
            var after = await readQueue(ct).ConfigureAwait(false); await Check().ConfigureAwait(false);
            if (Queued(after)) return QueueEvidence.Queued;
            if (!Complete(after) || before.Revision != after.Revision) return QueueEvidence.Unknown;
            // Tool output can mutate and history can grow while scanning. Compare
            // ordered immutable identities, then inspect the complete new prefix.
            cursor = null; cursors.Clear(); var matched = 0; var boundary = new HashSet<string>(head, StringComparer.Ordinal);
            for (;;)
            {
                var page = await Read(cursor).ConfigureAwait(false);
                if (Delivered(page)) return await Confirm(QueueEvidence.Delivered).ConfigureAwait(false);
                foreach (var entry in Data(page))
                {
                    var identity = Identity(entry); if (!boundary.Contains(identity)) continue;
                    if (identity != head[matched]) return QueueEvidence.Unknown;
                    if (++matched == head.Length) break;
                }
                cursor = Text(Field(page, "nextCursor"));
                if (head.Length != 0 ? matched == head.Length : cursor is null)
                {
                    var final = await readQueue(ct).ConfigureAwait(false); await Check().ConfigureAwait(false);
                    if (Queued(final)) return QueueEvidence.Queued;
                    return Complete(final) && before.Revision == final.Revision ? QueueEvidence.Absent : QueueEvidence.Unknown;
                }
                if (cursor is null || !cursors.Add(cursor)) return QueueEvidence.Unknown;
            }
        }
        catch (Exception) { /* Read failure, revocation or cancellation is never proof of absence. */ }
        return QueueEvidence.Unknown;
    }
    private static JsonElement Field(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var field) ? field : default;
    private static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? LegacyJson.Own(value)!.GetValue<string>() : null;
    private static IEnumerable<JsonElement> Data(JsonElement page) => Field(page, "data").EnumerateArray();
    private static bool Valid(JsonElement page)
    {
        var data = Field(page, "data"); var cursor = Field(page, "nextCursor");
        return data.ValueKind == JsonValueKind.Array && data.GetArrayLength() <= 50 && Data(page).All(entry => Text(Field(Field(entry, "item"), "id")) is not null && Text(Field(Field(entry, "item"), "type")) is not null) &&
            (cursor.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined || Text(cursor) is { Length: > 0 });
    }
    private static string Identity(JsonElement entry)
    {
        var item = Field(entry, "item"); var type = Text(Field(item, "type")); var value = new JsonArray(Own(Field(entry, "turnId")), Own(Field(item, "type")), Own(Field(item, "id")));
        if (type == "userMessage") { value.Add(Own(Field(item, "clientId"))); value.Add(Own(Field(item, "clientUserMessageId"))); }
        using var document = JsonDocument.Parse(LegacyJson.Stringify(value)); return LegacyJson.Revision(document.RootElement);
    }
    private static JsonNode? Own(JsonElement value) => value.ValueKind == JsonValueKind.Undefined ? null : LegacyJson.Own(value);
}
