namespace CodexMobile.Core.Commands;

public sealed record UsageLimitContinuationReadiness(bool? Allowed, long? ResetAt, string? QuotaAuthority = null);
public sealed record UsageLimitCandidate(string ThreadId, string TurnId);
public sealed record UsageLimitCandidates(UsageLimitCandidate[] Candidates, string? NextCursor);

public interface IUsageLimitContinuationSource
{
    Task<UsageLimitCandidates> DiscoverUsageLimitFailuresAsync(string epoch, string? cursor, CancellationToken ct) =>
        Task.FromResult(new UsageLimitCandidates([], null));

    Task<UsageLimitContinuationReadiness> CheckUsageLimitContinuationAsync(string threadId, string turnId, string epoch, CancellationToken ct);
    Task<Func<Action, Task>> PrepareUsageLimitContinuationAsync(string threadId, string turnId, string epoch, CancellationToken ct, string? quotaAuthority = null);
}
