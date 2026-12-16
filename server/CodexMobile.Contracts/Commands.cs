using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodexMobile.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter<CommandAction>))]
public enum CommandAction
{
    [JsonStringEnumMemberName("send")] Send,
    [JsonStringEnumMemberName("steer")] Steer,
    [JsonStringEnumMemberName("stop")] Stop,
    [JsonStringEnumMemberName("answer")] Answer,
    [JsonStringEnumMemberName("queue")] Queue,
    [JsonStringEnumMemberName("settings")] Settings,
    [JsonStringEnumMemberName("create")] Create,
    [JsonStringEnumMemberName("branch")] Branch,
    [JsonStringEnumMemberName("retry_turn")] RetryTurn,
    [JsonStringEnumMemberName("edit_message")] EditMessage
}

[JsonConverter(typeof(JsonStringEnumConverter<CommandState>))]
public enum CommandState
{
    [JsonStringEnumMemberName("accepted")] Accepted,
    [JsonStringEnumMemberName("uncertain")] Uncertain
}

public sealed record ThreadSummary(string Id, string Title, double UpdatedAt, string Phase, bool Queued, string? Project)
{
    private string? projectId;
    private bool hasProjectId;
    [JsonIgnore] public bool HasProjectId => hasProjectId;
    // Legacy revision inputs distinguish filtered row insertion order. This is
    // private codec metadata, never an extra mobile response field.
    [JsonIgnore] public bool ProjectIdPrecedesProject { get; init; }
    public string? ProjectId { get => projectId; init { projectId = value; hasProjectId = true; } }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Additional { get; init; }
}

public sealed record BranchRequest(string OperationId, string TurnId, string MessageId);
public sealed record EditMessagePreview(string Revision, int LaterTurnCount);
public sealed record EditMessageRequest(string OperationId, string TurnId, string MessageId, string Revision, string Text);
public sealed record CommandResult(string OperationId, CommandState Status, CommandAction Action)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public ThreadSummary? Thread { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Additional { get; init; }
}
public sealed record MessageReceipt([property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] CommandResult? Receipt);
