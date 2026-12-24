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
        services.AddSingleton<PushClientConfiguration>();
        services.AddHttpClient("push-relay", client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
        services.AddSingleton(provider =>
        {
            var settings = provider.GetRequiredService<ServerSettings>(); var auth = provider.GetRequiredService<DeviceAuthorization>(); var clock = provider.GetRequiredService<TimeProvider>();
            IPushRelayClient ClientFor(string origin) => provider.GetService<IPushRelayClient>() ??
                new HttpPushRelayClient(origin, provider.GetRequiredService<IHttpClientFactory>().CreateClient("push-relay"), clock);
            async Task<(string Origin, IPushRelayClient Client)?> ResolveRelayAsync(CancellationToken ct)
            {
                var origin = await provider.GetRequiredService<PushClientConfiguration>().ReadFallbackRelayAsync(ct).ConfigureAwait(false);
                return origin is null ? null : (origin, ClientFor(origin));
            }
            var client = string.IsNullOrEmpty(settings.PushRelay) ? null : ClientFor(settings.PushRelay);
            return new PushBridge(provider.GetRequiredService<IPrivateDocuments>(), settings.PushRelay, () => auth.Identity.ServerId,
                id => auth.Devices().Any(device => device.Id == id), client, clock,
                () => provider.GetRequiredService<BackgroundFailures>().Record("push"), provider.GetRequiredService<PushDiagnostics>(),
                provider.GetRequiredService<DiagnosticChats>(), () => auth.SourceEpoch, ResolveRelayAsync, () => auth.Identity.AccountEpoch);
        });
        services.AddSingleton<PushWorker>(); services.AddHostedService(provider => provider.GetRequiredService<PushWorker>());
    }
}
