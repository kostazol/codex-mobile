using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace CodexMobile.Contracts;

public sealed record ActivityDetail(int SchemaVersion, string ThreadId, string TurnId, string ItemId, string Kind, string Title, string Status,
    string? Command, string? Output, int? ExitCode, bool Truncated, bool Available, string? UnavailableReason, string Revision, long ObservedAt);
public sealed record ActivityProgress(string ItemId, string Text, bool Truncated);
public sealed record ActivityParticipant(SubagentSummary Agent, string EventId, string Event);
// Timeline revisions retain the native event-first object order. The activity
// footer uses the agent-first DTO above; both keep the same API field meanings.
public sealed record TimelineParticipant(string EventId, string Event, SubagentSummary Agent);
public sealed record HistoryGroup(string Id, string Key, string Kind, int? Count, bool Partial, string[] Categories)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Running { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ActionKind { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? ActionTitle { get; init; }
}
public sealed record TimelineEvent(string Id, string Kind)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public HistoryMessage? Message { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ActivityItem? Activity { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public TimelineParticipant? Participant { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public HistoryGroup? Group { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? FoldedBy { get; init; }
}
public enum TimelineSourceEventKind { NonFinalAssistantMessage, FinalAnswer, TerminalSubagent }

public sealed record TimelinePage([property: JsonPropertyOrder(0)] int SchemaVersion, [property: JsonPropertyOrder(1)] string ThreadId, [property: JsonPropertyOrder(2)] string TurnId,
    [property: JsonPropertyOrder(3)] TimelineEvent[] Events, [property: JsonPropertyOrder(4)] string? OlderCursor, [property: JsonPropertyOrder(5)] bool Truncated,
    [property: JsonPropertyOrder(8)] string Revision, [property: JsonPropertyOrder(9)] long ObservedAt)
{
    [JsonPropertyOrder(6), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Grouped { get; init; }
    [JsonPropertyOrder(7), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? GroupId { get; init; }
    [JsonIgnore] public ImmutableDictionary<string, TimelineSourceEventKind> SourceEventKinds { get; init; } = ImmutableDictionary<string, TimelineSourceEventKind>.Empty;
}
