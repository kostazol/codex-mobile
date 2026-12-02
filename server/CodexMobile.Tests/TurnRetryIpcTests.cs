using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Observation;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class ObservedCommandOwner(INativeCommandOwner inner) : INativeCommandOwner
{
    public TaskCompletionSource Queued { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<DesktopOwnerObservation> OwnerAsync(string id, NativeReadScope scope, JsonElement metadata, CancellationToken ct) => inner.OwnerAsync(id, scope, metadata, ct);
    public Task<DesktopPendingObservation> FreshPendingAsync(string id, CancellationToken ct) => inner.FreshPendingAsync(id, ct);
    public Task StartAsync(DesktopOwnerObservation owner, JsonObject parameters, Func<bool> guard, CancellationToken ct)
    { var sending = inner.StartAsync(owner, parameters, guard, ct); Queued.TrySetResult(); return sending; }
}

public sealed class TurnRetryIpcTests
{
    private static JsonElement Latest() => JsonSerializer.SerializeToElement(new { data = new[] { new { id = "failed-turn", status = "failed", error = new { codexErrorInfo = "serverOverloaded" } } } });
    private static void Idle(DesktopPeerFixture desktop) => desktop.SetSnapshot(JsonNode.Parse("{\"resumeState\":\"resumed\",\"threadRuntimeStatus\":{\"type\":\"idle\"},\"turns\":[{\"turnId\":\"failed-turn\",\"status\":\"failed\"}],\"requests\":[]}")!.AsObject(), 1);

    [Fact(Timeout = 30000)]
    public async Task RetryHttpRechecksTheRealDeviceAtQueuedIpcWriteAndAnotherDeviceCanRetry()
    {
        var ct = TestContext.Current.CancellationToken; await using var desktop = await DesktopPeerFixture.CreateAsync(); Idle(desktop);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop.Subscriptions));
        var finalRead = Channel.CreateUnbounded<JsonElement>(); var latestReads = 0;
        native.ExtraSend = (stream, request) => { Assert.Equal("thread/turns/list", request.GetProperty("method").GetString()); if (Interlocked.Increment(ref latestReads) == 3) finalRead.Writer.TryWrite(request); else stream.Reply(request, Latest()); };
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop.Subscriptions); var owner = new ObservedCommandOwner(new NativeDesktopCommandOwner(reads, desktop.Subscriptions, desktop.Commands));
        var retry = new NativeTurnRetry(native.Context, owner); var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, retry: retry);
        await using var server = new ServerFixture { OverrideSource = source }; var (phone, _) = await server.Phone(); using var client = phone; var (other, _) = await server.Phone(); using var second = other;
        var sending = client.PostAsJsonAsync("/v1/threads/fixture/retry-turn", new { turnId = "failed-turn" }, ct); var held = await finalRead.Reader.ReadAsync(ct);
        desktop.Stream.BlockBodyWrites = true; desktop.Stream.BodyWriteRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocking = desktop.Client.RequestAsync(DesktopOperation.ReadModelSettings, new { conversationId = "fixture" }, "owner", ct); await desktop.Stream.BodyWriteStarted.Task.WaitAsync(ct); var headers = desktop.Stream.HeaderWrites;
        native.Stream.Reply(held, Latest()); await owner.Queued.Task.WaitAsync(ct);
        using var logout = await client.PostAsync("/v1/auth/logout", null, ct); logout.EnsureSuccessStatusCode(); desktop.Stream.BodyWriteRelease.TrySetResult(); await blocking;
        using var denied = await sending; Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode); Assert.Equal(headers, desktop.Stream.HeaderWrites); Assert.False(desktop.Operations.Reader.TryRead(out _));
        var next = second.PostAsJsonAsync("/v1/threads/fixture/retry-turn", new { turnId = "failed-turn" }, ct); var command = await desktop.Operations.Reader.ReadAsync(ct);
        Assert.Equal("thread-follower-start-turn", command["method"]!.GetValue<string>()); desktop.Stream.Reply(command, new { result = new { turn = new { id = "continued-turn" } } });
        using var accepted = await next; accepted.EnsureSuccessStatusCode(); Assert.Equal(1, desktop.Stream.Methods.Count(method => method == "thread-follower-start-turn"));
    }

    [Fact(Timeout = 60000)]
    public async Task RetryUsesRealFramedOwnerAndRetainsAcceptedOrLostAckReceiptsWithoutReplay()
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var lost in new[] { false, true })
        {
            await using var desktop = await DesktopPeerFixture.CreateAsync(); Idle(desktop);
            await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop.Subscriptions));
            native.ExtraSend = (stream, request) => { Assert.Equal("thread/turns/list", request.GetProperty("method").GetString()); stream.Reply(request, Latest()); };
            var owners = new NativeDesktopReadOwner(native.Context, native.Observations, desktop.Subscriptions);
            var retry = new NativeTurnRetry(native.Context, new NativeDesktopCommandOwner(owners, desktop.Subscriptions, desktop.Commands));
            var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, retry: retry);
            await using var server = new ServerFixture { OverrideSource = source }; var (phone, _) = await server.Phone(); using var client = phone;
            var sending = client.PostAsJsonAsync("/v1/threads/fixture/retry-turn", new { turnId = "failed-turn" }, ct); var command = await desktop.Operations.Reader.ReadAsync(ct);
            Assert.Equal("thread-follower-start-turn", command["method"]!.GetValue<string>()); Assert.Equal("owner", command["targetClientId"]!.GetValue<string>());
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse("{\"conversationId\":\"fixture\",\"turnStart\":{\"request\":{\"threadId\":\"fixture\",\"input\":[],\"turnTrigger\":\"capacity_retry_manual\"},\"context\":{\"inheritThreadSettings\":true}}}"), command["params"]));
            if (lost) desktop.Stream.Disconnect(); else desktop.Stream.Reply(command, new { result = new { turn = new { id = "continued-turn" } } });
            using var response = await sending; response.EnsureSuccessStatusCode(); var result = (await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!;
            Assert.Equal(lost ? CommandState.Uncertain : CommandState.Accepted, result.Status);
            using var duplicate = await client.PostAsJsonAsync("/v1/threads/fixture/retry-turn", new { turnId = "failed-turn" }, ct); duplicate.EnsureSuccessStatusCode(); Assert.Equal(result, await duplicate.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
            Assert.False(desktop.Operations.Reader.TryRead(out _)); Assert.Equal(1, desktop.Factory.Connections.Sum(stream => stream.Methods.Count(method => method == "thread-follower-start-turn")));
            Assert.All(native.Requests, request => Assert.Contains(request.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/read", "thread/turns/list" }));
        }
    }

    [Fact(Timeout = 30000)]
    public async Task RetryWriterAdmissionRejectsExpiredAuthorityWithoutWritingAndCancellationIsKnownBeforeFrame()
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var cancel in new[] { false, true })
        {
            await using var desktop = await DesktopPeerFixture.CreateAsync(); await desktop.TrackAsync(); var owner = await desktop.Subscriptions.OwnerSettingsAsync("fixture", ct);
            desktop.Stream.BlockBodyWrites = true; desktop.Stream.BodyWriteRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var reading = desktop.Client.RequestAsync(DesktopOperation.ReadModelSettings, new { conversationId = "fixture" }, "owner", ct); await desktop.Stream.BodyWriteStarted.Task.WaitAsync(ct);
            var authorized = true; var headers = desktop.Stream.HeaderWrites;
            using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
            await using var native = new NativeSourcePeer();
            var facade = new NativeDesktopCommandOwner(new NativeDesktopReadOwner(native.Context, native.Observations, desktop.Subscriptions), desktop.Subscriptions, desktop.Commands);
            var sending = facade.StartAsync(owner, new(), () => authorized ? true : throw PreDispatchRetry.From(new ApiFault(401, "unauthorized", "Synthetic expired token.")), canceled.Token);
            if (cancel) canceled.Cancel(); else { authorized = false; desktop.Stream.BodyWriteRelease.TrySetResult(); await reading; }
            var error = await Assert.ThrowsAsync<PreDispatchRetry>(() => sending); if (!cancel) Assert.Equal("unauthorized", error.Code);
            Assert.Equal(headers, desktop.Stream.HeaderWrites); Assert.False(desktop.Operations.Reader.TryRead(out _)); desktop.Stream.BodyWriteRelease.TrySetResult(); await reading;
        }
    }
    [Fact(Timeout = 30000)]
    public async Task RetryCancellationAfterHeaderAdmissionKeepsUnknownOutcomeAndRetiresOnlyItsConnection()
    {
        var ct = TestContext.Current.CancellationToken; await using var desktop = await DesktopPeerFixture.CreateAsync(); await desktop.TrackAsync(); var owner = await desktop.Subscriptions.OwnerSettingsAsync("fixture", ct);
        desktop.Stream.BlockBodyWrites = true; var headers = desktop.Stream.HeaderWrites; using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sending = desktop.Commands.StartTurnAsync(owner, new(), canceled.Token, retryBeforeDispatch: true); await desktop.Stream.BodyWriteStarted.Task.WaitAsync(ct); canceled.Cancel();
        var failure = await Assert.ThrowsAsync<ApiFault>(() => sending); Assert.Equal("command_outcome_unknown", failure.Code); Assert.Equal(headers + 1, desktop.Stream.HeaderWrites); Assert.True(desktop.Stream.Closed);
    }
}
