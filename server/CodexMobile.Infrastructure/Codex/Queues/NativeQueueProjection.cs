using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.History;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Queues;

internal sealed class NativeQueueReadBudgetFault() : ApiFault(502, "source_budget_exceeded", "The native queue exceeded its bounded source contract.");

/// <summary>Read-only queue projection; opaque native context stays at the source boundary.</summary>
public static class NativeQueueProjection
{
    public const int ContextBytes = 12 * 1024 * 1024;
    private static ApiFault Budget(string message = "The native queue exceeded its bounded source contract.") => new(502, "source_budget_exceeded", message);
    public static JsonElement[] Source(JsonElement value) => Source(value, false);

    internal static JsonElement[] Source(JsonElement value, bool reportSizeFailure)
    {
        var data = Field(value, "data");
        if (Bytes(value) > ContextBytes) throw reportSizeFailure ? new NativeQueueReadBudgetFault() : Budget();
        if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > 20) throw Budget();
        var rows = data.EnumerateArray().ToArray();
        if (rows.Any(row => Text(Field(row, "id")) is not { Length: > 0 and <= 128 } || Text(Field(row, "clientUserMessageId")) is null || Field(row, "input").ValueKind != JsonValueKind.Array)) throw Budget();
        return rows;
    }
    private static bool HasLength(JsonElement value) => UsageProjection.Truthy(Field(value, "length")) || value.ValueKind == JsonValueKind.Array && value.GetArrayLength() != 0 || value.ValueKind == JsonValueKind.String && Text(value)!.Length != 0;
    internal static bool HasCompleteOrder(JsonElement source) => Field(source, "nextCursor").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;

    // App Server enumerates this map in a different order on successive queue/list reads.
    // Sort only its keys for comparison. Never rewrite a command, claim or recovery payload.
    private static JsonObject? OrderedMetadata(JsonElement row)
    {
        var metadata = Field(row, "responsesapiClientMetadata");
        if (metadata.ValueKind != JsonValueKind.Object || metadata.GetPropertyCount() < 2) return null;
        var ordered = new JsonObject();
        foreach (var property in metadata.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
            ordered.Add(property.Name, NativeJson.Own(property.Value));
        return ordered;
    }

    internal static object RevisionSource(JsonElement source)
    {
        JsonObject? copy = null;
        var index = 0;
        foreach (var row in Field(source, "data").EnumerateArray())
        {
            if (OrderedMetadata(row) is { } ordered)
            {
                copy ??= (JsonObject)NativeJson.Own(source)!;
                copy["data"]![index]!["responsesapiClientMetadata"] = ordered;
            }
            index++;
        }
        return copy is null ? source : copy;
    }

    internal static string ItemRevision(JsonElement row)
    {
        if (OrderedMetadata(row) is not { } ordered) return Revision(row);
        var copy = (JsonObject)NativeJson.Own(row)!;
        copy["responsesapiClientMetadata"] = ordered;
        return Revision(copy);
    }

    internal static string QueueRevision(JsonElement source, bool canSendNow, string? unavailableReason) =>
        Revision(new { source = RevisionSource(source), canSendNow, unavailableReason });

    public static bool Editable(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Array || input.GetArrayLength() == 0) return false;
        if (Text(Field(input[0], "type")) != "text" || Text(Field(input[0], "text")) is null || HasLength(Field(input[0], "text_elements"))) return false;
        for (var index = 1; index < input.GetArrayLength(); index++)
        {
            var part = input[index]; if (Text(Field(part, "type")) is "localImage" or "image") continue;
            var mention = index + 1 < input.GetArrayLength() ? input[index + 1] : default;
            if (Text(Field(part, "type")) == "text" && !HasLength(Field(part, "text_elements")) && Text(Field(mention, "type")) == "mention" && Text(Field(part, "text")) == "Attached file: " + String(Field(mention, "name")) + "\n" + String(Field(mention, "path"))) { index++; continue; }
            return false;
        }
        return true;
    }
    public static JsonArray Edit(JsonElement input, string text, AttachmentContext? context = null)
    {
        if (!Editable(input)) throw new ApiFault(409, "queue_edit_unavailable", "This message has context that cannot be edited here.");
        var result = (JsonArray)NativeJson.Own(input)!;
        ((JsonObject)result[0]!)["text"] = MessageMedia.PrimaryInputText(input.EnumerateArray().ToArray(), context).Prefix + text;
        return result;
    }
    public static (string Text, bool Truncated, QueuePreviewAttachment[] Attachments) Preview(string id, JsonElement input, AttachmentContext? context = null)
    {
        var item = new JsonObject { ["id"] = id, ["type"] = "userMessage", ["content"] = NativeJson.Own(input) };
        using var document = JsonDocument.Parse(NativeJson.Serialize(item), new JsonDocumentOptions { MaxDepth = 128 });
        var message = MessageProjection.Project(document.RootElement, id, context);
        var text = Clip(message.Text, 4096);
        return (text, message.Truncated || message.AttachmentsTruncated == true || text != message.Text, message.Attachments?.Select(attachment => new QueuePreviewAttachment(attachment.Name, attachment.Kind)).ToArray() ?? []);
    }
    public static QueuePage Project(string id, JsonElement source, bool canSendNow, string? unavailableReason, AttachmentContext? context = null, TimeProvider? time = null)
    {
        var rows = Source(source);
        var items = rows.Select(row => ProjectItem(row, canSendNow, unavailableReason, context)).ToArray();
        var completeOrder = HasCompleteOrder(source);
        var truncated = !completeOrder || rows.Any(row =>
        {
            var text = string.Join("\n", Field(row, "input").EnumerateArray().Where(part => Text(Field(part, "type")) == "text").Select(part => UsageProjection.Truthy(Field(part, "text")) ? String(Field(part, "text")) : ""));
            return Clip(text, 4096) != text;
        });
        return Fit(new QueuePage(1, id, "codex", items, truncated, QueueRevision(source, canSendNow, unavailableReason), (time ?? TimeProvider.System).GetUtcNow().ToUnixTimeMilliseconds()), completeOrder);
    }

    internal static QueueItem ProjectItem(JsonElement row, bool canSendNow, string? unavailableReason, AttachmentContext? context, bool readOnly = false)
    {
        var key = Text(Field(row, "id"))!;
        var input = Field(row, "input");
        var parts = input.EnumerateArray().ToArray();
        var preview = Preview(key, input, context);
        var hidden = parts.Any(part => Text(Field(part, "type")) != "text");
        var editable = !readOnly && Editable(input) && !preview.Truncated && preview.Text == MessageMedia.PrimaryInputText(parts, context).Text;
        return new QueueItem(key, new(Text(Field(row, "clientUserMessageId"))!, preview.Text.Length != 0 ? preview.Text : hidden ? "[Attachment or rich input]" : "", null, null, [], [], Delivery: "queue"), [], "queued", null, 0, editable, canSendNow)
        {
            PreviewAttachments = preview.Attachments,
            SendNowUnavailableReason = canSendNow ? null : unavailableReason,
            CanMutate = readOnly ? false : null
        };
    }

    internal static QueuePage RecoveryPreview(string id, QueueItem[] items, TimeProvider time) =>
        Fit(new QueuePage(1, id, "codex", items, true, Revision(new { items, recoveryPreview = true }), time.GetUtcNow().ToUnixTimeMilliseconds()) { IsRecoveryPreview = true }, false);

    internal static QueuePage Fit(QueuePage page, bool completeOrder)
    {
        bool? orderProof = completeOrder ? true : page.OrderComplete;
        if (page.Truncated) page = page with { OrderComplete = orderProof };
        for (var cap = 4096; Size(page) > 65536 && cap > 128;)
        {
            cap /= 2; page = page with { Truncated = true, OrderComplete = orderProof, Items = page.Items.Select(item =>
            { var clipped = Clip(item.Message.Text, cap); return item with { Message = item.Message with { Text = clipped }, Editable = clipped == item.Message.Text && item.Editable == true }; }).ToArray() };
        }
        while (page.IsRecoveryPreview && page.Items.Length > 1 && Size(page) > 65536)
            page = page with { Items = page.Items[..^1] };
        if (Size(page) > 65536) throw Budget("The native queue exceeded its response budget.");
        return page;
    }
    private static int Size(QueuePage page) => NativeJson.Serialize(page).Length;
}
