using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Catalog;

namespace CodexMobile.Core.Subagents;

public interface ISubagentSource
{
    Task<SubagentPage> SubagentsAsync(string threadId, string expectedEpoch, string? cursor, CancellationToken cancellationToken);
}
public sealed class SubagentQuery(ISubagentSource source)
{
    public static void Validate(string id, string? cursor)
    {
        if (id.Length is 0 or > 128 || id.Any(value => !char.IsAsciiLetterOrDigit(value) && value is not ('_' or '-'))) throw ApiFault.InvalidRequest();
        CatalogQueries.Cursor(cursor);
    }
    public async Task<SubagentPage> ReadAsync(string id, string epoch, string? cursor, CancellationToken ct)
    {
        Validate(id, cursor); var page = await source.SubagentsAsync(id, epoch, cursor, ct).ConfigureAwait(false);
        if (page.ThreadId != id || page.Agents.Length > 20 || page.Agents.Any(agent => agent.ParentThreadId != id || !agent.ReadOnly) || JsonSerializer.SerializeToUtf8Bytes(page, ApiJson.Wire).Length > 65536)
            throw new ApiFault(502, "source_budget_exceeded", "Subagents exceeded their mobile response budget.");
        return page;
    }
}
