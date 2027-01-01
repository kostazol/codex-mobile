namespace CodexMobile.Core.Commands;

public sealed record UsageLimitContinuationReadiness(bool? Allowed, long? ResetAt, string? QuotaAuthority = null);

public interface IUsageLimitContinuationSource
{
    Task<UsageLimitContinuationReadiness> CheckUsageLimitContinuationAsync(string threadId, string turnId, string epoch, CancellationToken ct);
    Task<Func<Action, Task>> PrepareUsageLimitContinuationAsync(string threadId, string turnId, string epoch, CancellationToken ct, string? quotaAuthority = null);
}
