using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using System.Net;
using System.Net.Http.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Composer;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class RetryPeer : INativeCommandOwner, IAsyncDisposable
{
    public NativeSourcePeer Native { get; } = new();
    public NativeTurnRetry Retry { get; }
    public NativeCodexSource Source { get; }
    public JsonElement Latest = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "failed-turn", status = "failed", error = new { codexErrorInfo = "serverOverloaded" } } } });
    public JsonElement Input = JsonSerializer.SerializeToElement(new { });
    public bool DispatchStage, OwnerCurrent = true, PendingCurrent = true, HoldLatest, HoldStart, HoldOwner;
    public int Owners, Pendings, Invalidations, Starts;
    public Action<int>? BeforePending;
    public Channel<JsonElement> Held { get; } = Channel.CreateUnbounded<JsonElement>();
    public Channel<string> OwnerEntered { get; } = Channel.CreateUnbounded<string>();
    public TaskCompletionSource OwnerRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ConcurrentQueue<JsonObject> Commands { get; } = new();
    public RetryPeer()
    {
        Native.Thread = JsonSerializer.SerializeToElement(new { id = "chat" });
        Retry = new(Native.Context, this, (_, _) => Interlocked.Increment(ref Invalidations));
        Source = new(Native.Context, Native.Observations, Native.Clock, retry: Retry);
        Native.ExtraSend = (stream, request) =>
        {
            Assert.Equal("thread/turns/list", request.GetProperty("method").GetString());
            if (HoldLatest) Held.Writer.TryWrite(request); else stream.Reply(request, Latest);
        };
    }
    public async Task<string> Start() => await Source.IdentityAsync(TestContext.Current.CancellationToken);
    private static string? Text(JsonElement value, string name) => value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
    private static bool Flag(JsonElement value, string name) => value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.True;
    public async Task<DesktopOwnerObservation> OwnerAsync(string id, NativeReadScope scope, JsonElement metadata, CancellationToken ct)
    {
        Interlocked.Increment(ref Owners); Native.Context.Check(scope);
        if (HoldOwner) { OwnerEntered.Writer.TryWrite(id); await OwnerRelease.Task; }
        return new(id, "owner", new() { ["resumeState"] = Text(Input, "resumeState") ?? "resumed" }, "default", Text(Input, "ownerTurnId"), 1, () => OwnerCurrent);
    }
    public Task<DesktopPendingObservation> FreshPendingAsync(string id, CancellationToken ct)
    {
        BeforePending?.Invoke(Interlocked.Increment(ref Pendings)); var current = DispatchStage && Input.TryGetProperty("next", out var next) ? next : Input;
        var requests = current.TryGetProperty("requests", out var found) ? (JsonArray)ObservationPeer.Node(found)! : [];
        return Task.FromResult(new DesktopPendingObservation(Text(current, "pendingOwner") ?? "owner", 1, requests, Text(current, "phase") ?? "idle", Flag(current, "turnActive"), () => PendingCurrent && !(current.TryGetProperty("current", out var flag) && flag.ValueKind == JsonValueKind.False)));
    }
    public async Task StartAsync(DesktopOwnerObservation owner, JsonObject parameters, Func<bool> guard, CancellationToken ct)
    {
        if (!OwnerCurrent || !guard()) throw ApiFault.SourceChanged(); Interlocked.Increment(ref Starts);
        var sent = new JsonObject { ["conversationId"] = owner.ThreadId }; foreach (var pair in parameters) sent[pair.Key] = pair.Value?.DeepClone();
        Commands.Enqueue(new() { ["owner"] = owner.Owner, ["method"] = "thread-follower-start-turn", ["params"] = sent });
        Started.TrySetResult(); if (HoldStart) await Release.Task;
        if (Flag(Input, "lostAck")) throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost acknowledgement");
        if (Flag(Input, "rejected")) throw new ApiFault(422, "command_rejected", "Synthetic known rejection");
    }
    public async ValueTask DisposeAsync() { await Source.DisposeAsync(); await Native.DisposeAsync(); }
}

