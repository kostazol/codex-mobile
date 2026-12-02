using System.Net;
using CodexMobile.Core.Push;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Infrastructure.Push;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace CodexMobile.Server.Hosting;

/// <summary>Separate opt-in relay mode of the same portable executable; never loads Codex/BFF state.</summary>
public static class PushRelayHost
{
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.ClearProviders().AddSimpleConsole(); builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.Configure<KestrelServerOptions>(options => { options.AddServerHeader = false; options.Limits.MaxRequestBodySize = null; options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10); });
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(65));
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(provider =>
        {
            var settings = provider.GetRequiredService<IConfiguration>().GetSection("Relay").Get<PushRelaySettings>() ?? new(); settings.Validate(); return settings;
        });
        builder.Services.AddHttpClient("push-fcm", client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
        builder.Services.AddSingleton<IPushTransport>(provider =>
        {
            var settings = provider.GetRequiredService<PushRelaySettings>();
            var file = new FileInfo(settings.CredentialFile);
            PrivateDirectory.RejectLinks(file.DirectoryName!);
            if (!file.Exists || file.LinkTarget is not null || (file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > 65536) throw new InvalidDataException("A private Firebase credential file is required.");
            return new FcmTransport(File.ReadAllText(file.FullName), provider.GetRequiredService<IHttpClientFactory>().CreateClient("push-fcm"), provider.GetRequiredService<TimeProvider>());
        });
        builder.Services.AddSingleton(provider => new SqliteRelayStore(provider.GetRequiredService<PushRelaySettings>().StateDirectory));
        builder.Services.AddSingleton<IRelayStore>(provider => provider.GetRequiredService<SqliteRelayStore>());
        builder.Services.AddSingleton<PushRelay>(); builder.Services.AddHostedService<RelayLifetime>();
        builder.Services.AddSingleton(provider => new RelayIngress(provider.GetRequiredService<PushRelaySettings>().IngressKeyFile));
        configure?.Invoke(builder);
        var app = builder.Build(); var settings = app.Services.GetRequiredService<PushRelaySettings>();
        app.Urls.Clear(); app.Urls.Add($"http://{IPAddress.Loopback}:{settings.Port}");
        app.Run(async http =>
        {
            http.Response.Headers.CacheControl = "no-store"; http.Response.Headers.XContentTypeOptions = "nosniff";
            RelayResponse result;
            try
            {
                var peer = settings.Enabled ? http.RequestServices.GetRequiredService<RelayIngress>().Peer(http) : null;
                result = !settings.Enabled
                    ? new(503, System.Text.Json.JsonSerializer.SerializeToElement(new { error = "push_unconfigured" }))
                    : peer is null
                        ? new(403, System.Text.Json.JsonSerializer.SerializeToElement(new { error = "ingress_required" }))
                        : await http.RequestServices.GetRequiredService<PushRelay>().HandleAsync(new(http.Request.Method, http.Request.Path.Value ?? "", peer, http.Request.Headers.ContainsKey("Origin"), http.Request.ContentLength, http.Request.Body), http.RequestAborted);
            }
            catch { result = new(503, System.Text.Json.JsonSerializer.SerializeToElement(new { error = "service_unavailable" })); }
            http.Response.StatusCode = result.Status; await http.Response.WriteAsJsonAsync(result.Body, http.RequestAborted);
        });
        return app;
    }
    private sealed class RelayLifetime(IServiceProvider provider, PushRelaySettings settings, TimeProvider clock, RelayIngress ingress) : IHostedService
    {
        private StateLease? lease;
        private readonly CancellationTokenSource stop = new();
        private Task? worker;
        private PushRelay? relay;
        public async Task StartAsync(CancellationToken ct)
        {
            if (!settings.Enabled) return;
            await ingress.InitializeAsync(ct);
            lease = await StateLease.AcquireAsync(settings.StateDirectory, settings.Port, ct);
            try { relay = provider.GetRequiredService<PushRelay>(); worker = Sweep(); }
            catch { await lease.DisposeAsync(); lease = null; throw new InvalidOperationException("Push relay initialization failed."); }
        }
        private async Task Sweep()
        {
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
            try { do { try { await relay!.SweepAsync(stop.Token); } catch (Exception) when (!stop.IsCancellationRequested) { /* retry retention on next owned tick, no sensitive exception logging */ } } while (await timer.WaitForNextTickAsync(stop.Token)); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
        public async Task StopAsync(CancellationToken ct)
        {
            // Close admission before waiting for admitted delivery/retention work.
            var drain = relay?.DisposeAsync().AsTask() ?? Task.CompletedTask;
            var failures = new List<Exception>();
            async Task Settle(Task task)
            { try { await task; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } catch (Exception error) { failures.Add(error); } }
            try
            {
                await Settle(stop.CancelAsync());
                if (worker is not null) await Settle(worker);
                await Settle(drain);
            }
            finally { if (lease is not null) { await lease.DisposeAsync(); lease = null; } }
            if (failures.Count > 0) throw new AggregateException("Push relay shutdown failed.", failures);
        }
    }
}

public sealed class PushRelaySettings
{
    public bool Enabled { get; init; }
    public int Port { get; init; } = 8791;
    public string StateDirectory { get; init; } = "";
    public string CredentialFile { get; init; } = "";
    public string? IngressKeyFile { get; init; }
    public string[] ProtectedStateDirectories { get; init; } = [];
    public void Validate()
    {
        if (Port is < 1024 or > 65535 or 8787 or 8789 or 8790) throw new InvalidDataException("Choose an independent relay preview port.");
        if (IngressKeyFile is not null && !Path.IsPathFullyQualified(IngressKeyFile)) throw new InvalidDataException("An explicit private ingress credential file is required.");
        if (!Enabled) return;
        var root = PrivateDirectory.Normalize(StateDirectory);
        if (Path.GetPathRoot(root) == root || ProtectedStateDirectories.Length < 2 || ProtectedStateDirectories.Any(item => PrivateDirectory.Overlaps(root, item))) throw new InvalidDataException("Relay state must exclude existing deployments.");
        if (!Path.IsPathFullyQualified(CredentialFile)) throw new InvalidDataException("An explicit private credential file is required.");
    }
}
