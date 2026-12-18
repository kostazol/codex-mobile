namespace CodexMobile.Contracts;

public sealed record PushStatus(bool Configured, string HostId, string BindingId, bool Active, long? RegisteredAt, string? LastError);
public sealed record PushTestResult(bool Queued);
public sealed record PushClientConfig(PushFirebaseConfig? Firebase);
public sealed record PushFirebaseConfig(string ApplicationId, string ApiKey, string ProjectId, string SenderId);
