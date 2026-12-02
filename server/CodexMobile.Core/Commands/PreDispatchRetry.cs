namespace CodexMobile.Core.Commands;

/// <summary>A known read-only preparation refusal; never construct this after owner dispatch.</summary>
public sealed class PreDispatchRetry : ApiFault
{
    private PreDispatchRetry(ApiFault failure) : base(failure.Status, failure.Code, failure.Message, failure.Retryable) { }
    public static PreDispatchRetry From(Exception failure) => new(failure as ApiFault ??
        new ApiFault(503, "turn_retry_preparation_failed", "Could not check the Desktop chat. Refresh and try again.", true));
}
