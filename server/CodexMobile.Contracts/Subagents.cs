namespace CodexMobile.Contracts;

public sealed record SubagentSummary(string Id, string ParentThreadId, string Title, string? Nickname, string? Role,
    string? AgentPath, string Phase, double UpdatedAt, bool ReadOnly);
public sealed record SubagentPage(int SchemaVersion, string ThreadId, string? ParentThreadId, SubagentSummary[] Agents,
    string? NextCursor, bool Truncated, string Revision, long ObservedAt);
