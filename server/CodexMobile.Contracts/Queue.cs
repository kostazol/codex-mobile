using System.Text.Json.Serialization;
using System.Text.Json;

namespace CodexMobile.Contracts;

public sealed record QueueResolution(string OperationId, string Outcome);
public sealed record QueueMutationRequest(string OperationId, string Action, string ExpectedRevision, string? ItemId = null, string? Text = null, int? Index = null);
public sealed record QueuePreviewAttachment(string Name, string Kind);
public sealed record QueueItem([property: JsonPropertyOrder(0)] string Id,
    [property: JsonPropertyOrder(1)] MessageRequest Message,
    [property: JsonPropertyOrder(2)] UploadedAttachment[] Attachments,
    [property: JsonPropertyOrder(4)] string State,
    [property: JsonPropertyOrder(5)] string? Error,
    [property: JsonPropertyOrder(6)] double CreatedAt,
    [property: JsonPropertyOrder(7), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Editable = null,
    [property: JsonPropertyOrder(8), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? CanSendNow = null)
{
    [JsonPropertyOrder(3), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public QueuePreviewAttachment[]? PreviewAttachments { get; init; }
    private string? sendNowUnavailableReason;
    [JsonIgnore] public bool HasSendNowUnavailableReason { get; private set; }
    [JsonPropertyOrder(9)] public string? SendNowUnavailableReason { get => sendNowUnavailableReason; init { sendNowUnavailableReason = value; HasSendNowUnavailableReason = true; } }
    [JsonPropertyOrder(10), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? CanMutate { get; init; }
    [JsonPropertyOrder(11), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool CanRestoreToSharedQueue { get; init; }
}
public sealed record QueuePage(int SchemaVersion, string ThreadId, string Source, QueueItem[] Items, bool Truncated, string Revision, long ObservedAt)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? OrderComplete { get; init; }
    [JsonIgnore] public bool IsRecoveryPreview { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool CanRestoreSavedNative { get; init; }
    // Undefined means absent. An explicit null/object must remain distinguishable
    // from a complete empty array when a background consumer checks delivery.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault), JsonConverter(typeof(LegacyQueueItemsConverter))]
    public JsonElement LegacyItems { get; init; }
}
