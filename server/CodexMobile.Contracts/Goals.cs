using System.Text.Json.Serialization;

namespace CodexMobile.Contracts;

public sealed record GoalPage(string ThreadId, string Revision, ThreadGoal? Goal, string[] Actions, bool CanCreate, string? UnavailableReason, string? EditUnavailableReason)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UnavailableCode { get; init; }
}
public sealed record GoalMutation(string OperationId, string ExpectedRevision, string Action,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Objective = null);
