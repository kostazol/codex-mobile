namespace CodexMobile.Contracts;

public sealed record CreateThreadRequest(string OperationId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? ProjectId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? FromThreadId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Projectless = false);
public sealed record RenameThreadRequest(string OperationId, string Name);
public sealed record ArchiveThreadRequest(string OperationId);
public sealed record ArchiveThreadResult(string OperationId, CommandState Status, string ThreadId, bool? Archived);
