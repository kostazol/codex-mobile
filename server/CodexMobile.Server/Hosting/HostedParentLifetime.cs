namespace CodexMobile.Server.Hosting;

/// <summary>Pipe EOF and ordinary stop share the server's existing owned drain.</summary>
public sealed class HostedParentLifetime(Stream input, IHostApplicationLifetime application) : BackgroundService
{
    private readonly CancellationTokenSource reading = new();
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, reading.Token);
        try
        {
            var buffer = new byte[256];
            while (await input.ReadAsync(buffer, cancelled.Token).ConfigureAwait(false) != 0) { }
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { return; }
        catch (ObjectDisposedException) when (cancelled.IsCancellationRequested) { return; }
        catch (IOException) { /* A lost parent pipe has the same meaning as EOF. */ }
        if (!cancelled.IsCancellationRequested) application.StopApplication();
    }
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await reading.CancelAsync().ConfigureAwait(false); input.Dispose();
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }
    public override void Dispose()
    { reading.Cancel(); input.Dispose(); base.Dispose(); reading.Dispose(); }
}
