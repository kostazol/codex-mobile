using System.Text.Json.Serialization;

namespace CodexMobile.Contracts;

public sealed record Project(string Id, string Name);
public sealed record ProjectPage(int SchemaVersion, Project[] Projects, string? NextCursor, string Revision, long ObservedAt);
public sealed record ThreadFilter(string? ProjectId = null, bool Projectless = false);
public sealed record ThreadPage(int SchemaVersion, ThreadSummary[] Priority, ThreadSummary[] Recent, string? NextCursor,
    string ActivityCoverage, string Revision, long ObservedAt)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SearchCoverage { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CatalogState { get; init; }
}
