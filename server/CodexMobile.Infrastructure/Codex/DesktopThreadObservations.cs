using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Source-version admission around the independently owned Desktop observer.</summary>
public sealed class DesktopThreadObservations(DesktopSubscriptions subscriptions) : IThreadObservations
{
    public (long Bytes, int ProjectionPeakBytes) Traffic => subscriptions.Traffic;
    private readonly object gate = new();
    private long version;
    private bool closed;
    public async Task ConnectAsync(CancellationToken cancellationToken) => await subscriptions.TryConnectAsync(cancellationToken).ConfigureAwait(false);
    public void Reset(long sourceVersion)
    {
        lock (gate)
        {
            if (sourceVersion < version || closed) return;
            version = sourceVersion;
            foreach (var thread in subscriptions.Observed()) subscriptions.Unwatch(thread.Id);
        }
    }
    public void Track(ThreadSummary thread, long sourceVersion)
    { lock (gate) { Check(sourceVersion); subscriptions.Track(thread); } }
    public void Unwatch(string id, long sourceVersion)
    { lock (gate) { Check(sourceVersion); subscriptions.Unwatch(id); } }
    public ThreadSummary[] Observed() { lock (gate) return subscriptions.Observed(); }
    public async Task RefreshCatalogAsync(ThreadSummary[] threads, long sourceVersion, CancellationToken cancellationToken)
    {
        Task reading;
        lock (gate) { Check(sourceVersion); reading = subscriptions.RefreshCatalogAsync(threads, cancellationToken); }
        await reading.ConfigureAwait(false);
        lock (gate) Check(sourceVersion);
    }
    private void Check(long sourceVersion) { if (closed || version != sourceVersion) throw ApiFault.SourceChanged(); }
    public Task<ContextMeasurement?> ContextAsync(ThreadSummary thread, long sourceVersion, CancellationToken cancellationToken)
    {
        Task<System.Text.Json.Nodes.JsonObject?> reading;
        // TokenUsageAsync tracks synchronously before its first await. Reset
        // cannot be followed by a delayed old-source Track from this operation.
        lock (gate) { Check(sourceVersion); reading = subscriptions.TokenUsageAsync(thread, cancellationToken); }
        return ReadAsync(reading, sourceVersion, cancellationToken);
    }
    private async Task<ContextMeasurement?> ReadAsync(Task<System.Text.Json.Nodes.JsonObject?> reading, long sourceVersion, CancellationToken cancellationToken)
    {
        var value = await reading.ConfigureAwait(false); cancellationToken.ThrowIfCancellationRequested();
        lock (gate) Check(sourceVersion);
        return value is null ? null : UsageProjection.Measurement(JsonSerializer.SerializeToElement(value, ApiJson.Wire));
    }
    public ValueTask DisposeAsync() { lock (gate) closed = true; return subscriptions.DisposeAsync(); }
}
