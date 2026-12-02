namespace CodexMobile.Core.Commands;

/// <summary>A final local admission refusal proven to precede the native fork frame.</summary>
public sealed class BranchNotDispatched : ApiFault
{
    private BranchNotDispatched(ApiFault failure) : base(failure.Status, failure.Code, failure.Message, failure.Retryable, failure) { }
    public static BranchNotDispatched From(ApiFault failure) => new(failure);
}
