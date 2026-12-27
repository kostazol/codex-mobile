using System.Text.Json.Serialization;

namespace CodexMobile.Contracts;

public sealed record HistoryAttachment(string Id, string ItemId, string Name, string Kind, string? MimeType, bool CanOpen, string? UnavailableReason)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? LinkTarget { get; init; }
    private long? size;
    [JsonIgnore] public bool HasSize { get; private set; }
    public long? Size { get => size; init { size = value; HasSize = true; } }
}
public sealed record MessageQuestion(string Id, string Question, string[] Options, bool Truncated);
public sealed record QuestionReply(string QuestionId, string Question, string Answer, bool Truncated);
public sealed record HistoryMessage([property: JsonPropertyOrder(0)] string Id, [property: JsonPropertyOrder(1)] string Role,
    [property: JsonPropertyOrder(3)] string Text, [property: JsonPropertyOrder(4)] bool Truncated)
{
    [JsonPropertyOrder(2), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Branchable { get; init; }
    [JsonPropertyOrder(5), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public HistoryAttachment[]? Attachments { get; init; }
    [JsonPropertyOrder(6), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? AttachmentsTruncated { get; init; }
    [JsonPropertyOrder(7), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public MessageQuestion[]? Questions { get; init; }
    [JsonPropertyOrder(8), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public QuestionReply[]? QuestionReplies { get; init; }
    [JsonPropertyOrder(9), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool EditableStart { get; init; }
    [JsonPropertyOrder(10), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public HistoryAttachment[]? AdditionalWorkspaceLinks { get; init; }
    [JsonPropertyOrder(11), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? AdditionalWorkspaceLinksTruncated { get; init; }
}
public sealed record ActivityItem(string Id, string Kind, string Title, string Text, string Status, bool Truncated)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Groupable { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public HistoryAttachment? Image { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ActionKind { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ActionTitle { get; init; }
}
public sealed record TurnFailure(string TurnId, string Kind)
{ [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? CanRetry { get; init; } }
public sealed record HistoryTurnSettings(string Model, string Effort,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ServiceTier = null);
public sealed record HistoryTurn(string Id, string Status, double? StartedAt, HistoryMessage[] Messages, bool Truncated)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ActivityItem[]? Activity { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? ActivityTruncated { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public TimelinePage? Outline { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public HistoryTurnSettings? Settings { get; init; }
}
public sealed record HistoryPage(int SchemaVersion, string ThreadId, HistoryTurn[] Turns, string? NextCursor, string Revision, long ObservedAt, bool Truncated);
public sealed record ThreadWorkingDirectoryPage(int SchemaVersion, string ThreadId, string? WorkingDirectory);
