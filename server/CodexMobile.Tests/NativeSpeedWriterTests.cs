using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.Observation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeSpeedWriterTests
{
    private static NativeCodexSource Configure(NativeSourcePeer native, DesktopPeerFixture desktop, INativeMessageOwner writer)
    {
        native.ExtraSend = (stream, request) =>
        {
            switch (request.GetProperty("method").GetString())
            {
                case "model/list": stream.Reply(request, new { data = new[] { new { model = "model", supportedReasoningEfforts = new[] { new { reasoningEffort = "low" } }, defaultReasoningEffort = "low", serviceTiers = new[] { new { id = "priority", name = "Fast" } } } } }); break;
                case "plugin/installed": stream.Reply(request, new { marketplaces = Array.Empty<object>() }); break;
                case "configRequirements/read": stream.Reply(request, new { requirements = (object?)null }); break;
                default: throw new InvalidOperationException("Owned Desktop speed uses IPC settings only.");
            }
        };
        var messages = new NativeMessages(native.Context, native.Observations, new NativeComposerCatalog(native.Context, native.Clock), new NativeSessionConnection(native.Context, native.Rpc, native.Observations), writer);
        return new(native.Context, native.Observations, native.Clock, messages: messages);
    }
    [Fact(Timeout = 60000)]
    public async Task SpeedHttpUsesRealPartialOwnerCasAndRechecksLogoutOrExpiryAtTheQueuedWriter()
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var expire in new[] { false, true })
        {
            await using var desktop = await DesktopPeerFixture.CreateAsync(); await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop.Subscriptions));
            var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop.Subscriptions); var writer = new ObservedMessageOwner(new NativeMessageOwner(reads, desktop.Commands));
            var clock = new AccountClock(); await using var server = new ServerFixture { OverrideSource = Configure(native, desktop, writer), ConfigureServices = services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock); } }; server.UseRealHttp();
            var (phone, _) = await server.Phone(); using var client = phone; var (other, session) = await server.Phone(); using var second = other;
            ComposerOptions options;
            try { options = (await client.GetFromJsonAsync<ComposerOptions>("/v1/threads/fixture/composer", ApiJson.Wire, ct))!; }
            catch (HttpRequestException failure)
            {
                // No payloads, paths, tokens or conversation IDs. Keep evidence
                // of a future transient setup failure before fixture disposal.
                throw new InvalidOperationException("Composer setup failed; native methods=" + string.Join(",", native.Requests.TakeLast(12).Select(value => value.GetProperty("method").GetString())) + "; desktop=" + desktop.Stream.Diagnostics(), failure);
            }
            Assert.Equal("priority", options.Speed.SelectedTier);
            var request = new ComposerSpeedChange(Guid.NewGuid().ToString(), "model", "low", null, new("model", "low", "priority")); Task? blocking = null;
            writer.BeforeModel = async () => { desktop.Stream.BlockBodyWrites = true; desktop.Stream.BodyWriteRelease = new(TaskCreationOptions.RunContinuationsAsynchronously); blocking = desktop.Client.RequestAsync(DesktopOperation.ReadModelSettings, new { conversationId = "fixture" }, "owner", ct); await desktop.Stream.BodyWriteStarted.Task.WaitAsync(ct); };
            try
            {
                var sending = client.PostAsJsonAsync("/v1/threads/fixture/composer/speed", request, ApiJson.Wire, ct); await writer.Queued.Task.WaitAsync(ct); var headers = desktop.Stream.HeaderWrites;
                if (expire) clock.Now = clock.Now.AddDays(1); else { using var logout = await client.PostAsync("/v1/auth/logout", null, ct); logout.EnsureSuccessStatusCode(); }
                desktop.Stream.BodyWriteRelease!.TrySetResult(); await blocking!;
                if (await Task.WhenAny(sending, desktop.Operations.Reader.WaitToReadAsync(ct).AsTask()) != sending && desktop.Operations.Reader.TryRead(out var unsafeWrite)) desktop.Stream.Reply(unsafeWrite, new { applied = true });
                using var denied = await sending; Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode); Assert.Equal(headers, desktop.Stream.HeaderWrites); Assert.False(desktop.Operations.Reader.TryRead(out _));
                using var journal = JsonDocument.Parse((await server.Services.GetRequiredService<IPrivateDocuments>().ReadAsync("operations.json", 131072, ct))!); var failure = journal.RootElement.GetProperty("rows").EnumerateObject().Single().Value.GetProperty("failure"); Assert.Equal(401, failure.GetProperty("status").GetInt32()); Assert.Equal(expire ? "access_expired" : "device_revoked", failure.GetProperty("code").GetString());
                if (expire)
                {
                    using var refresh = await second.PostAsJsonAsync("/v1/auth/refresh", new RefreshRequest(session.RefreshToken, Guid.NewGuid().ToString()), ApiJson.Wire, ct); refresh.EnsureSuccessStatusCode(); var restored = (await refresh.Content.ReadFromJsonAsync<DeviceSession>(ApiJson.Wire, ct))!; second.DefaultRequestHeaders.Authorization = new("Bearer", restored.AccessToken);
                }
                writer.BeforeModel = null; var retry = second.PostAsJsonAsync("/v1/threads/fixture/composer/speed", request, ApiJson.Wire, ct); var write = await desktop.Operations.Reader.ReadAsync(ct);
                Assert.Equal("thread-follower-update-thread-settings", write["method"]!.GetValue<string>()); var parameters = write["params"]!.AsObject(); var settings = parameters["threadSettings"]!.AsObject(); Assert.Equal(3, settings.Count); Assert.Equal("model", settings["model"]!.GetValue<string>()); Assert.Equal("low", settings["effort"]!.GetValue<string>()); Assert.True(settings.ContainsKey("serviceTier")); Assert.Null(settings["serviceTier"]);
                Assert.Equal("model", parameters["condition"]!["ifModelEquals"]!.GetValue<string>()); Assert.Equal("low", parameters["condition"]!["ifEffortEquals"]!.GetValue<string>());
                var snapshot = desktop.Snapshot(); snapshot["latestThreadSettings"]!["serviceTier"] = null; desktop.SetSnapshot(snapshot, 2); desktop.EmitSnapshot(); desktop.Stream.Reply(write, new { applied = true });
                using var accepted = await retry; accepted.EnsureSuccessStatusCode(); Assert.Equal(CommandState.Accepted, (await accepted.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!.Status);
                Assert.Equal(1, desktop.Stream.Methods.Count(method => method == "thread-follower-update-thread-settings")); Assert.DoesNotContain(native.Requests, value => value.GetProperty("method").GetString() is "thread/resume" or "thread/settings/update" or "turn/start" or "turn/steer");
            }
            finally { desktop.Stream.BodyWriteRelease?.TrySetResult(); }
        }
    }
}
