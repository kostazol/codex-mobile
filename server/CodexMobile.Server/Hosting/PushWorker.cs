using CodexMobile.Contracts;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Push;
using CodexMobile.Core.Storage;

namespace CodexMobile.Server.Hosting;

public sealed class PushWorker(ServerSettings settings, ICodexSource source, PushBridge bridge, DeviceAuthorization auth, BackgroundFailures failures, TimeProvider clock, PushDiagnostics? diagnostics = null) : BackgroundService
{
    private readonly object gate = new();
    private PushObserver? observer;
    private bool closed;
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Maintenance || !bridge.Configured) return;
        PushObserver selected;
        lock (gate)
        {
            if (closed) return;
            selected = observer = new(source, bridge, () => source is IPushSubscriptionSource native ? native.OpenPushSubscriptions() : new CatalogOnlySubscriptions(), clock, () => failures.Record("push"), auth.SourceEpoch, diagnostics);
        }
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), clock);
        // The observer owns and drains its single-flight tasks. Awaiting optional
        // acquisition here would stop later ticks from servicing delivery.
        try { do { _ = selected.TickAsync(); } while (await timer.WaitForNextTickAsync(stoppingToken)); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { await selected.DisposeAsync(); }
    }
    public Task CloseAsync()
    { lock (gate) { closed = true; return observer?.DisposeAsync().AsTask() ?? Task.CompletedTask; } }
    public override async Task StopAsync(CancellationToken ct)
    {
        var drain = CloseAsync();
        await base.StopAsync(ct); await drain;
    }
    private sealed class CatalogOnlySubscriptions : IPushSubscriptions
    {
        private readonly object gate = new();
        private bool closed;
        private readonly Dictionary<string, ThreadSummary> threads = new(StringComparer.Ordinal);
        public event Action<PushObservation>? Changed { add { } remove { } }
        public bool Available => false;
        public Task ConnectAsync(string epoch, CancellationToken ct) => Task.CompletedTask;
        public void Track(ThreadSummary thread, string epoch) { lock (gate) if (!closed && (threads.Count < 32 || threads.ContainsKey(thread.Id))) threads[thread.Id] = thread; }
        public void Refresh() { }
        public ThreadSummary[] Observed() { lock (gate) return threads.Values.ToArray(); }
        public ValueTask DisposeAsync() { lock (gate) { closed = true; threads.Clear(); } return ValueTask.CompletedTask; }
    }
}
