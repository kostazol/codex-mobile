using System.Text.Json;
using CodexMobile.Contracts;

namespace CodexMobile.Core.History;

public interface IHistorySource
{
    Task<HistoryPage> HistoryAsync(string id, string epoch, string? cursor, bool summaryOnly, CancellationToken cancellationToken);
    // Searching for a turn to open an event window needs only its native summary.
    Task<HistoryPage> LookupHistoryAsync(string id, string epoch, string? cursor, CancellationToken ct) =>
        HistoryAsync(id, epoch, cursor, true, ct);
    Task<HistoryPage> ObserveTailAsync(string id, string epoch, CancellationToken ct) =>
        HistoryAsync(id, epoch, null, false, ct);
}
public interface IThreadWorkingDirectorySource
{
    Task<ThreadWorkingDirectoryPage> WorkingDirectoryAsync(string id, string epoch, CancellationToken ct);
}
public static class HistoryQuery
{
    public static void Validate(string id, string? cursor)
    {
        ActivityDetailQuery.Validate(id, "_", "_");
        CursorRules.Validate(cursor);
    }
    public static void ValidatePage(string id, HistoryPage page)
    {
        if (page.ThreadId != id || page.Turns.Length > 10 || JsonSerializer.SerializeToUtf8Bytes(page, ApiJson.Wire).Length > HistoryReadLimits.ResponseBytes)
            throw new ApiFault(502, "source_budget_exceeded", "History exceeded the mobile response budget.");
    }
}
