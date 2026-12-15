using CodexMobile.Contracts;

namespace CodexMobile.Core.History;

public interface ITimelineSource
{
    Task<TimelinePage> EventsAsync(string id, string turnId, string epoch, string? cursor, CancellationToken cancellationToken);

    Task<TimelinePage> EventsAsync(string id, string turnId, string epoch, string? cursor, string? completedRevision, CancellationToken cancellationToken) =>
        EventsAsync(id, turnId, epoch, cursor, cancellationToken);
}
public static class TimelineQuery
{
    public static void Validate(string id, string turnId, string? cursor)
    {
        ActivityDetailQuery.Validate(id, turnId, "_");
        CursorRules.Validate(cursor);
    }
}
