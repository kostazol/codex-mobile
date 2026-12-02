using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Storage;
using CodexMobile.Infrastructure.Persistence;

namespace CodexMobile.Server.Hosting;

public static class StorageComposition
{
    public static void AddStorageMaintenance(this IServiceCollection services)
    {
        services.AddSingleton<CommandRuntime>();
        services.AddSingleton<BackgroundFailures>();
        services.AddSingleton<IStorageIndexesReader>(provider => new StorageIndexReader(provider.GetRequiredService<IPrivateDocuments>(), provider.GetRequiredService<ServerSettings>().StateDirectory, provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<StorageStatus>(); services.AddSingleton<StorageMaintenance>();
        services.AddHostedService<StorageWorker>();
        services.AddSingleton<HistoryWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<HistoryWorker>());
    }
}

internal sealed class StorageWorker(StorageMaintenance maintenance, ServerSettings settings, TimeProvider clock, CodexMobile.Core.Dictation.DictationCache? dictation = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Maintenance) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                dictation?.Prune();
                try { _ = await maintenance.RunAsync(stoppingToken).ConfigureAwait(false); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch { /* The shared pass records one bounded failure count. */ }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
