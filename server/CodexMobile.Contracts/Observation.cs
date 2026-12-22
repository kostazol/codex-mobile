using System.Text.Json.Serialization;

namespace CodexMobile.Contracts;

public sealed record ThreadGoal(string Objective, bool Truncated, string Status, long TokensUsed, long? TokenBudget, long TimeUsedSeconds);
public sealed record ActivitySnapshot([property: JsonPropertyOrder(0)] int SchemaVersion, [property: JsonPropertyOrder(1)] string ThreadId, [property: JsonPropertyOrder(2)] string? TurnId, [property: JsonPropertyOrder(3)] string Phase,
    [property: JsonPropertyOrder(5)] ActivityItem[] Items, [property: JsonPropertyOrder(6)] bool Truncated, [property: JsonPropertyOrder(7)] ActivityProgress? Progress, [property: JsonPropertyOrder(8)] ActivityParticipant[] Participants,
    [property: JsonPropertyOrder(9)] bool ParticipantsTruncated, [property: JsonPropertyOrder(10)] bool GoalKnown, [property: JsonPropertyOrder(11)] ThreadGoal? Goal, [property: JsonPropertyOrder(12)] string Revision, [property: JsonPropertyOrder(13)] long ObservedAt)
{
    [JsonPropertyOrder(4), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public TurnFailure? Failure { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool CanContinue { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool CanEditMessages { get; init; }
}
public sealed record PendingQuestion(string Id, string TurnId, string Question, string[] Options, string? Answer)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool ChoicesOnly { get; init; }
}
public sealed record AnswerRequest(string OperationId, string QuestionId, string TurnId, string Answer);
public sealed record QuestionPage(int SchemaVersion, string ThreadId, PendingQuestion[] Questions, bool Truncated, bool CanAnswer, string? UnavailableReason, string Revision, long ObservedAt)
{
    [JsonIgnore] public bool FromSeparateDesktopHistory { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? PendingNativeTurnId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool PendingNativeApproval { get; init; }
}
public sealed record LiveWaitResult(bool Changed, bool CatalogChanged, bool HistoryChanged, bool ActivityChanged);
