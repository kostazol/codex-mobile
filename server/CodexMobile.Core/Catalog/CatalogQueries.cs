using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;

namespace CodexMobile.Core.Catalog;

public interface IProjectCatalogSource
{
    Task<ProjectPage> ProjectsAsync(string expectedEpoch, string? cursor, string query, CancellationToken cancellationToken);
}
public interface IThreadCatalogSource
{
    Task<ThreadPage> ThreadsAsync(string expectedEpoch, string? cursor, ThreadFilter filter, CancellationToken cancellationToken);
    Task<ThreadPage> SearchThreadsAsync(string expectedEpoch, string deviceId, string? cursor, ThreadFilter filter, string query, CancellationToken cancellationToken) =>
        Task.FromException<ThreadPage>(new ApiFault(501, "not_supported", "Update the PC backend to search the complete chat catalog."));
}
public sealed class CatalogQueries(IProjectCatalogSource projects, IThreadCatalogSource threads)
{
    public static void Cursor(string? cursor)
    { CursorRules.Validate(cursor); }
    public static void Query(string query)
    { if (query.EnumerateRunes().Count() > 160) throw ApiFault.InvalidRequest(); }
    public static void Filter(ThreadFilter filter)
    {
        if (filter.ProjectId is { } id && (id.Length is 0 or > 128 || id.Any(value => !char.IsAsciiLetterOrDigit(value) && value is not ('_' or '-')))) throw ApiFault.InvalidRequest();
        if (filter.Projectless && filter.ProjectId is not null) throw new ApiFault(400, "invalid_filter", "Choose a project or projectless chats, not both.");
    }
    public async Task<ProjectPage> ProjectsAsync(string expectedEpoch, string? cursor, string query, CancellationToken cancellationToken)
    {
        Cursor(cursor); Query(query);
        var page = await projects.ProjectsAsync(expectedEpoch, cursor, query, cancellationToken).ConfigureAwait(false);
        if (JsonSerializer.SerializeToUtf8Bytes(page, ApiJson.Wire).Length > 65536) throw new ApiFault(502, "source_budget_exceeded", "Project list exceeded its response budget.");
        return page;
    }
    public async Task<ThreadPage> ThreadsAsync(string expectedEpoch, string? cursor, ThreadFilter filter, CancellationToken cancellationToken,
        string query = "", string deviceId = "")
    {
        Cursor(cursor); Filter(filter); Query(query);
        var page = string.IsNullOrWhiteSpace(query)
            ? await threads.ThreadsAsync(expectedEpoch, cursor, filter, cancellationToken).ConfigureAwait(false)
            : await threads.SearchThreadsAsync(expectedEpoch, deviceId, cursor, filter, query, cancellationToken).ConfigureAwait(false);
        if (JsonSerializer.SerializeToUtf8Bytes(page, ApiJson.Wire).Length > 65536) throw new ApiFault(502, "source_budget_exceeded", "Chat list exceeded its byte budget.");
        return page;
    }
}
