using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using System.Net;
using System.Net.Http.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Status;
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
    public async Task AutomaticCapacityRetryWaitsForEachBackoffAndStopsAfterSuccess()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = new AutomaticRetryFixture();
        await fixture.RestartAsync(ct);
        await fixture.SetEnabledAsync(true, ct);
        await fixture.Worker.ProcessAsync(ct);

        var delays = new[] { 30, 60, 180, 300, 300 };
        for (var index = 0; index < delays.Length; index++)
        {
            var failure = fixture.Source.TurnId;
            fixture.Clock.Now += TimeSpan.FromSeconds(delays[index] - 1);
            await fixture.Worker.ProcessAsync(ct);
            Assert.Equal(index, fixture.Source.Dispatched.Count);
            fixture.Clock.Now += TimeSpan.FromSeconds(1);
            await Task.WhenAll(fixture.Worker.ProcessAsync(ct), fixture.Worker.ProcessAsync(ct));
            Assert.Equal(index + 1, fixture.Source.Dispatched.Count);
            Assert.Equal(failure, fixture.Source.Dispatched[index]);

            fixture.Clock.Now += TimeSpan.FromSeconds(15);
            fixture.Source.Phase = index + 1 == delays.Length ? "completed" : "capacity";
            await fixture.Worker.ProcessAsync(ct);
        }

        fixture.Clock.Now += TimeSpan.FromHours(1);
        await fixture.Worker.ProcessAsync(ct);
        Assert.Equal(delays.Length, fixture.Source.Dispatched.Distinct().Count());
        Assert.Equal(delays.Length, fixture.Source.Dispatched.Count);
    }

    [Fact(Timeout = 30000)]
    public async Task AutomaticCapacityRetryPreservesTheDeadlineAndAcceptedReceiptAcrossRestart()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = new AutomaticRetryFixture();
        await fixture.RestartAsync(ct);
        await fixture.SetEnabledAsync(true, ct);
        await fixture.Worker.ProcessAsync(ct);
        fixture.Clock.Now += TimeSpan.FromSeconds(15);
        await fixture.RestartAsync(ct);
        await fixture.Worker.ProcessAsync(ct);
        Assert.Empty(fixture.Source.Dispatched);
        fixture.Clock.Now += TimeSpan.FromSeconds(15);
        await fixture.Worker.ProcessAsync(ct);
        Assert.Equal("initial-failure", Assert.Single(fixture.Source.Dispatched));

        await fixture.RestartAsync(ct);
        fixture.Source.Phase = "capacity";
        await fixture.Worker.ProcessAsync(ct);
        fixture.Clock.Now += TimeSpan.FromSeconds(59);
        await fixture.Worker.ProcessAsync(ct);
        Assert.Single(fixture.Source.Dispatched);
        fixture.Clock.Now += TimeSpan.FromSeconds(1);
        await fixture.Worker.ProcessAsync(ct);
        Assert.Equal(new[] { "initial-failure", "retry-1" }, fixture.Source.Dispatched.ToArray());

        fixture.Source.Phase = "interrupted";
        await fixture.Worker.ProcessAsync(ct);
        await fixture.RestartAsync(ct);
        fixture.Clock.Now += TimeSpan.FromHours(1);
        await fixture.Worker.ProcessAsync(ct);
        Assert.Equal(2, fixture.Source.Dispatched.Count);
    }

    [Fact(Timeout = 30000)]
    public async Task AutomaticCapacityRetrySharesManualReceiptsAndDoesNotReplayAnUnknownOutcome()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = new AutomaticRetryFixture();
        await fixture.RestartAsync(ct);
        await fixture.SetEnabledAsync(true, ct);
        await fixture.Worker.ProcessAsync(ct);
        fixture.Source.LoseAcknowledgement = true;
        var manual = await fixture.Retry.ExecuteAsync("chat", fixture.Source.TurnId,
            fixture.Admission.CaptureHost(fixture.Source.Epoch, () => { }), ct);
        Assert.Equal(CommandState.Uncertain, manual.Status);
        fixture.Clock.Now += TimeSpan.FromSeconds(30);
        await fixture.Worker.ProcessAsync(ct);
        await fixture.RestartAsync(ct);
        fixture.Clock.Now += TimeSpan.FromHours(1);
        await fixture.Worker.ProcessAsync(ct);
        Assert.Equal("initial-failure", Assert.Single(fixture.Source.Dispatched));
    }

    [Fact(Timeout = 30000)]
    public async Task ManualAcceptedRetryJoinsTheChainButAChangedWriterStopsIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = new AutomaticRetryFixture();
        await fixture.RestartAsync(ct);
        await fixture.Worker.ProcessAsync(ct);
        Assert.Equal(0, fixture.Source.DiscoveryReads);
        await fixture.SetEnabledAsync(true, ct);
        await fixture.Worker.ProcessAsync(ct);
        await fixture.SetEnabledAsync(false, ct);
        fixture.Clock.Now += TimeSpan.FromSeconds(30);
        await fixture.Worker.ProcessAsync(ct);
        Assert.Empty(fixture.Source.Dispatched);
        var receipt = await fixture.Retry.ExecuteAsync("chat", fixture.Source.TurnId,
            fixture.Admission.CaptureHost(fixture.Source.Epoch, () => { }), ct);
        Assert.Equal(CommandState.Accepted, receipt.Status);
        await fixture.SetEnabledAsync(true, ct);
        await fixture.Worker.ProcessAsync(ct);
        fixture.Source.Phase = "capacity";
        fixture.Clock.Now += TimeSpan.FromSeconds(15);
        await fixture.Worker.ProcessAsync(ct);
        fixture.Clock.Now += TimeSpan.FromMinutes(1);
        await fixture.Worker.ProcessAsync(ct);
        Assert.Equal(new[] { "initial-failure", "retry-1" }, fixture.Source.Dispatched.ToArray());

        fixture.Source.Phase = "capacity";
        fixture.Clock.Now += TimeSpan.FromSeconds(15);
        await fixture.Worker.ProcessAsync(ct);
        fixture.Source.Owner = "another-writer";
        fixture.Clock.Now += TimeSpan.FromMinutes(3);
        await fixture.Worker.ProcessAsync(ct);
        Assert.Equal(2, fixture.Source.Dispatched.Count);
    }

    [Fact(Timeout = 30000)]
    public async Task DisablingTheSharedSettingBeforeDispatchLeavesTheTurnUnsent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = new AutomaticRetryFixture();
        await fixture.RestartAsync(ct);
        await fixture.SetEnabledAsync(true, ct);
        await fixture.Worker.ProcessAsync(ct);
        fixture.Clock.Now += TimeSpan.FromSeconds(30);
        fixture.Source.BeforeDispatch = async () =>
        {
            fixture.Source.BeforeDispatch = null;
            await fixture.SetEnabledAsync(false, ct);
        };
        await fixture.Worker.ProcessAsync(ct);
        Assert.Empty(fixture.Source.Dispatched);
        await fixture.SetEnabledAsync(true, ct);
        await fixture.Worker.ProcessAsync(ct);
        Assert.Equal("initial-failure", Assert.Single(fixture.Source.Dispatched));
    }

    private sealed class AutomaticRetryFixture : IAsyncDisposable
    {
        private readonly MemoryDocuments documents = new();
        private readonly MemoryArchive archive = new();
        private CommandJournal? journal;
        public TestClock Clock { get; } = new();
        public AutomaticRetrySource Source { get; } = new();
        public CommandAdmission Admission { get; private set; } = null!;
        public TurnRetry Retry { get; private set; } = null!;
        public CapacityRetries Worker { get; private set; } = null!;
        public UsageLimitAutoSettings Settings { get; private set; } = null!;

        public async Task SetEnabledAsync(bool enabled, CancellationToken ct) =>
            await Settings.SetAsync(enabled, () => { }, ct);

        public async Task RestartAsync(CancellationToken ct)
        {
            if (journal is not null) await journal.DisposeAsync();
            var authorization = new DeviceAuthorization(documents, Clock);
            await authorization.InitializeAsync(Source.Epoch, ct);
            var boundary = new SourceBoundary(Source, authorization);
            await boundary.EnsureAsync(ct);
            Admission = new(boundary, authorization);
            journal = new(documents, archive);
            Retry = new(Source, journal);
            Settings = new(documents);
            Worker = new(documents, Source, boundary, authorization, Admission, Retry, Clock, Settings);
        }

        public async ValueTask DisposeAsync()
        {
            if (journal is not null) await journal.DisposeAsync();
            await archive.DisposeAsync();
        }
    }

    private sealed class AutomaticRetrySource : ICodexSource, ITurnRetrySource, ICapacityRetrySource
    {
        public string Epoch => "source";
        public bool SupportsCapacityRetry => true;
        public Capabilities Capabilities => new();
        public SourceHealth Health => new("ready", null);
        public string TurnId { get; private set; } = "initial-failure";
        public string? PreviousTurnId { get; private set; }
        public string Phase { get; set; } = "capacity";
        public bool LoseAcknowledgement { get; set; }
        public string Owner { get; set; } = "owner";
        public int DiscoveryReads { get; private set; }
        public Func<Task>? BeforeDispatch { get; set; }
        public List<string> Dispatched { get; } = [];

        public Task<string> IdentityAsync(CancellationToken ct) => Task.FromResult(Epoch);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<CapacityRetryCandidates> DiscoverCapacityFailuresAsync(string epoch, string? cursor, CancellationToken ct)
        {
            DiscoveryReads++;
            return Task.FromResult(new CapacityRetryCandidates(Phase == "capacity" ? [new("chat", TurnId, Owner)] : [], null));
        }

        public Task<CapacityRetryObservation> ObserveCapacityRetryAsync(string id, string failedTurnId, string epoch, CancellationToken ct)
        {
            Assert.Equal("chat", id);
            Assert.Equal(Epoch, epoch);
            var state = failedTurnId == TurnId && Phase == "capacity" ? CapacityRetryState.SameFailure :
                failedTurnId != PreviousTurnId ? CapacityRetryState.Stale : Phase switch
                {
                    "running" => CapacityRetryState.Awaiting,
                    "capacity" => CapacityRetryState.Overloaded,
                    "completed" => CapacityRetryState.Succeeded,
                    _ => CapacityRetryState.Stopped
                };
            return Task.FromResult(new CapacityRetryObservation(state, TurnId, Owner));
        }

        public Task<Func<Action, Task>> PrepareTurnRetryAsync(string id, string turnId, string epoch, CancellationToken ct)
        {
            Assert.Equal("chat", id);
            Assert.Equal(Epoch, epoch);
            Assert.Equal("capacity", Phase);
            Assert.Equal(TurnId, turnId);
            return Task.FromResult<Func<Action, Task>>(async check =>
            {
                if (BeforeDispatch is { } before) await before();
                try { check(); }
                catch (ApiFault error) { throw PreDispatchRetry.From(error); }
                Dispatched.Add(turnId);
                if (LoseAcknowledgement) throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost acknowledgement.");
                PreviousTurnId = turnId;
                TurnId = "retry-" + Dispatched.Count;
                Phase = "running";
            });
        }
    }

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
        var cue = command["request"]!["additionalContext"]!["codex-mobile/continue/stopped-turn"]!;
        Assert.Equal("application", cue["kind"]!.GetValue<string>());
        Assert.Contains("continue the previous run", cue["value"]!.GetValue<string>());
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
        Assert.Equal(3, start.EnumerateObject().Count());
        Assert.Equal("application", start.GetProperty("additionalContext")
            .GetProperty("codex-mobile/continue/stopped-turn").GetProperty("kind").GetString());
        Assert.DoesNotContain(peer.Requests, request => request.GetProperty("method").GetString() == "thread/resume");
    }

    [Fact(Timeout = 30000)]
    public async Task SharedCapacityRetryRequiresTheSameLatestFailureAndStartsAnEmptyTurn()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer();
        await using var sessions = new NativeSessionConnection(peer.Context, peer.Rpc, peer.Observations, sharedDesktop: true);
        await using var retry = new NativeTurnRetry(peer.Context, null, sharedSessions: sessions);
        peer.Thread = JsonSerializer.SerializeToElement(new { id = "chat", status = new { type = "idle" } });
        var latest = JsonSerializer.SerializeToElement(new { data = new[]
        {
            new { id = "failed-turn", status = "failed", error = new { codexErrorInfo = "serverOverloaded" } }
        } });
        var queued = false;
        peer.ExtraSend = (stream, request) =>
        {
            switch (request.GetProperty("method").GetString())
            {
                case "thread/turns/list": stream.Reply(request, latest); break;
                case "thread/goal/get": stream.Reply(request, new { goal = (object?)null }); break;
                case "thread/queue/list": stream.Reply(request, new { data = queued ? new[] { new { id = "waiting" } } : [], nextCursor = (string?)null }); break;
                case "turn/start": stream.Reply(request, new { turn = new { id = "continued-turn" } }); break;
                default: throw new InvalidOperationException("Unexpected capacity retry operation.");
            }
        };
        var epoch = await peer.Source.IdentityAsync(ct);
        var stale = await retry.PrepareTurnRetryAsync("chat", "failed-turn", epoch, ct);
        latest = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "later-turn", status = "completed" } } });
        Assert.Equal("turn_retry_stale", (await Assert.ThrowsAsync<PreDispatchRetry>(() => stale(() => { }))).Code);
        Assert.DoesNotContain(peer.Requests, request => request.GetProperty("method").GetString() == "turn/start");

        latest = JsonSerializer.SerializeToElement(new { data = new[]
        {
            new { id = "failed-turn", status = "failed", error = new { codexErrorInfo = "serverOverloaded" } }
        } });
        var blocked = await retry.PrepareTurnRetryAsync("chat", "failed-turn", epoch, ct);
        queued = true;
        Assert.Equal("turn_continuation_busy", (await Assert.ThrowsAsync<PreDispatchRetry>(() => blocked(() => { }))).Code);
        Assert.Equal("turn_continuation_busy", (await Assert.ThrowsAnyAsync<ApiFault>(() => retry.PrepareTurnRetryAsync("chat", "failed-turn", epoch, ct))).Code);
        Assert.DoesNotContain(peer.Requests, request => request.GetProperty("method").GetString() == "turn/start");
        queued = false;
        var dispatch = await retry.PrepareTurnRetryAsync("chat", "failed-turn", epoch, ct);
        await dispatch(() => { });
        var start = Assert.Single(peer.Requests, request => request.GetProperty("method").GetString() == "turn/start").GetProperty("params");
        Assert.Equal("chat", start.GetProperty("threadId").GetString());
        Assert.Empty(start.GetProperty("input").EnumerateArray());
        Assert.Equal("application", start.GetProperty("additionalContext")
            .GetProperty("codex-mobile/continue/failed-turn").GetProperty("kind").GetString());
        Assert.DoesNotContain(peer.Requests, request => request.GetProperty("method").GetString() == "thread/resume");
    }

    private static JsonElement LatestTurn(string id, string status) =>
        JsonSerializer.SerializeToElement(new { data = new[] { new { id, status } } });

    [Fact(Timeout = 30000)]
    public async Task NativeOverloadDiscoveryFollowsOnlyTheAdjacentRetryTurn()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer();
        await using var retry = new NativeTurnRetry(peer.Context, null);
        peer.Thread = JsonSerializer.SerializeToElement(new
        {
            id = "chat", source = "appServer", modelProvider = "openai", ephemeral = false, archived = false,
            status = new { type = "idle" }
        });
        var turns = JsonSerializer.SerializeToElement(new { data = new[]
        {
            new { id = "failed-turn", status = "failed", error = new { codexErrorInfo = "serverOverloaded" } }
        } });
        peer.ExtraSend = (stream, request) =>
        {
            switch (request.GetProperty("method").GetString())
            {
                case "thread/list": stream.Reply(request, new { data = new[] { peer.Thread }, nextCursor = (string?)null }); break;
                case "thread/turns/list": stream.Reply(request, turns); break;
                default: throw new InvalidOperationException("Unexpected overload observation operation.");
            }
        };
        var epoch = await peer.Source.IdentityAsync(ct);
        var discovered = await retry.DiscoverCapacityFailuresAsync(epoch, null, ct);
        Assert.Equal("failed-turn", Assert.Single(discovered.Candidates).TurnId);
        Assert.Equal(CapacityRetryState.SameFailure,
            (await retry.ObserveCapacityRetryAsync("chat", "failed-turn", epoch, ct)).State);

        turns = JsonSerializer.SerializeToElement(new { data = new object[]
        {
            new { id = "retry-turn", status = "inProgress" },
            new { id = "failed-turn", status = "failed" }
        } });
        Assert.Equal(CapacityRetryState.Awaiting,
            (await retry.ObserveCapacityRetryAsync("chat", "failed-turn", epoch, ct)).State);
        turns = JsonSerializer.SerializeToElement(new { data = new object[]
        {
            new { id = "retry-turn", status = "failed", error = new { codexErrorInfo = "serverOverloaded" } },
            new { id = "failed-turn", status = "failed" }
        } });
        var again = await retry.ObserveCapacityRetryAsync("chat", "failed-turn", epoch, ct);
        Assert.Equal(CapacityRetryState.Overloaded, again.State);
        Assert.Equal("retry-turn", again.TurnId);
        turns = JsonSerializer.SerializeToElement(new { data = new object[]
        {
            new { id = "retry-turn", status = "completed" },
            new { id = "failed-turn", status = "failed" }
        } });
        Assert.Equal(CapacityRetryState.Succeeded,
            (await retry.ObserveCapacityRetryAsync("chat", "failed-turn", epoch, ct)).State);
        turns = JsonSerializer.SerializeToElement(new { data = new object[]
        {
            new { id = "manual-turn", status = "failed", error = new { codexErrorInfo = "serverOverloaded" } },
            new { id = "other-turn", status = "completed" }
        } });
        Assert.Equal(CapacityRetryState.Stale,
            (await retry.ObserveCapacityRetryAsync("chat", "failed-turn", epoch, ct)).State);
    }

    [Fact(Timeout = 30000)]
    public async Task UsageLimitContinuationRequiresAccountPermissionAndChecksAgainBeforeDispatch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new RetryPeer { Latest = FailedUsageTurn("limited-turn") };
        peer.Native.Thread = JsonSerializer.SerializeToElement(new { id = "chat", ephemeral = false, modelProvider = "openai" });
        var visible = true;
        var queued = false;
        peer.Native.ExtraSend = (stream, request) =>
        {
            var method = request.GetProperty("method").GetString();
            if (method == "thread/turns/list") { stream.Reply(request, peer.Latest); return; }
            if (method == "thread/goal/get") { stream.Reply(request, new { goal = (object?)null }); return; }
            if (method == "thread/queue/list")
            {
                stream.Reply(request, new { data = queued ? new[] { new { id = "queued" } } : [], nextCursor = (string?)null });
                return;
            }
            Assert.Equal("thread/list", method);
            var parameters = request.GetProperty("params");
            Assert.True(parameters.GetProperty("currentAccountOnly").GetBoolean());
            Assert.False(parameters.GetProperty("archived").GetBoolean());
            Assert.Equal("chat", Assert.Single(parameters.GetProperty("includedThreadIds").EnumerateArray()).GetString());
            stream.Reply(request, new { data = visible ? new[] { new { id = "chat" } } : [], nextCursor = (string?)null });
        };
        var epoch = await peer.Start();
        var reset = peer.Native.Clock.GetUtcNow().AddHours(1).ToUnixTimeSeconds();
        peer.Native.Rate = Rate(false, reset);
        var blocked = await peer.Source.CheckUsageLimitContinuationAsync("chat", "limited-turn", epoch, ct);
        Assert.False(blocked.Allowed);
        Assert.Equal(reset * 1000, blocked.ResetAt);
        peer.Native.Clock.Now = peer.Native.Clock.Now.AddHours(2);
        var expired = await peer.Source.CheckUsageLimitContinuationAsync("chat", "limited-turn", epoch, ct);
        Assert.False(expired.Allowed);
        Assert.Null(expired.ResetAt);

        // A displayed balance and past reset are not a native grant.
        peer.Native.Rate = Rate(null, reset - 7200);
        Assert.Null((await peer.Source.CheckUsageLimitContinuationAsync("chat", "limited-turn", epoch, ct)).Allowed);
        Assert.Equal("usage_limit_waiting", (await Assert.ThrowsAsync<ApiFault>(() =>
            peer.Source.PrepareUsageLimitContinuationAsync("chat", "limited-turn", epoch, ct))).Code);

        peer.Native.Rate = Rate(true, reset, "other-workspace");
        Assert.Null((await peer.Source.CheckUsageLimitContinuationAsync("chat", "limited-turn", epoch, ct)).Allowed);
        peer.Native.Rate = Rate(true, reset);
        var dispatch = await peer.Source.PrepareUsageLimitContinuationAsync("chat", "limited-turn", epoch, ct);
        peer.Native.Rate = Rate(false, reset);
        Assert.Equal("usage_limit_waiting", (await Assert.ThrowsAsync<PreDispatchRetry>(() => dispatch(() => { }))).Code);
        Assert.Empty(peer.Commands);

        peer.Native.Rate = Rate(true, reset);
        dispatch = await peer.Source.PrepareUsageLimitContinuationAsync("chat", "limited-turn", epoch, ct);
        visible = false;
        Assert.Equal("turn_continuation_stale", (await Assert.ThrowsAsync<PreDispatchRetry>(() => dispatch(() => { }))).Code);
        Assert.Empty(peer.Commands);

        visible = true;
        dispatch = await peer.Source.PrepareUsageLimitContinuationAsync("chat", "limited-turn", epoch, ct);
        peer.Latest = LatestTurn("newer-turn", "completed");
        Assert.Equal("turn_continuation_stale", (await Assert.ThrowsAsync<PreDispatchRetry>(() => dispatch(() => { }))).Code);
        Assert.Empty(peer.Commands);

        peer.Latest = FailedUsageTurn("limited-turn");
        dispatch = await peer.Source.PrepareUsageLimitContinuationAsync("chat", "limited-turn", epoch, ct);
        queued = true;
        Assert.Equal("turn_continuation_busy", (await Assert.ThrowsAsync<PreDispatchRetry>(() => dispatch(() => { }))).Code);
        Assert.Empty(peer.Commands);
        queued = false;
        await dispatch(() => { });
        var command = Assert.Single(peer.Commands)["params"]!["turnStart"]!;
        Assert.Empty(command["request"]!["input"]!.AsArray());
        Assert.Null(command["request"]!["turnTrigger"]);
        Assert.True(command["context"]!["inheritThreadSettings"]!.GetValue<bool>());
    }

    [Theory(Timeout = 30000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedUsageLimitContinuationUsesTheLoadedThreadsQuotaAndExistingWriter(bool initiallyLoaded)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer();
        await using var sessions = new NativeSessionConnection(peer.Context, peer.Rpc, peer.Observations, sharedDesktop: true);
        await using var source = new NativeCodexSource(peer.Context, peer.Observations, peer.Clock,
            retry: new NativeTurnRetry(peer.Context, null, sharedSessions: sessions));
        peer.Thread = Thread(initiallyLoaded);
        peer.Rate = Rate(true, 0);
        peer.ExtraSend = (stream, request) =>
        {
            switch (request.GetProperty("method").GetString())
            {
                case "thread/list":
                    stream.Reply(request, new { data = new[] { new { id = "chat" } }, nextCursor = (string?)null });
                    break;
                case "thread/turns/list":
                    stream.Reply(request, FailedUsageTurn("limited-turn"));
                    break;
                case "thread/goal/get":
                    stream.Reply(request, new { goal = (object?)null });
                    break;
                case "thread/queue/list":
                    stream.Reply(request, new { data = Array.Empty<object>(), nextCursor = (string?)null });
                    break;
                case "thread/resume":
                    peer.Thread = Thread(true);
                    stream.Reply(request, new { thread = peer.Thread, model = "inherited" });
                    break;
                case "turn/start":
                    stream.Reply(request, new { turn = new { id = "new-turn" } });
                    break;
                default: throw new InvalidOperationException("Unexpected usage-limit continuation request.");
            }
        };
        var epoch = await source.IdentityAsync(ct);
        Assert.True((await source.CheckUsageLimitContinuationAsync("chat", "limited-turn", epoch, ct)).Allowed);
        var dispatch = await source.PrepareUsageLimitContinuationAsync("chat", "limited-turn", epoch, ct);

        using (sessions.HoldOwnerMutation("chat"))
            Assert.Equal("turn_continuation_busy", (await Assert.ThrowsAsync<PreDispatchRetry>(() => dispatch(() => { }))).Code);
        await dispatch(() => { });

        var usageReads = peer.Requests.Where(request => request.GetProperty("method").GetString() == "account/rateLimits/read").ToArray();
        Assert.Equal(initiallyLoaded ? 3 : 4, usageReads.Length);
        Assert.All(usageReads, request =>
        {
            var parameters = request.GetProperty("params");
            Assert.True(parameters.GetProperty("excludeResetCreditDetails").GetBoolean());
            Assert.False(parameters.TryGetProperty("supportsLunaReserve", out _));
        });
        var scopedReads = usageReads.Where(request => request.GetProperty("params").TryGetProperty("threadId", out _)).ToArray();
        Assert.Equal(initiallyLoaded ? 3 : 1, scopedReads.Length);
        Assert.All(scopedReads, request => Assert.Equal("chat", request.GetProperty("params").GetProperty("threadId").GetString()));
        var start = Assert.Single(peer.Requests, request => request.GetProperty("method").GetString() == "turn/start").GetProperty("params");
        Assert.Equal("chat", start.GetProperty("threadId").GetString());
        Assert.Empty(start.GetProperty("input").EnumerateArray());
        Assert.Equal(initiallyLoaded ? 0 : 1, peer.Requests.Count(request => request.GetProperty("method").GetString() == "thread/resume"));

        static JsonElement Thread(bool loaded) => JsonSerializer.SerializeToElement(new
        {
            id = "chat", ephemeral = false, modelProvider = "openai", status = new { type = loaded ? "idle" : "notLoaded" }
        });
    }

    private static JsonElement FailedUsageTurn(string id) => JsonSerializer.SerializeToElement(new
    {
        data = new[] { new { id, status = "failed", error = new { codexErrorInfo = "usageLimitExceeded" } } }
    });

    private static JsonElement Rate(bool? allowed, long reset, string accountId = "workspace-one") => JsonSerializer.SerializeToElement(new
    {
        accountId, ordinaryUsageAllowed = allowed,
        rateLimits = new { limitId = "codex", primary = new { usedPercent = allowed == false ? 100 : 75, resetsAt = reset } }
    });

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
