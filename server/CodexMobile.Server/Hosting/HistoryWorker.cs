using CodexMobile.Contracts;
using CodexMobile.Core.Catalog;
using CodexMobile.Core.Codex;
using CodexMobile.Core.History;
using CodexMobile.Core.Storage;

namespace CodexMobile.Server.Hosting;

/// <summary>One host-owned polling loop for history and catalog observations.</summary>
public sealed class HistoryWorker(ServerSettings settings, SourceBoundary boundary, ICodexSource source,
    LazyHistoryIndex history, BackgroundFailures failures, TimeProvider clock) : BackgroundService
{
    private volatile bool accepting = true;
    private string? epoch;
    private long lastIdentity;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Maintenance) return;
        var seed = Seed(stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                var phase = "identity";
                try
                {
                    if (epoch is null || clock.GetElapsedTime(lastIdentity) >= TimeSpan.FromSeconds(10))
                    { epoch = await boundary.EnsureAsync(stoppingToken).ConfigureAwait(false); lastIdentity = clock.GetTimestamp(); }
                    phase = "cache";
                    if (accepting) await history.MaintainAsync(epoch, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch { failures.Record(phase); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { await seed.ConfigureAwait(false); }
    }

    private async Task Seed(CancellationToken ct)
    {
        try
        {
            var current = await boundary.EnsureAsync(ct).ConfigureAwait(false);
            if (source is IThreadCatalogSource catalog) await catalog.ThreadsAsync(current, null, new ThreadFilter(), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch { failures.Record("seed"); }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    { accepting = false; return base.StopAsync(cancellationToken); }
}
