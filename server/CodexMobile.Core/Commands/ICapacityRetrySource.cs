namespace CodexMobile.Core.Commands;

public sealed record CapacityRetryCandidate(string ThreadId, string TurnId, string? Owner);
public sealed record CapacityRetryCandidates(CapacityRetryCandidate[] Candidates, string? NextCursor);

public enum CapacityRetryState { SameFailure, Awaiting, Overloaded, Succeeded, Stopped, Stale }

public sealed record CapacityRetryObservation(CapacityRetryState State, string? TurnId, string? Owner);

/// <summary>Finds terminal overloads and verifies the exact next turn after a retry.</summary>
public interface ICapacityRetrySource
{
    bool SupportsCapacityRetry { get; }
    Task<CapacityRetryCandidates> DiscoverCapacityFailuresAsync(string epoch, string? cursor, CancellationToken ct);
    Task<CapacityRetryObservation> ObserveCapacityRetryAsync(string threadId, string failedTurnId, string epoch, CancellationToken ct);
}
