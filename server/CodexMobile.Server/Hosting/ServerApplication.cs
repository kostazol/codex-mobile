using CodexMobile.Contracts;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Status;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Server.Endpoints;
using CodexMobile.Server.Hosting;
using CodexMobile.Server.Http;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace CodexMobile.Server.Hosting;

/// <summary>The same portable API composition for the executable and test-owned hosts.</summary>
public static class ServerApplication
{
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var hosted = args.Contains("--hosted", StringComparer.Ordinal);
        if (hosted && !Console.IsInputRedirected) throw new InvalidDataException("Hosted mode requires its parent's redirected input pipe.");
        var builder = WebApplication.CreateBuilder(args.Where(value => value != "--hosted").ToArray());
        builder.Logging.ClearProviders().AddSimpleConsole();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddSingleton(provider =>
        {
            var settings = provider.GetRequiredService<IConfiguration>().GetSection("Bff").Get<ServerSettings>()
                ?? throw new InvalidDataException("Explicit isolated Bff settings are required.");
            settings.Validate(); return settings;
        });
        builder.Services.Configure<KestrelServerOptions>(options => { options.AddServerHeader = false; options.Limits.MaxRequestBodySize = 768 * 1024; });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<CodexMobile.Core.Dictation.DictationCache>();
        builder.Services.AddSingleton(provider => new PrivateDocuments(provider.GetRequiredService<ServerSettings>().StateDirectory));
        builder.Services.AddSingleton<IPrivateDocuments>(provider => provider.GetRequiredService<PrivateDocuments>());
        builder.Services.AddSingleton<DeviceAuthorization>();
        builder.Services.AddAttachmentStorage();
        builder.Services.AddCommands();
        builder.Services.AddCodexSource();
        builder.Services.AddSingleton<CodexMobile.Core.Observation.LiveEventHub>();
        builder.Services.AddSingleton<SourceBoundary>();
        builder.Services.AddSingleton<DesktopHookObservations>();
        builder.Services.AddSingleton<ServerLifetime>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<ServerLifetime>());
        builder.Services.AddNativeProjectWorker();
        builder.Services.AddStorageMaintenance();
        builder.Services.AddSingleton<UsageLimitAutoSettings>();
        builder.Services.AddSingleton<UsageLimitContinuations>();
        builder.Services.AddSingleton<UsageLimitContinuationWorker>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<UsageLimitContinuationWorker>());
        builder.Services.AddSingleton<CapacityRetries>();
        builder.Services.AddSingleton<CapacityRetryWorker>();
        builder.Services.AddHostedService(provider => provider.GetRequiredService<CapacityRetryWorker>());
        builder.Services.AddPush();
        builder.Services.AddDesktopApplication();
        if (hosted) builder.Services.AddHostedService(provider => new HostedParentLifetime(CodexMobile.Infrastructure.Hosting.ParentInput.Open(), provider.GetRequiredService<IHostApplicationLifetime>()));
        builder.Services.AddSingleton<HttpMetrics>(); builder.Services.AddSingleton<ReadinessProbe>();
        builder.Services.AddAuthentication(DeviceAuthentication.SchemeName).AddScheme<AuthenticationSchemeOptions, DeviceAuthentication>(DeviceAuthentication.SchemeName, _ => { });
        builder.Services.AddAuthorization(options => options.FallbackPolicy = new AuthorizationPolicyBuilder(DeviceAuthentication.SchemeName).RequireAuthenticatedUser().Build());
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(65));
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.TypeInfoResolver = ApiJson.Wire.TypeInfoResolver;
            options.SerializerOptions.Encoder = ApiJson.Wire.Encoder;
            options.SerializerOptions.Converters.Add(new Utf16StringConverter());
        });
        configure?.Invoke(builder);
        var app = builder.Build();
        app.Lifetime.ApplicationStopping.Register(app.Services.GetRequiredService<CodexMobile.Core.Commands.CommandRuntime>().Close);
        var settings = app.Services.GetRequiredService<ServerSettings>();
        app.Urls.Clear(); app.Urls.Add(settings.Url);
        if (settings.MobileListener is { } mobile) app.Urls.Add(mobile.Url(settings.Port));
        app.UseMiddleware<HttpMetricsMiddleware>(); app.UseMiddleware<ApiFailures>();
        app.UseMiddleware<MobileIngressBoundary>();
        app.UseAuthentication(); app.UseAuthorization();
        app.UseMiddleware<RequestSourceCapture>();
        app.MapHost(); app.MapAuthorization(); app.MapStatus(); app.MapCatalog(); app.MapScheduledTasks(); app.MapSubagents(); app.MapActivityDetails(); app.MapAttachmentUploads(); app.MapHistoricalMedia(); app.MapHistory(); app.MapObservations(); app.MapTurnRetry(); app.MapEditMessage(); app.MapQuestionAnswers(); app.MapComposer(); app.MapChatCommands(); app.MapGoals(); app.MapChatLifecycle(); app.MapChatArchive(); app.MapPcQueue(); app.MapStorage(); app.MapDiagnostics();
        app.MapDictation();
        app.MapUsageLimitContinuations();
        app.MapPush();
        app.MapPushDiagnostics();
        app.MapDiagnosticChats();
        app.MapDesktopHooks();
        app.MapDesktopApplication();
        return app;
    }
}
