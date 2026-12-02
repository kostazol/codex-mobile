namespace CodexMobile.Contracts;

public sealed record PushStatus(bool Configured, string HostId, string BindingId, bool Active, long? RegisteredAt, string? LastError);
public sealed record PushTestResult(bool Queued);
