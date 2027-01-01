using CodexMobile.Core.Status;

namespace CodexMobile.Server.Hosting;

public sealed class UsageLimitContinuationWorker(UsageLimitContinuations continuations, ILogger<UsageLimitContinuationWorker> logger, TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await continuations.ProcessAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch { logger.LogWarning("The PC could not check pending usage-limit continuations."); }
        }
    }
}
