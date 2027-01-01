using System.Text.Json.Serialization;

namespace CodexMobile.Contracts;

public sealed record ApiError(string Error, string Message, bool Retryable)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequiredAction { get; init; }
}
public sealed record HostIdentity(int ApiVersion, string ServerId, string AccountEpoch);
public sealed record Identity(int ApiVersion, string ServerId, string AccountEpoch, Capabilities Capabilities);
public sealed record DeviceSession(int ApiVersion, string ServerId, string AccountEpoch, Capabilities Capabilities,
    string DeviceId, string AccessToken, string RefreshToken, long AccessExpiresAt, long RefreshExpiresAt);
public sealed record Enrollment(string Secret, long ExpiresAt);
public sealed record DeviceInfo(string Id, string Name, long ExpiresAt);
public sealed record PairRequest(string Secret, string DeviceName, string OperationId);
public sealed record RefreshRequest(string RefreshToken, string OperationId);
public sealed record AddressProofRequest(string DeviceId, string Challenge);
public sealed record AddressProof(string Proof);
public sealed record RevokeRequest(string DeviceId);

public sealed record Capabilities
{
    public bool RenameThreads { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ArchiveThreads { get; init; }
    public bool CreateThreads { get; init; }
    public bool MessageBranching { get; init; }
    public bool SessionStatus { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UsageLimitContinuation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UsageLimitAutoSettings { get; init; }
    public bool SessionConnect { get; init; }
    public bool HistoricalAttachments { get; init; }
    public bool Commands { get; init; }
    public bool Attachments { get; init; }
    public bool Push { get; init; }
    public bool Composer { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ComposerPredictions { get; init; }
    public bool Plugins { get; init; }
    public bool Projects { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ScheduledTasks { get; init; }
    public bool Activity { get; init; }
    public bool Questions { get; init; }
    public bool ActivityDetails { get; init; }
    public bool Subagents { get; init; }
    public bool MessageQueue { get; init; }
    public bool Dictation { get; init; }
    public bool Timeline { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LiveEvents { get; init; }
}
