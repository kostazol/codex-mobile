using CodexMobile.Contracts;

namespace CodexMobile.Infrastructure.Codex;

public interface IThreadObservations : IAsyncDisposable
{
    (long Bytes, int ProjectionPeakBytes) Traffic { get; }
    Task ConnectAsync(CancellationToken cancellationToken);
    void Reset(long sourceVersion);
    void Track(ThreadSummary thread, long sourceVersion);
    void Unwatch(string id, long sourceVersion);
    ThreadSummary[] Observed();
    Task RefreshCatalogAsync(ThreadSummary[] threads, long sourceVersion, CancellationToken cancellationToken) => Task.CompletedTask;
    Task<ContextMeasurement?> ContextAsync(ThreadSummary thread, long sourceVersion, CancellationToken cancellationToken);
}
