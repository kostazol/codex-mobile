namespace CodexMobile.Core.Push;

/// <summary>Fresh idle proof for polling sources, after the queue read and at outbox admission.</summary>
public interface IPushCompletionVerifier
{
    Task<bool> VerifyIdleAsync(string threadId, string eventId, CancellationToken cancellationToken = default);
}
