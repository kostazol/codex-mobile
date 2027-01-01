using CodexMobile.Core.Status;

namespace CodexMobile.Server.Hosting;

public sealed class UsageLimitContinuationWorker(UsageLimitContinuations continuations, ILogger<UsageLimitContinuationWorker> logger, TimeProvider clock) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!continuations.CanWatch) return;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
                try { await continuations.ProcessAsync(stoppingToken); }
                catch (Exception error) when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                { logger.LogWarning("The PC could not check pending usage-limit continuations."); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
