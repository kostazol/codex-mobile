namespace CodexMobile.Contracts;

public sealed record DesktopApplicationStatus(int SchemaVersion, bool Supported, bool? Running, string? HostInstance, bool CanStart, string? UnavailableReason);
public sealed record DesktopApplicationStart(string OperationId, string ExpectedHost);
public sealed record DesktopApplicationResult(string OperationId, string Status, bool? Running);
