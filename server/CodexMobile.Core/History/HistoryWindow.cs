using System.Collections.Immutable;
using CodexMobile.Contracts;
using static CodexMobile.Core.History.HistoryWire;

namespace CodexMobile.Core.History;

/// <summary>A continuation from an admitted, immutable slice of a single turn.</summary>
internal sealed record HistoryWindow(string Token, string? NextSource, ImmutableHashSet<string> Boundaries,
    string Fingerprint, bool Running, double? StartedAt)
{
    // A live append changes the summary, not an already issued boundary within
    // that turn. Completion must use a fresh projection of the final answer.
    public bool Matches(HistoryTurn turn, string fingerprint) =>
        fingerprint == Fingerprint || (Running && turn.Status == "inProgress" && turn.StartedAt == StartedAt);

    public static HistoryIndexEntry Bind(HistoryIndexEntry entry, HistoryTurn turn, long version,
        HistoryWindow? previous, string? next)
    {
        var boundaries = previous?.Boundaries ?? ImmutableHashSet<string>.Empty;
        if (next is not null)
        {
            var digest = Hash(next);
            if (boundaries.Contains(digest) || boundaries.Count >= 256) throw LazyGroupProjection.Unavailable();
            boundaries = boundaries.Add(digest);
        }
        var token = Hash(new { entry.Epoch, version, entry.ThreadId, entry.TurnId, entry.Fingerprint,
            start = previous?.NextSource, next, revision = Revision(entry.Root) });
        var window = new HistoryWindow(token, next, boundaries, entry.Fingerprint, turn.Status == "inProgress", turn.StartedAt);
        return entry with { Window = window, Size = entry.Size + (next?.Length ?? 0) * sizeof(char) + 128 + boundaries.Count * 128 };
    }
}
