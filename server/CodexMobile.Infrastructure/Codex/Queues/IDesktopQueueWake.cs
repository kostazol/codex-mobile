namespace CodexMobile.Infrastructure.Codex.Queues;

/// <summary>Requests that the local Windows host wake an already persisted Desktop queue.</summary>
public interface IDesktopQueueWake
{
    Task<bool> AvailableAsync(string threadId, CancellationToken ct);
    Task<bool> RequestAsync(string threadId, Action verify, CancellationToken ct);
}
