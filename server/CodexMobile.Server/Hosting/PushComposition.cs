using CodexMobile.Core.Authorization;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Push;
using CodexMobile.Core.Storage;
using CodexMobile.Infrastructure.Push;

namespace CodexMobile.Server.Hosting;

public static class PushComposition
{
    public static void AddPush(this IServiceCollection services)
    {
        services.AddSingleton<DiagnosticChats>();
        services.AddSingleton<PushDiagnostics>();
        services.AddHttpClient("push-relay", client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
        services.AddSingleton(provider =>
        {
            var settings = provider.GetRequiredService<ServerSettings>(); var auth = provider.GetRequiredService<DeviceAuthorization>(); var clock = provider.GetRequiredService<TimeProvider>();
            var relay = string.IsNullOrEmpty(settings.PushRelay) ? null : provider.GetService<IPushRelayClient>() ?? new HttpPushRelayClient(settings.PushRelay, provider.GetRequiredService<IHttpClientFactory>().CreateClient("push-relay"), clock);
            return new PushBridge(provider.GetRequiredService<IPrivateDocuments>(), settings.PushRelay, () => auth.Identity.ServerId, id => auth.Devices().Any(device => device.Id == id), relay, clock, () => provider.GetRequiredService<BackgroundFailures>().Record("push"), provider.GetRequiredService<PushDiagnostics>(), provider.GetRequiredService<DiagnosticChats>(), () => auth.SourceEpoch);
        });
        services.AddSingleton<PushWorker>(); services.AddHostedService(provider => provider.GetRequiredService<PushWorker>());
    }
}
