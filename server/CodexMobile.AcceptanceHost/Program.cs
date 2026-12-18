using CodexMobile.AcceptanceHost;
using CodexMobile.Core.Codex;
using CodexMobile.Server.Hosting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Attachments;
using CodexMobile.Core;
using CodexMobile.Core.Authorization;
using Microsoft.AspNetCore.Http.Features;
using System.Text.Json;
using System.Security.Claims;


namespace CodexMobile.AcceptanceHost;

internal static class Program
{
    public static async Task Main(string[] args)
    {
        // Deliberately a separate executable: no fixture switch exists in the shipped server.
        var probeOnly = args.SequenceEqual(new[] { "--probe-peer-retirement" });
        var liveSetting = Environment.GetEnvironmentVariable("CODEX_MOBILE_LIVE_PUSH_TEST");
        if (liveSetting is not (null or "" or "1") || probeOnly && liveSetting == "1")
            throw new InvalidDataException("Unknown live push diagnostic mode.");
        var livePush = liveSetting == "1";
        if (livePush && Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true")
            throw new InvalidDataException("Live push diagnostics are local only.");
        var workspace = Environment.GetEnvironmentVariable("CODEX_MOBILE_FIXTURE_WORKSPACE") ?? throw new InvalidDataException("Explicit acceptance workspace required.");
        var state = Environment.GetEnvironmentVariable("CODEX_MOBILE_STATE") ?? throw new InvalidDataException("Explicit isolated acceptance state required.");
        workspace = PrivateDirectory.Normalize(workspace); state = PrivateDirectory.Normalize(state);
        var boundary = Path.Combine(workspace, ".local") + Path.DirectorySeparatorChar;
        if (!Console.IsInputRedirected || !state.StartsWith(boundary, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            || !Path.GetFileName(state).StartsWith("ui-bff-", StringComparison.Ordinal) || args.Length != 0 && !probeOnly)
            throw new InvalidDataException("The acceptance host requires its runner-owned state and parent input.");
        new ServerSettings { StateDirectory = state, Port = 8788, ProtectedStateDirectories = [
            Path.Combine(workspace, ".local", "bff"), Path.Combine(workspace, ".local", "windows-tray", "preview-state"),
            Path.Combine(workspace, ".local", "dotnet-windows-tray", "preview-state"), Path.Combine(workspace, ".local", "dotnet-preview", "state")
        ] }.Validate();
        if (livePush)
        {
            var local = new FileInfo(Path.Combine(workspace, ".local", "push-public.json"));
            PrivateDirectory.RejectLinks(local.DirectoryName!);
            if (local.LinkTarget is not null || Directory.Exists(local.FullName))
                throw new InvalidDataException("Invalid local Push configuration file.");
            var configFile = local.Exists ? local : new FileInfo(Path.Combine(workspace, "config", "push-public.json"));
            PrivateDirectory.RejectLinks(configFile.DirectoryName!);
            if (!configFile.Exists || (configFile.Attributes & FileAttributes.ReparsePoint) != 0 || configFile.Length > 16384)
                throw new InvalidDataException("Invalid acceptance Push configuration file.");
            using var config = JsonDocument.Parse(await File.ReadAllTextAsync(configFile.FullName));
            var relay = config.RootElement.GetProperty("relayOrigin").GetString();
            CodexMobile.Core.Push.PushBridge.ValidateRelay(relay ?? "");
            var pushClient = new
            {
                schema = 1,
                relayOrigin = relay,
                firebaseApplicationId = config.RootElement.GetProperty("firebaseApplicationId").GetString(),
                firebaseApiKey = config.RootElement.GetProperty("firebaseApiKey").GetString(),
                firebaseProjectId = config.RootElement.GetProperty("firebaseProjectId").GetString(),
                firebaseSenderId = config.RootElement.GetProperty("firebaseSenderId").GetString()
            };
            await new PrivateDocuments(state).WriteAsync("push-client.json", JsonSerializer.SerializeToUtf8Bytes(pushClient));
        }
        Directory.CreateDirectory(state);
        await using var peer = new ReferencePeer(workspace, state);
        var source = new ReferenceSource(peer, state); await source.Initialize(CancellationToken.None);
        if (probeOnly)
        {
            var callbacks = 0; var timedOut = false; var refused = false;
            try { await peer.Call("probe-delay", new { delayMs = 500 }, CancellationToken.None, (_, _) => { callbacks++; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(50)); }
            catch (OperationCanceledException) { timedOut = true; }
            try { await peer.Call("queueReady", new { id = "chat-01" }, CancellationToken.None); }
            catch (ObjectDisposedException) { refused = true; }
            if (!timedOut || !refused || peer.Active || callbacks != 0) throw new InvalidOperationException("Synthetic peer retirement failed.");
            Console.WriteLine(JsonSerializer.Serialize(new { peerRetired = true, laterCallRefused = true, staleCallbacks = callbacks })); return;
        }
        var rateClock = livePush ? null : new FixtureRateClock();
        await using var app = ServerApplication.Build(["--hosted"], builder =>
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Bff:StateDirectory"] = state, ["Bff:Port"] = "8788", ["Bff:Maintenance"] = "false", ["Bff:Native:Enabled"] = "false",
                // The live fixture exercises the same restart-time sidecar as a neutral Windows installation.
                ["Bff:PushRelay"] = null,
                ["Bff:ProtectedStateDirectories:0"] = Path.Combine(workspace, ".local", "bff"),
                ["Bff:ProtectedStateDirectories:1"] = Path.Combine(workspace, ".local", "windows-tray", "preview-state"),
                ["Bff:ProtectedStateDirectories:2"] = Path.Combine(workspace, ".local", "dotnet-windows-tray", "preview-state"),
                ["Bff:ProtectedStateDirectories:3"] = Path.Combine(workspace, ".local", "dotnet-preview", "state")
            });
            builder.Services.RemoveAll<ICodexSource>(); builder.Services.AddSingleton<ICodexSource>(source);
            builder.Services.RemoveAll<IPrivateDocuments>(); builder.Services.AddSingleton<IPrivateDocuments>(provider => new FaultDocuments(provider.GetRequiredService<PrivateDocuments>()));
            builder.Services.RemoveAll<IStorageSpaceProbe>(); builder.Services.AddSingleton<IStorageSpaceProbe>(new FaultSpace(state));
            if (rateClock is not null)
            {
                builder.Services.RemoveAll<DeviceAuthorization>();
                builder.Services.AddSingleton(provider => new DeviceAuthorization(provider.GetRequiredService<IPrivateDocuments>(),
                    provider.GetRequiredService<TimeProvider>(), rateClock));
            }
            if (livePush)
            {
                builder.Services.AddSingleton<LivePushDiagnostic>();
                builder.Services.AddHostedService(provider => provider.GetRequiredService<LivePushDiagnostic>());
            }
        });
        if (rateClock is not null)
        {
            app.MapPost("/internal/acceptance/rate-window/advance", (HttpRequest request) =>
            {
                if (request.QueryString.HasValue || request.HttpContext.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
                    throw ApiFault.InvalidRequest();
                rateClock.Advance();
                return TypedResults.Ok(new { advancedMs = DeviceAuthorization.RateWindowMs });
            }).RequireAuthorization();
        }
        if (livePush)
        {
            var diagnostic = app.Services.GetRequiredService<LivePushDiagnostic>();
            app.Use(async (http, next) =>
            {
                var device = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (http.Request.Path.StartsWithSegments("/v1/push") && device is not null && !diagnostic.Admit(device))
                { http.Response.StatusCode = 409; await http.Response.WriteAsJsonAsync(new { error = "synthetic_device_conflict" }); return; }
                await next(http);
                if (http.Request.Method == "POST" && http.Request.Path == "/v1/push/test" && http.Response.StatusCode == 200 && device is not null)
                    diagnostic.Schedule(device);
            });
        }
        source.Invalidated = app.Services.GetRequiredService<CodexMobile.Core.History.LazyHistoryIndex>().Invalidate;
        await app.RunAsync();
    }

    private sealed class FixtureRateClock : TimeProvider
    {
        private readonly DateTimeOffset start = System.GetUtcNow();
        private readonly long timestamp = System.GetTimestamp();
        private long offsetMs;

        public override DateTimeOffset GetUtcNow() =>
            start.Add(System.GetElapsedTime(timestamp)).AddMilliseconds(Interlocked.Read(ref offsetMs));

        public void Advance() => Interlocked.Add(ref offsetMs, DeviceAuthorization.RateWindowMs);
    }
}
