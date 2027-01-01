namespace CodexMobile.Contracts;

public sealed record ContextUsage(long? UsedTokens, long? ContextWindow, long? RemainingTokens, double? UsedPercent, string? UnavailableReason,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? SavedAt = null);
public sealed record LimitWindow(double RemainingPercent, long? WindowDurationMins, long? ResetsAt);
public sealed record LimitBucket(string Id, string Name, LimitWindow? Primary, LimitWindow? Secondary);
public sealed record SessionStatusPage(int SchemaVersion, string ThreadId, ContextUsage Context, LimitBucket[] Limits,
    string? LimitsUnavailableReason, bool Truncated, long ObservedAt);

public sealed record UsageLimitContinuationPage(UsageLimitContinuation? Continuation);
public sealed record UsageLimitContinuation(string ThreadId, string TurnId, string Status, long? ResetAt);
public sealed record UsageLimitAutoSetting(bool Enabled);
