using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.History;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Queues;

/// <summary>Combines native storage and the original Desktop coordinator's pending rows without exposing host context.</summary>
public static class DesktopQueueProjection
{
    internal const int MaximumMessages = 20;

    internal static void EnforceCombinedLimit(int count)
    {
        if (count > MaximumMessages)
            throw new ApiFault(409, "queue_full", "The complete queue exceeds twenty messages. Review it before changing it.");
    }

    internal static JsonElement[] UnmirroredPending(IEnumerable<JsonElement> nativeRows, JsonElement pending)
    {
        var clientIds = nativeRows.Select(row => Text(Field(row, "clientUserMessageId"))!)
            .Where(id => id.Length != 0).ToHashSet(StringComparer.Ordinal);
        return pending.EnumerateArray().Where(row => !clientIds.Contains(Text(Field(row, "id"))!)).ToArray();
    }

    public static QueuePage Project(string id, JsonElement source, JsonElement pending, bool canSend, AttachmentContext? context = null, TimeProvider? time = null,
        bool canMutateLegacy = true)
    {
        var rows = NativeQueueProjection.Source(source); DesktopPendingQueue.Validate(pending);
        var unmirrored = UnmirroredPending(rows, pending);
        EnforceCombinedLimit(rows.Length + unmirrored.Length);
        var page = NativeQueueProjection.Project(id, source, canSend, canSend ? null : "Session commands are temporarily unavailable.", context, time);
        var items = page.Items.ToList(); var truncated = page.Truncated;
        foreach (var entry in unmirrored)
        {
            var key = Text(Field(entry, "id"))!;
            var status = Text(Field(Field(entry, "submission"), "status")); var state = status == "outcome-unknown" ? "uncertain" : status is "pending" or "sending" ? "dispatching" : "queued";
            var supported = DesktopPendingInput.Sendable(entry); var text = Text(Field(entry, "text"))!;
            var preview = supported ? Preview(key, entry, context) : (Text: Clip(text, 4096), Truncated: Clip(text, 4096) != text, Attachments: Array.Empty<QueuePreviewAttachment>());
            var prompt = Text(Field(Field(entry, "context"), "prompt")); var settings = Field(Field(Field(entry, "submissionOptions"), "collaborationMode"), "settings");
            var created = Field(entry, "createdAt"); var createdAt = created.ValueKind == JsonValueKind.Number && created.TryGetDouble(out var number) && double.IsFinite(number) ? number : 0;
            items.Add(new(key, new(key, preview.Text, Text(Field(settings, "model")), Text(Field(settings, "reasoning_effort")), [], [], Delivery: "queue"), [], state,
                Text(Field(entry, "pausedReason")) is { } reason ? Clip(reason, 240) : null, createdAt,
                canMutateLegacy && state == "queued" && supported && !preview.Truncated && preview.Text == prompt && text == prompt, canSend && state == "queued" && supported)
            {
                PreviewAttachments = preview.Attachments, CanMutate = canMutateLegacy ? null : false,
                SendNowUnavailableReason = !canMutateLegacy ? "Manage this message in Desktop."
                    : state != "queued" ? "This message is already being submitted. Wait for its result."
                    : supported ? null : "This message contains original client context. Keep it queued or use that client to send it now."
            });
            truncated |= preview.Truncated;
        }
        var legacyPending = canMutateLegacy && pending.GetArrayLength() != 0;
        page = page with { Items = items.ToArray(), Truncated = truncated, OrderComplete = legacyPending ? false : null };
        var completeOrder = NativeQueueProjection.HasCompleteOrder(source) && !legacyPending;
        return NativeQueueProjection.Fit(page with { Revision = QueueRevision(source, pending, canSend, canMutateLegacy) }, completeOrder);
    }

    internal static string QueueRevision(JsonElement source, JsonElement pending, bool canSend, bool canMutateLegacy = true)
    {
        var snapshot = new { source = NativeQueueProjection.RevisionSource(source), pending };
        return canMutateLegacy ? Revision(new { snapshot, canSend }) : Revision(new { snapshot, canSend, canMutateLegacy });
    }
    private static (string Text, bool Truncated, QueuePreviewAttachment[] Attachments) Preview(string id, JsonElement entry, AttachmentContext? context)
    {
        using var value = JsonDocument.Parse(NativeJson.Serialize(DesktopPendingInput.Convert(entry)), new JsonDocumentOptions { MaxDepth = 128 });
        return NativeQueueProjection.Preview(id, value.RootElement.GetProperty("input"), context);
    }
}
