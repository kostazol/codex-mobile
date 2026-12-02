using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Composer;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeSessionHandoffTests
{
    private const string Chat = "handoff-chat";
    private const string OtherChat = "other-chat";

    private sealed class Peer : IAsyncDisposable
    {
        public NativeSourcePeer Native { get; } = new();
        public NativeSessionHandoff Handoff { get; }
        public Channel<JsonElement> Unsubscribes { get; } = Channel.CreateUnbounded<JsonElement>();
        public string FirstRuntime { get; set; } = "idle";
        public string FinalRuntime { get; set; } = "idle";
        public string[]? ActiveFlags { get; set; }
        public JsonElement Turns { get; set; } = JsonSerializer.SerializeToElement(new { data = Array.Empty<object>(), nextCursor = (string?)null });
        public JsonElement Queue { get; set; } = JsonSerializer.SerializeToElement(new { data = Array.Empty<object>(), nextCursor = (string?)null });
        public JsonElement Goal { get; set; } = JsonSerializer.SerializeToElement(new { goal = (object?)null });
        public string? UnsubscribeStatus { get; set; } = "unsubscribed";
        public bool RefuseUnsubscribe { get; set; }
        public Channel<JsonElement> Resumes { get; } = Channel.CreateUnbounded<JsonElement>();
        private bool goalRead;

        public Peer()
        {
            Handoff = new(Native.Context, Native.Rpc, Native.Clock, runWorker: false);
            Native.ThreadForId = id => JsonSerializer.SerializeToElement(new
            {
                id,
                status = new { type = goalRead ? FinalRuntime : FirstRuntime, activeFlags = ActiveFlags },
            });
            Native.ExtraSend = (stream, request) =>
            {
                switch (request.GetProperty("method").GetString())
                {
                    case "thread/turns/list": stream.Reply(request, Turns); break;
                    case "thread/queue/list": stream.Reply(request, Queue); break;
                    case "thread/goal/get": goalRead = true; stream.Reply(request, Goal); break;
                    case "thread/resume":
                        Resumes.Writer.TryWrite(request);
                        var id = request.GetProperty("params").GetProperty("threadId").GetString();
                        stream.Reply(request, new { thread = new { id }, model = "fixture-model" });
                        break;
                    case "thread/unsubscribe":
                        Unsubscribes.Writer.TryWrite(request);
                        if (RefuseUnsubscribe) stream.Error(request, -32600, "Synthetic refusal");
                        else if (UnsubscribeStatus is { } status) stream.Reply(request, new { status });
                        break;
                }
            };
        }

        public async Task<NativeReadScope> Start(CancellationToken ct) => Native.Context.Capture(await Native.Source.IdentityAsync(ct));

        public async Task Sweep(CancellationToken ct)
        {
            goalRead = false;
            await Handoff.SweepAsync(ct);
        }

        public string[] Released() => Native.Requests
            .Where(request => request.GetProperty("method").GetString() == "thread/unsubscribe")
            .Select(request => request.GetProperty("params").GetProperty("threadId").GetString()!)
            .ToArray();

        public async ValueTask DisposeAsync()
        {
            await Handoff.DisposeAsync();
            await Native.DisposeAsync();
        }
    }

    [Theory(Timeout = 10000)]
    [InlineData("unsubscribed")]
    [InlineData("notSubscribed")]
    [InlineData("notLoaded")]
    public async Task OnlyOwnedEmptySessionWithoutAnInFlightWriteIsReleased(string releaseStatus)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer { UnsubscribeStatus = releaseStatus };
        var scope = await peer.Start(ct);
        await peer.Sweep(ct);
        Assert.Empty(peer.Released());

        using (await peer.Handoff.HoldAsync(Chat, scope, ct))
        {
            using (await peer.Handoff.HoldAsync(Chat, scope, ct))
            {
                peer.Handoff.Track(Chat, scope);
                peer.Handoff.Track(OtherChat, scope);
                await peer.Sweep(ct);
                Assert.Equal([OtherChat], peer.Released());
            }
            await peer.Sweep(ct);
            Assert.Equal([OtherChat], peer.Released());
        }

        await peer.Sweep(ct);
        await peer.Sweep(ct);
        Assert.Equal([OtherChat, Chat], peer.Released());
    }

    [Fact(Timeout = 10000)]
    public async Task SameChatWriteWaitsForUnsubscribeButOtherChatsCanAcquireTheirOwnHold()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer { UnsubscribeStatus = null };
        var scope = await peer.Start(ct);
        peer.Handoff.Track(Chat, scope);
        var sweep = peer.Sweep(ct);
        var request = await peer.Unsubscribes.Reader.ReadAsync(ct);

        var sameChat = peer.Handoff.HoldAsync(Chat, scope, ct);
        try
        {
            Assert.False(sameChat.IsCompleted);
            using var independent = await peer.Handoff.HoldAsync(OtherChat, scope, ct);
            Assert.False(sameChat.IsCompleted);
        }
        finally { peer.Native.Stream.Reply(request, new { status = "unsubscribed" }); }

        await sweep;
        using var acquired = await sameChat;
        Assert.Equal([Chat], peer.Released());
    }

    [Theory(Timeout = 10000)]
    [InlineData("active")]
    [InlineData("notLoaded")]
    [InlineData("pendingInput")]
    [InlineData("newTurn")]
    [InlineData("invalidTurns")]
    [InlineData("queued")]
    [InlineData("queueCursor")]
    [InlineData("invalidQueue")]
    [InlineData("activeGoal")]
    [InlineData("invalidGoal")]
    [InlineData("runtimeChanged")]
    public async Task QuiescenceRequiresFreshIdleRuntimeCompleteQueueAndNoActiveGoal(string condition)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer();
        var scope = await peer.Start(ct);
        peer.Handoff.Track(Chat, scope);
        switch (condition)
        {
            case "active": peer.FirstRuntime = "active"; break;
            case "notLoaded": peer.FirstRuntime = "notLoaded"; break;
            case "pendingInput": peer.ActiveFlags = ["waitingOnUserInput"]; break;
            case "newTurn": peer.Turns = Turn("inProgress"); break;
            case "invalidTurns": peer.Turns = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "turn" } } }); break;
            case "queued": peer.Queue = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "queued", clientUserMessageId = "operation", input = Array.Empty<object>() } } }); break;
            case "queueCursor": peer.Queue = JsonSerializer.SerializeToElement(new { data = Array.Empty<object>(), nextCursor = "more" }); break;
            case "invalidQueue": peer.Queue = JsonSerializer.SerializeToElement(new { data = "unexpected" }); break;
            case "activeGoal": peer.Goal = JsonSerializer.SerializeToElement(new { goal = new { threadId = Chat, status = "active", objective = "Synthetic", tokensUsed = 0, timeUsedSeconds = 0 } }); break;
            case "invalidGoal": peer.Goal = JsonSerializer.SerializeToElement(new { }); break;
            case "runtimeChanged": peer.FinalRuntime = "active"; break;
        }
        await peer.Sweep(ct);
        peer.Native.Clock.Now += TimeSpan.FromSeconds(46);
        await peer.Sweep(ct);
        Assert.Empty(peer.Released());
    }

    [Fact(Timeout = 10000)]
    public async Task CompletedTurnKeepsItsPushObservationWindowAndARecentReplacementRestartsIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer { Turns = Turn("completed") };
        var scope = await peer.Start(ct);
        peer.Handoff.Track(Chat, scope);
        await peer.Sweep(ct);
        Assert.Empty(peer.Released());

        peer.Native.Clock.Now += TimeSpan.FromSeconds(46);
        peer.Turns = Turn("completed", "new-turn");
        await peer.Sweep(ct);
        Assert.Empty(peer.Released());

        peer.Native.Clock.Now += TimeSpan.FromSeconds(46);
        await peer.Sweep(ct);
        Assert.Equal([Chat], peer.Released());
    }

    [Theory(Timeout = 10000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InheritedHistoryReleasesImmediatelyUnlessTheNewSessionWasResumed(bool resumed)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer { Turns = Turn("completed") };
        var scope = await peer.Start(ct);
        peer.Handoff.Track(Chat, scope, preserveCompletion: false);
        if (resumed)
        {
            using var hold = await peer.Handoff.HoldAsync(Chat, scope, ct);
            peer.Handoff.Track(Chat, scope, preserveCompletion: true);
        }

        await peer.Sweep(ct);
        Assert.Equal(resumed ? Array.Empty<string>() : [Chat], peer.Released());
        peer.Native.Clock.Now += TimeSpan.FromSeconds(46);
        await peer.Sweep(ct);
        Assert.Equal([Chat], peer.Released());
    }

    [Fact(Timeout = 10000)]
    public async Task ARefusedUnsubscribeKeepsKnownOwnershipForAnotherFreshCheck()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer { RefuseUnsubscribe = true };
        var scope = await peer.Start(ct);
        peer.Handoff.Track(Chat, scope);
        await peer.Sweep(ct);
        Assert.Equal([Chat], peer.Released());

        peer.RefuseUnsubscribe = false;
        peer.FirstRuntime = "active";
        peer.Native.Clock.Now += TimeSpan.FromSeconds(46);
        await peer.Sweep(ct);
        Assert.Equal([Chat], peer.Released());

        peer.FirstRuntime = "idle";
        peer.Native.Clock.Now += TimeSpan.FromSeconds(46);
        await peer.Sweep(ct);
        Assert.Equal([Chat, Chat], peer.Released());
        await peer.Sweep(ct);
        Assert.Equal([Chat, Chat], peer.Released());
    }

    [Fact(Timeout = 10000)]
    public async Task AccountChangeFencesOldWritesButAllowsCleanupThroughTheSameNativeConnection()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer();
        var retired = await peer.Start(ct);
        peer.Handoff.Track(Chat, retired);
        peer.Native.AccountId = "workspace-two";
        var current = await peer.Start(ct);
        Assert.NotEqual(retired.Version, current.Version);
        Assert.Equal(retired.Generation, current.Generation);

        await peer.Sweep(ct);
        Assert.Equal([Chat], peer.Released());
        Assert.Throws<ApiFault>(() => peer.Native.Context.Check(retired));

        peer.Handoff.Track(OtherChat, current);
        await peer.Sweep(ct);
        Assert.Equal([Chat, OtherChat], peer.Released());
    }

    [Fact(Timeout = 10000)]
    public async Task RetiredNativeConnectionCannotReleaseAReplacementConnection()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer();
        var retired = await peer.Start(ct);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.Native.Rpc.Disconnected += () => disconnected.TrySetResult();
        peer.Handoff.Track(Chat, retired);
        peer.Native.Stream.Disconnect();
        await disconnected.Task.WaitAsync(ct);
        peer.Native.Clock.Now += TimeSpan.FromSeconds(31);
        var current = await peer.Start(ct);
        Assert.NotEqual(retired.Generation, current.Generation);

        peer.Handoff.Track(OtherChat, current);
        await peer.Sweep(ct);
        Assert.Equal([OtherChat], peer.Released());

        peer.Handoff.Track(Chat, current);
        await peer.Sweep(ct);
        Assert.Equal([OtherChat, Chat], peer.Released());
    }

    [Theory(Timeout = 10000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExplicitNativeResumePreservesTheDaemonUnloadPolicyAndReadsNeverResume(bool desktopMode)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new Peer();
        var scope = await peer.Start(ct);
        await using var sessions = new NativeSessionConnection(peer.Native.Context, peer.Native.Rpc,
            peer.Native.Observations, handoffClock: desktopMode ? peer.Native.Clock : null);

        await sessions.ReadAsync(Chat, scope, ct);
        Assert.False(peer.Resumes.Reader.TryRead(out _));
        using var hold = await sessions.HoldAsync(Chat, scope, ct);
        // Both modes now exclude same-chat archive while native work is being
        // admitted. Only the optional handoff worker remains mode-specific.
        Assert.NotNull(hold);
        var authority = new CommandContext(scope.Epoch, "synthetic-device", () => Task.CompletedTask, () => { });
        await sessions.PrepareAsync(Chat, scope, authority, ct);

        var resume = await peer.Resumes.Reader.ReadAsync(ct);
        var parameters = resume.GetProperty("params");
        Assert.Equal(Chat, parameters.GetProperty("threadId").GetString());
        Assert.True(parameters.GetProperty("excludeTurns").GetBoolean());
        Assert.False(parameters.TryGetProperty("config", out _));
        Assert.Empty(peer.Released());
    }

    private static JsonElement Turn(string status, string id = "turn") => JsonSerializer.SerializeToElement(new { data = new[] { new { id, status } } });
}
