namespace CodexMobile.Core.Queues;

public interface ILegacyQueueRecoveryPolicy
{
    bool AllowUnscopedRecovery { get; }
}