public sealed class NativeTurnRetryTests
{
    [Fact(Timeout = 30000)]
    public async Task DesktopContinuationStartsOneEmptyTurnAndReplaysAcrossPairedDevices()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new RetryPeer { Latest = LatestTurn("stopped-turn", "interrupted") };
        await using var server = new ServerFixture { OverrideSource = peer.Source };
        using var first = (await server.Phone()).Item1;
        using var second = (await server.Phone()).Item1;
        var request = new { turnId = "stopped-turn", continueInterrupted = true };
        using var sent = await first.PostAsJsonAsync("/v1/threads/chat/retry-turn", request, ct);
        sent.EnsureSuccessStatusCode();
        var receipt = await sent.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct);
        Assert.Equal(CommandState.Accepted, receipt!.Status);

        peer.Latest = LatestTurn("later-turn", "completed");
        using var replayed = await second.PostAsJsonAsync("/v1/threads/chat/retry-turn", request, ct);
        replayed.EnsureSuccessStatusCode();
        var replay = await replayed.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct);
        Assert.Equal(receipt.OperationId, replay!.OperationId);
        var command = Assert.Single(peer.Commands)["params"]!["turnStart"]!;
        Assert.Equal("chat", command["request"]!["threadId"]!.GetValue<string>());
        Assert.Empty(command["request"]!["input"]!.AsArray());
        Assert.Null(command["request"]!["turnTrigger"]);
        Assert.True(command["context"]!["inheritThreadSettings"]!.GetValue<bool>());
    }

    [Fact(Timeout = 30000)]
    public async Task SharedContinuationConfirmsTheExactIdleTailAndStartsWithoutResuming()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer();
        await using var sessions = new NativeSessionConnection(peer.Context, peer.Rpc, peer.Observations, sharedDesktop: true);
        await using var retry = new NativeTurnRetry(peer.Context, null, sharedSessions: sessions);
        peer.Thread = JsonSerializer.SerializeToElement(new { id = "chat", status = new { type = "idle" } });
        var latest = LatestTurn("stopped-turn", "interrupted");
        peer.ExtraSend = (stream, request) =>
        {
            switch (request.GetProperty("method").GetString())
            {
                case "thread/turns/list":
                    stream.Reply(request, latest);
                    break;
                case "turn/start":
                    stream.Reply(request, new { turn = new { id = "continued-turn" } });
                    break;
                default: throw new InvalidOperationException("Unexpected continuation request.");
            }
        };
        var epoch = await peer.Source.IdentityAsync(ct);
        var stale = await retry.PrepareTurnContinuationAsync("chat", "stopped-turn", epoch, ct);
        latest = LatestTurn("later-turn", "completed");
        Assert.Equal("turn_continuation_stale", (await Assert.ThrowsAsync<PreDispatchRetry>(() => stale(() => { }))).Code);
        Assert.DoesNotContain(peer.Requests, request => request.GetProperty("method").GetString() == "turn/start");

        latest = LatestTurn("stopped-turn", "interrupted");
        var play = await retry.PrepareTurnContinuationAsync("chat", "stopped-turn", epoch, ct);
        using (sessions.HoldOwnerMutation("chat"))
        {
            Assert.Equal("turn_continuation_busy", (await Assert.ThrowsAsync<PreDispatchRetry>(() => play(() => { }))).Code);
            Assert.DoesNotContain(peer.Requests, request => request.GetProperty("method").GetString() == "turn/start");
        }
        await play(() => { });
        var start = Assert.Single(peer.Requests, request => request.GetProperty("method").GetString() == "turn/start").GetProperty("params");
        Assert.Equal("chat", start.GetProperty("threadId").GetString());
        Assert.Empty(start.GetProperty("input").EnumerateArray());
        Assert.Equal(2, start.EnumerateObject().Count());
        Assert.DoesNotContain(peer.Requests, request => request.GetProperty("method").GetString() == "thread/resume");
    }

    private static JsonElement LatestTurn(string id, string status) =>
        JsonSerializer.SerializeToElement(new { data = new[] { new { id, status } } });

    [Fact(Timeout = 30000)]
    public async Task SourceFacadeClosesReadAndCommandAdmissionBeforeReturningItsDisposal()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new RetryPeer(); var epoch = await peer.Start();
        // Holding the context monitor deterministically exposes a facade that
        // schedules closure later: another worker cannot close this gate first.
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic; var gate = typeof(NativeSourceContext).GetField("gate", flags)!.GetValue(peer.Native.Context)!; Task closing;
        lock (gate)
        {
            closing = peer.Source.DisposeAsync().AsTask(); Assert.Equal("source_changed", Assert.Throws<ApiFault>(() => peer.Native.Context.Capture(epoch)).Code);
        }
        Assert.Equal("source_changed", (await Assert.ThrowsAnyAsync<ApiFault>(() => peer.Source.PrepareTurnRetryAsync("chat", "failed-turn", epoch, ct))).Code);
        await closing;
    }
    [Fact(Timeout = 30000)]
    public async Task RetryRevocationDuringFinalNativeReadPreventsDispatchAndAllowsAnAuthorizedRetry()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new RetryPeer(); await peer.Start();
        await using var server = new ServerFixture { OverrideSource = peer.Source }; var (phone, _) = await server.Phone(); using var client = phone; var (other, _) = await server.Phone(); using var second = other;
        peer.BeforePending = index => { if (index == 2) peer.HoldLatest = true; };
        var sending = client.PostAsJsonAsync("/v1/threads/chat/retry-turn", new { turnId = "failed-turn" }, ct); var held = await peer.Held.Reader.ReadAsync(ct);
        using var logout = await client.PostAsync("/v1/auth/logout", null, ct); logout.EnsureSuccessStatusCode(); peer.HoldLatest = false; peer.Native.Stream.Reply(held, peer.Latest);
        using var refused = await sending; Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode); Assert.Equal(0, peer.Starts);
        peer.BeforePending = null; using var retried = await second.PostAsJsonAsync("/v1/threads/chat/retry-turn", new { turnId = "failed-turn" }, ct); retried.EnsureSuccessStatusCode(); Assert.Equal(1, peer.Starts);
    }
    [Fact(Timeout = 60000)]
    public async Task NativeCapacityRetryMatchesActualLegacyPreparationAndEmptyContinuation()
    {
        var ct = TestContext.Current.CancellationToken; var directory = Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
        using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directory, "native-retry-cases.json"), ct)); Assert.Equal(21, fixture.RootElement.GetArrayLength());
        foreach (var row in fixture.RootElement.EnumerateArray())
        {
            await using var peer = new RetryPeer { Input = row.Clone(), Latest = row.GetProperty("latest").Clone() }; peer.Native.Thread = row.GetProperty("metadata").Clone(); var epoch = await peer.Start();
            var stage = "prepare";
            async Task Work()
            {
                var dispatch = await peer.Retry.PrepareTurnRetryAsync("chat", "failed-turn", epoch, ct); stage = "dispatch"; peer.DispatchStage = true;
                if (row.TryGetProperty("changeAccount", out var changed) && changed.ValueKind == JsonValueKind.True) peer.Native.AccountId = "workspace-two";
                await dispatch(() => { });
            }
            if (row.TryGetProperty("error", out var expected))
            {
                var error = await Assert.ThrowsAnyAsync<ApiFault>(Work); Assert.Equal(expected.GetProperty("code").GetString(), error.Code); Assert.Equal(expected.GetProperty("status").GetInt32(), error.Status); Assert.Equal(expected.GetProperty("stage").GetString(), stage);
                Assert.Equal(expected.GetProperty("beforeDispatch").GetBoolean(), error is PreDispatchRetry);
            }
            else await Work();
            Assert.True(JsonNode.DeepEquals(ObservationPeer.Node(row.GetProperty("commands")), JsonSerializer.SerializeToNode(peer.Commands.ToArray(), ApiJson.Wire)), row.GetProperty("name").GetString());
            var calls = peer.Native.Requests.Where(request => request.GetProperty("method").GetString() is "thread/read" or "thread/turns/list").Select(request => JsonSerializer.SerializeToNode(new { method = request.GetProperty("method").GetString(), @params = request.GetProperty("params") }, ApiJson.Wire)).ToArray();
            Assert.True(JsonNode.DeepEquals(ObservationPeer.Node(row.GetProperty("calls")), new JsonArray(calls)), row.GetProperty("name").GetString());
            Assert.All(peer.Native.Requests, request => Assert.Contains(request.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/read", "thread/turns/list" }));
        }
    }

    [Fact(Timeout = 30000)]
    public async Task PreparedRetryRechecksOwnerSourceAndPendingBeforeAnyDispatch()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new RetryPeer(); var epoch = await peer.Start();
        var dispatch = await peer.Retry.PrepareTurnRetryAsync("chat", "failed-turn", epoch, ct); peer.OwnerCurrent = false;
        Assert.IsType<PreDispatchRetry>(await Assert.ThrowsAnyAsync<ApiFault>(() => dispatch(() => { }))); Assert.Equal(0, peer.Starts);
        peer.OwnerCurrent = true; dispatch = await peer.Retry.PrepareTurnRetryAsync("chat", "failed-turn", epoch, ct); peer.PendingCurrent = false;
        Assert.Equal("turn_retry_observation_changed", (await Assert.ThrowsAnyAsync<ApiFault>(() => dispatch(() => { }))).Code); Assert.Equal(0, peer.Starts);
        peer.PendingCurrent = true; dispatch = await peer.Retry.PrepareTurnRetryAsync("chat", "failed-turn", epoch, ct); peer.Native.AccountId = "workspace-two";
        Assert.Equal("source_changed", (await Assert.ThrowsAnyAsync<ApiFault>(() => dispatch(() => { }))).Code); Assert.Equal(0, peer.Starts);
    }

    [Fact(Timeout = 30000)]
    public async Task RetryPreparationHasItsOwnBoundAndSourceShutdownDrainsDispatchedWork()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new RetryPeer(); var epoch = await peer.Start();
        peer.HoldOwner = true; var prepares = Enumerable.Range(0, 16).Select(_ => peer.Retry.PrepareTurnRetryAsync("chat", "failed-turn", epoch, ct)).ToArray();
        for (var index = 0; index < 16; index++) await peer.OwnerEntered.Reader.ReadAsync(ct); var reads = peer.Native.Requests.Count;
        Assert.Equal("source_busy", (await Assert.ThrowsAnyAsync<ApiFault>(() => peer.Retry.PrepareTurnRetryAsync("chat", "failed-turn", epoch, ct).WaitAsync(TimeSpan.FromSeconds(2), ct))).Code);
        Assert.Equal(16, peer.Owners); Assert.Equal(reads, peer.Native.Requests.Count);
        peer.HoldOwner = false; peer.OwnerRelease.TrySetResult(); await Task.WhenAll(prepares);
        peer.HoldStart = true; var dispatch = await peer.Retry.PrepareTurnRetryAsync("chat", "failed-turn", epoch, ct); var running = dispatch(() => { }); await peer.Started.Task.WaitAsync(ct);
        var closing = peer.Source.DisposeAsync().AsTask(); Assert.False(closing.IsCompleted); peer.Release.TrySetResult(); await running; await closing;
        Assert.Equal("source_changed", (await Assert.ThrowsAnyAsync<ApiFault>(() => peer.Retry.PrepareTurnRetryAsync("chat", "failed-turn", epoch, ct))).Code);
    }
}
