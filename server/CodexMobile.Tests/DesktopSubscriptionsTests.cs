using System.Text;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Push;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class DesktopPeerFixture : IAsyncDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly List<Task> pumps = [];
    private readonly object gate = new();
    private JsonObject snapshot = JsonNode.Parse("{\"resumeState\":\"resumed\",\"threadRuntimeStatus\":{\"type\":\"active\"},\"turns\":[{\"turnId\":\"turn\",\"status\":\"inProgress\"}],\"requests\":[],\"latestThreadSettings\":{\"serviceTier\":\"priority\"},\"latestTokenUsageInfo\":{\"modelContextWindow\":200000,\"last\":{\"totalTokens\":42}}}")!.AsObject();
    private int discoveries;
    public AccountClock Clock { get; } = new();
    public FixtureDesktopFactory Factory { get; } = new();
    public DesktopIpcClient Client { get; }
    public DesktopSubscriptions Subscriptions { get; }
    public DesktopOwnerCommands Commands { get; }
    public Channel<DesktopStatusChange> Changes { get; } = Channel.CreateUnbounded<DesktopStatusChange>();
    public Channel<JsonObject> HeldDiscoveries { get; } = Channel.CreateUnbounded<JsonObject>();
    public Channel<JsonObject> HeldSettings { get; } = Channel.CreateUnbounded<JsonObject>();
    public Channel<JsonObject> Following { get; } = Channel.CreateUnbounded<JsonObject>();
    public Channel<JsonObject> Operations { get; } = Channel.CreateUnbounded<JsonObject>();
    public bool NativeFollowing { get; private set; }
    public Func<int, bool>? HoldDiscovery { get; set; }
    public bool AutoSnapshot { get; set; } = true;
    public bool HoldSettings { get; set; }
    public string Model { get; set; } = "model";
    public string? Effort { get; set; } = "low";
    public string Owner { get; set; } = "owner";
    public bool HasOwner { get; set; } = true;
    public int StreamVersion { get; set; } = 11;
    public double Revision { get; set; } = 1;
    public FixtureDesktopStream Stream => Factory.Connections.Last();
    private DesktopPeerFixture()
    {
        Factory.Create = () => { var stream = new FixtureDesktopStream(); lock (gate) pumps.Add(Task.Run(() => PumpAsync(stream))); return stream; };
        Client = new(Factory, Clock); Subscriptions = new(Client, Clock); Commands = new(Client);
        Subscriptions.Changed += change => Changes.Writer.TryWrite(change);
    }
    public static async Task<DesktopPeerFixture> CreateAsync()
    { var peer = new DesktopPeerFixture(); await peer.Subscriptions.TryConnectAsync(TestContext.Current.CancellationToken); return peer; }
    private async Task PumpAsync(FixtureDesktopStream stream)
    {
        try
        {
            await foreach (var request in stream.Sent.Reader.ReadAllAsync(lifetime.Token))
            {
                var method = request["method"]?.GetValue<string>();
                if (method == "initialize") continue;
                if (method == "thread-owner-discovery")
                {
                    var discovery = Interlocked.Increment(ref discoveries);
                    if (HoldDiscovery?.Invoke(discovery) == true) HeldDiscoveries.Writer.TryWrite(request);
                    else ReplyDiscovery(stream, request);
                }
                else if (method == "thread-follower-read-model-settings")
                { if (HoldSettings) HeldSettings.Writer.TryWrite(request); else ReplySettings(request, stream); }
                else if (method == "thread-stream-following-changed")
                {
                    NativeFollowing = request["params"]!["following"]!.GetValue<bool>();
                    Following.Writer.TryWrite(request);
                    if (request["params"]!["following"]!.GetValue<bool>() && AutoSnapshot) EmitSnapshot(request["params"]!["conversationId"]!.GetValue<string>(), stream);
                }
                else Operations.Writer.TryWrite(request);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }
    private void ReplyDiscovery(FixtureDesktopStream stream, JsonObject request)
    {
        if (!HasOwner)
        {
            stream.Feed(Encoding.UTF8.GetString(NativeJson.Serialize(new { type = "response", requestId = request["requestId"]!.GetValue<string>(), resultType = "error", error = "no-client-found" })));
            return;
        }
        stream.Feed(Encoding.UTF8.GetString(NativeJson.Serialize(new { type = "response", requestId = request["requestId"]!.GetValue<string>(), resultType = "success", handledByClientId = Owner, result = new { } })));
    }
    public void ReleaseDiscovery(JsonObject request) => ReplyDiscovery(Stream, request);
    public void ReplySettings(JsonObject request, FixtureDesktopStream? stream = null) => (stream ?? Stream).Reply(request, new { settings = new { model = Model, reasoningEffort = Effort, resumeState = "resumed", threadSource = "user" } });
    public void SetSnapshot(JsonObject state, double revision) { lock (gate) { snapshot = (JsonObject)state.DeepClone(); Revision = revision; } }
    public JsonObject Snapshot() { lock (gate) return (JsonObject)snapshot.DeepClone(); }
    public void EmitSnapshot(string threadId = "fixture", FixtureDesktopStream? stream = null)
    {
        JsonObject state; double revision; lock (gate) { state = (JsonObject)snapshot.DeepClone(); revision = Revision; }
        (stream ?? Stream).Feed(Encoding.UTF8.GetString(NativeJson.Serialize(new { type = "broadcast", sourceClientId = Owner, method = "thread-stream-state-changed", version = StreamVersion,
            @params = new { hostId = "local", conversationId = threadId, change = new { type = "snapshot", revision, conversationState = state } } })));
    }
    public void EmitPatches(JsonArray patches, double baseRevision = 1, double revision = 2) => Stream.Feed(Encoding.UTF8.GetString(NativeJson.Serialize(new { type = "broadcast", sourceClientId = Owner, method = "thread-stream-state-changed", version = StreamVersion,
        @params = new { hostId = "local", conversationId = "fixture", change = new { type = "patches", baseRevision, revision, patches } } })));
    public async Task TrackAsync()
    {
        Subscriptions.Track(new ThreadSummary("fixture", "Synthetic", 1, "unknown", false, null));
        await Changes.Reader.ReadAsync(TestContext.Current.CancellationToken);
    }
    public async Task BarrierAsync()
    { await Client.RequestAsync(DesktopOperation.ReadModelSettings, new { conversationId = "fixture" }, Owner, TestContext.Current.CancellationToken); }
    public async ValueTask DisposeAsync()
    {
        await Subscriptions.DisposeAsync(); lifetime.Cancel(); Task[] active; lock (gate) active = pumps.ToArray(); await Task.WhenAll(active); await Client.DisposeAsync();
    }
}

public sealed class DesktopSubscriptionsTests
{
    [Theory(Timeout = 30000)]
    [InlineData(11, "thread-unarchived", 1)]
    [InlineData(13, "thread-unarchived", 1)]
    [InlineData(11, "thread-stream-following-changed", 1)]
    [InlineData(13, "thread-stream-following-changed", 1)]
    [InlineData(11, "thread-read-state-changed", 3)]
    [InlineData(13, "thread-read-state-changed", 3)]
    public async Task UnrelatedForeignBroadcastCannotEraseTheRunningOwnerOrCompletionBaseline(int streamVersion, string method, int foreignVersion)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = await DesktopPeerFixture.CreateAsync(); peer.StreamVersion = streamVersion;
        peer.Subscriptions.Track(new("fixture", "Synthetic", 1, "unknown", false, null));
        var running = await peer.Changes.Reader.ReadAsync(ct);
        var owner = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        Assert.True(running.IsCurrentPushSource); Assert.True(owner.IsCurrent);
        var discoveries = peer.Stream.Methods.Count(value => value == "thread-owner-discovery");
        var follows = peer.Stream.Methods.Count(value => value == "thread-stream-following-changed");
        peer.HoldDiscovery = _ => true;
        peer.Stream.Feed(Encoding.UTF8.GetString(NativeJson.Serialize(new
        {
            type = "broadcast", sourceClientId = "unrelated-observer", method, version = foreignVersion,
            @params = new { hostId = "local", conversationId = "fixture", following = true }
        })));
        await peer.BarrierAsync();
        Assert.True(owner.IsCurrent); Assert.True(running.IsCurrentPushSource);
        Assert.Equal("running", Assert.Single(peer.Subscriptions.Observed()).Phase);
        Assert.False(peer.Changes.Reader.TryRead(out _));
        Assert.Equal(discoveries, peer.Stream.Methods.Count(value => value == "thread-owner-discovery"));
        Assert.Equal(follows, peer.Stream.Methods.Count(value => value == "thread-stream-following-changed"));
        peer.EmitPatches(JsonNode.Parse("[{\"op\":\"replace\",\"path\":[\"threadRuntimeStatus\",\"type\"],\"value\":\"idle\"},{\"op\":\"replace\",\"path\":[\"turns\",0,\"status\"],\"value\":\"completed\"}]")!.AsArray());
        var completed = await peer.Changes.Reader.ReadAsync(ct);
        var notification = PushTransitions.Transition("fixture", false, completed.Previous, completed.Current);
        Assert.NotNull(notification); Assert.Equal("completed", notification.Kind);
        Assert.Equal(PushProtocol.Digest("completed:fixture:turn"), notification.EventId);
        Assert.True(completed.IsCurrentPushState); Assert.True(running.IsCurrentPushSource); Assert.True(owner.IsCurrent);
        await peer.BarrierAsync(); Assert.False(peer.Changes.Reader.TryRead(out _));
        Assert.Equal(discoveries, peer.Stream.Methods.Count(value => value == "thread-owner-discovery"));
        Assert.Equal(follows, peer.Stream.Methods.Count(value => value == "thread-stream-following-changed"));
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task DelayedMissingOwnerCannotEraseNewerSameOwnerAuthority(bool background, bool snapshot)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = await DesktopPeerFixture.CreateAsync();
        var idle = peer.Snapshot(); idle["threadRuntimeStatus"]!["type"] = "idle"; idle["turns"]![0]!["status"] = "completed";
        peer.SetSnapshot(idle, 1); await peer.TrackAsync();
        var current = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        await peer.Subscriptions.RefreshCatalogAsync(peer.Subscriptions.Observed(), ct);
        peer.Clock.Now += TimeSpan.FromSeconds(4); peer.HoldDiscovery = _ => true;
        Task reading = background
            ? peer.Subscriptions.RefreshCatalogAsync(peer.Subscriptions.Observed(), ct)
            : peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        var held = await peer.HeldDiscoveries.Reader.ReadAsync(ct);
        peer.HoldDiscovery = null;
        if (snapshot)
        {
            var running = peer.Snapshot(); running["threadRuntimeStatus"]!["type"] = "active"; running["turns"]![0]!["status"] = "inProgress";
            peer.SetSnapshot(running, 2); peer.EmitSnapshot();
            Assert.Equal("running", (await peer.Changes.Reader.ReadAsync(ct)).Thread.Phase);
        }
        else current = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        peer.HasOwner = false; peer.ReleaseDiscovery(held);
        if (background) await reading;
        else Assert.Equal("desktop_owner_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => reading)).Code);
        Assert.Equal(snapshot ? "running" : "idle", Assert.Single(peer.Subscriptions.Observed()).Phase);
        Assert.True(current.IsCurrent); Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData("idle", "completed")]
    [InlineData("active", "inProgress")]
    public async Task MissingDesktopOwnerInvalidatesPreviouslyKnownActivity(string runtime, string turnStatus)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = await DesktopPeerFixture.CreateAsync();
        var state = peer.Snapshot(); state["threadRuntimeStatus"]!["type"] = runtime; state["turns"]![0]!["status"] = turnStatus;
        peer.SetSnapshot(state, 1); await peer.TrackAsync();
        Assert.Equal(runtime == "active" ? "running" : "idle", Assert.Single(peer.Subscriptions.Observed()).Phase);
        var known = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct); Assert.True(known.IsCurrent);
        peer.HasOwner = false;
        var missing = await Assert.ThrowsAsync<ApiFault>(() => peer.Subscriptions.OwnerSettingsAsync("fixture", ct));
        Assert.Equal("desktop_owner_unavailable", missing.Code);
        Assert.Equal("unknown", Assert.Single(peer.Subscriptions.Observed()).Phase); Assert.False(known.IsCurrent);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task Version13BackgroundSnapshotStartsBoundedReadOnlyFollowing()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); peer.StreamVersion = 13;
        peer.EmitSnapshot(); await peer.BarrierAsync();
        Assert.Contains(peer.Subscriptions.Observed(), row => row.Id == "fixture");
        var observed = await peer.Changes.Reader.ReadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("running", observed.Thread.Phase); Assert.NotNull(observed.Current);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task Version13SnapshotsAndPatchesPreserveIdleAndRunningState()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); peer.StreamVersion = 13;
        var state = peer.Snapshot(); state["threadRuntimeStatus"]!["type"] = "idle"; state["turns"]![0]!["status"] = "completed";
        peer.SetSnapshot(state, 1); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        Assert.Equal("idle", peer.Subscriptions.Observed().Single().Phase);
        var idle = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        Assert.True(idle.IsCurrent); Assert.Null(idle.ActiveTurnId); Assert.Equal("priority", idle.Settings["serviceTier"]!.GetValue<string>());
        peer.EmitPatches(JsonNode.Parse("[{\"op\":\"replace\",\"path\":[\"threadRuntimeStatus\",\"type\"],\"value\":\"active\"},{\"op\":\"replace\",\"path\":[\"turns\",0,\"status\"],\"value\":\"inProgress\"}]")!.AsArray());
        var running = await peer.Changes.Reader.ReadAsync(ct);
        Assert.Equal("running", running.Thread.Phase); Assert.NotNull(running.Current); Assert.False(running.IsCurrentIdle);
        var owner = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        Assert.True(owner.IsCurrent); Assert.Equal("turn", owner.ActiveTurnId);
        peer.EmitPatches(JsonNode.Parse("[{\"op\":\"replace\",\"path\":[\"threadRuntimeStatus\",\"type\"],\"value\":\"idle\"},{\"op\":\"replace\",\"path\":[\"turns\",0,\"status\"],\"value\":\"completed\"}]")!.AsArray(), 2, 3);
        var completed = await peer.Changes.Reader.ReadAsync(ct);
        Assert.Equal("idle", completed.Thread.Phase); Assert.True(completed.IsCurrentIdle); Assert.True(completed.IsCurrentPushState);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task Version13PendingInputRetainsItsScopeAndRejectsAChangedOwner()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); peer.StreamVersion = 13;
        var state = peer.Snapshot(); state["requests"] = new JsonArray(Question("Current version13 question"));
        peer.SetSnapshot(state, 1); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        Assert.Equal("waiting", peer.Subscriptions.Observed().Single().Phase);
        var pending = await peer.Subscriptions.PendingInputsAsync("fixture", false, ct);
        Assert.True(pending.IsCurrent); Assert.Equal("waiting", pending.Phase); Assert.True(pending.TurnActive);
        Assert.Equal("mcpServer/elicitation/request", pending.Requests[0]!["method"]!.GetValue<string>());
        Assert.Equal("Current version13 question", pending.Requests[0]!["params"]!["message"]!.GetValue<string>());
        peer.Owner = "new-owner"; peer.HoldDiscovery = _ => true; peer.EmitSnapshot();
        await peer.HeldDiscoveries.Reader.ReadAsync(ct);
        Assert.False(pending.IsCurrent); Assert.Equal("unknown", peer.Subscriptions.Observed().Single().Phase);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData(12)]
    [InlineData(14)]
    public async Task UnauditedStreamVersionsInvalidateTheCurrentPendingObservation(int streamVersion)
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); var ct = TestContext.Current.CancellationToken;
        var state = peer.Snapshot(); state["requests"] = new JsonArray(Question("Known version11 question"));
        peer.SetSnapshot(state, 1); await peer.TrackAsync();
        var pending = await peer.Subscriptions.PendingInputsAsync("fixture", false, ct); Assert.True(pending.IsCurrent);
        peer.AutoSnapshot = false; peer.StreamVersion = streamVersion; peer.EmitSnapshot();
        var invalid = await peer.Changes.Reader.ReadAsync(ct);
        Assert.Null(invalid.Current); Assert.Equal("unknown", invalid.Thread.Phase); Assert.False(pending.IsCurrent);
        Assert.False(invalid.IsCurrentIdle); Assert.False(invalid.IsCurrentPushState);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewBackgroundChatReplacesTheOldestColdInterestAtCapacity(bool idle)
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); var ct = TestContext.Current.CancellationToken;
        var state = peer.Snapshot(); state["threadRuntimeStatus"]!["type"] = "idle"; state["turns"]![0]!["status"] = "completed";
        peer.SetSnapshot(state, 1); peer.AutoSnapshot = idle;
        DesktopStatusChange? oldest = null;
        for (var index = 0; index < 32; index++)
        {
            peer.Subscriptions.Track(new("cold-" + index, "Synthetic background", index, "unknown", false, null));
            if (idle) { var change = await peer.Changes.Reader.ReadAsync(ct); if (index == 0) oldest = change; }
        }
        peer.Subscriptions.Track(new("newest", "Newest running chat", 100, "running", false, null));
        Assert.Contains(peer.Subscriptions.Observed(), row => row.Id == "newest");
        Assert.DoesNotContain(peer.Subscriptions.Observed(), row => row.Id == "cold-0");
        Assert.Equal(32, peer.Subscriptions.Observed().Length);
        if (idle)
        {
            Assert.False(oldest!.IsCurrentPushSource); Assert.False(oldest.IsCurrentPushState);
            Assert.Equal("newest", (await peer.Changes.Reader.ReadAsync(ct)).Thread.Id);
            var follows = new List<JsonObject>(); while (peer.Following.Reader.TryRead(out var follow)) follows.Add(follow);
            Assert.Contains(follows, row => row["params"]!["conversationId"]!.GetValue<string>() == "cold-0" && !row["params"]!["following"]!.GetValue<bool>());
            Assert.Contains(follows, row => row["params"]!["conversationId"]!.GetValue<string>() == "newest" && row["params"]!["following"]!.GetValue<bool>());
        }
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task BackgroundCapacityRetainsACompletionThroughItsVerificationWindow()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); var ct = TestContext.Current.CancellationToken;
        await peer.TrackAsync();
        var idle = peer.Snapshot(); idle["threadRuntimeStatus"]!["type"] = "idle"; idle["turns"]![0]!["status"] = "completed";
        peer.SetSnapshot(idle, 1);
        for (var index = 0; index < 31; index++)
        {
            peer.Subscriptions.Track(new("cold-" + index, "Synthetic background", index + 2, "unknown", false, null));
            await peer.Changes.Reader.ReadAsync(ct);
        }
        peer.EmitPatches(JsonNode.Parse("[{\"op\":\"replace\",\"path\":[\"threadRuntimeStatus\",\"type\"],\"value\":\"idle\"},{\"op\":\"replace\",\"path\":[\"turns\",0,\"status\"],\"value\":\"completed\"}]")!.AsArray());
        var completion = await peer.Changes.Reader.ReadAsync(ct); Assert.True(completion.IsCurrentPushState);
        peer.Subscriptions.Track(new("newest", "Newest running chat", 100, "running", false, null));
        Assert.Contains(peer.Subscriptions.Observed(), row => row.Id == "newest");
        Assert.True(completion.IsCurrentPushState); Assert.True(completion.IsCurrentPushSource);
        Assert.DoesNotContain(peer.Subscriptions.Observed(), row => row.Id == "cold-0");
        await peer.Changes.Reader.ReadAsync(ct);
        peer.Clock.Now += TimeSpan.FromSeconds(31);
        peer.Subscriptions.Track(new("next", "Next running chat", 101, "running", false, null));
        Assert.Contains(peer.Subscriptions.Observed(), row => row.Id == "next");
        Assert.DoesNotContain(peer.Subscriptions.Observed(), row => row.Id == "fixture");
        Assert.False(completion.IsCurrentPushSource); Assert.False(completion.IsCurrentPushState);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData("running")]
    [InlineData("waiting")]
    [InlineData("queued")]
    public async Task BackgroundCapacityNeverEvictsActiveInputOrQueuedWork(string kind)
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); var ct = TestContext.Current.CancellationToken;
        var state = peer.Snapshot();
        if (kind == "waiting") state["requests"] = new JsonArray(Question("Pending synthetic input"));
        if (kind == "queued") { state["threadRuntimeStatus"]!["type"] = "idle"; state["turns"]![0]!["status"] = "completed"; }
        peer.SetSnapshot(state, 1); var retained = new List<DesktopStatusChange>();
        for (var index = 0; index < 32; index++)
        {
            peer.Subscriptions.Track(new("busy-" + index, "Work to preserve", index, "unknown", kind == "queued", null));
            retained.Add(await peer.Changes.Reader.ReadAsync(ct));
        }
        peer.Subscriptions.Track(new("newest", "Overflow chat", 100, "running", false, null));
        Assert.DoesNotContain(peer.Subscriptions.Observed(), row => row.Id == "newest"); Assert.Equal(32, peer.Subscriptions.Observed().Length);
        Assert.All(retained, change => Assert.True(change.IsCurrentPushSource));
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    private static JsonObject Question(string message) => JsonNode.Parse("{\"id\":42,\"method\":\"mcpServer/elicitation/request\",\"params\":{\"threadId\":\"fixture\",\"turnId\":\"turn\",\"mode\":\"form\",\"message\":\"placeholder\",\"requestedSchema\":{\"type\":\"object\",\"properties\":{},\"required\":[],\"additionalProperties\":false},\"_meta\":{\"codex_approval_kind\":\"mcp_tool_call\",\"tool_params_display\":[{\"name\":\"Location\",\"value\":\"synthetic\"}]}}}")!.AsObject() is { } value ? SetMessage(value, message) : throw new InvalidOperationException();
    private static JsonObject SetMessage(JsonObject value, string message) { value["params"]!["message"] = message; return value; }
    [Fact(Timeout = 30000)]
    public async Task DesktopSubscriptionsRetainOnlyCanonicalStatusAndWindowedUsage()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        Assert.Equal("running", peer.Subscriptions.Observed().Single().Phase);
        var owner = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct); Assert.True(owner.IsCurrent); Assert.Equal("priority", owner.Settings["serviceTier"]!.GetValue<string>()); Assert.Equal("turn", owner.ActiveTurnId);
        var usage = await peer.Subscriptions.TokenUsageAsync(peer.Subscriptions.Observed().Single(), ct); Assert.Equal(42, usage!["last"]!["totalTokens"]!.GetValue<double>());
        peer.EmitPatches(JsonNode.Parse("[{\"op\":\"replace\",\"path\":[\"threadRuntimeStatus\",\"type\"],\"value\":\"idle\"},{\"op\":\"replace\",\"path\":[\"turns\",0,\"status\"],\"value\":\"completed\"}]")!.AsArray());
        var changed = await peer.Changes.Reader.ReadAsync(ct); Assert.True(changed.IsCurrentIdle); Assert.Equal("idle", peer.Subscriptions.Observed().Single().Phase);
        changed.Current!["resumeState"] = "caller-change"; Assert.True(changed.IsCurrentIdle);
        peer.Stream.Feed("{\"type\":\"broadcast\",\"method\":\"thread-queued-followups-changed\",\"version\":2,\"sourceClientId\":\"owner\",\"params\":{\"hostId\":\"local\",\"conversationId\":\"fixture\",\"messages\":[{}]}}"); await peer.BarrierAsync();
        Assert.False(changed.IsCurrentIdle); Assert.True(peer.Subscriptions.Observed().Single().Queued);
    }
    [Fact(Timeout = 30000)]
    public async Task LostOwnerImmediatelyInvalidatesAnExistingCommandScopeDuringRediscovery()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        var scope = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct); Assert.True(scope.IsCurrent);
        peer.Owner = "different-owner"; peer.HoldDiscovery = _ => true; peer.EmitSnapshot(); await peer.HeldDiscoveries.Reader.ReadAsync(ct);
        Assert.False(scope.IsCurrent);
        var fault = await Assert.ThrowsAsync<ApiFault>(() => peer.Commands.StartTurnAsync(scope, new(), ct)); Assert.Equal("source_changed", fault.Code); Assert.False(peer.Operations.Reader.TryRead(out _));
    }
    [Fact(Timeout = 30000)]
    public async Task DelayedOwnerSettingsCannotAdoptAnInvalidationThatHappenedDuringItsRead()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        peer.HoldSettings = true;
        var reading = peer.Subscriptions.OwnerSettingsAsync("fixture", ct); var held = await peer.HeldSettings.Reader.ReadAsync(ct);
        peer.Owner = "new-owner"; peer.HoldDiscovery = _ => true; peer.EmitSnapshot(); await peer.HeldDiscoveries.Reader.ReadAsync(ct);
        peer.ReplySettings(held);
        Assert.Equal("desktop_state_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => reading)).Code);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }
    [Fact(Timeout = 30000)]
    public async Task FreshPendingReadRejectsSnapshotsBeforeItsNewFollowIsAdmitted()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); var state = peer.Snapshot(); state["requests"] = new JsonArray(Question("Old question")); peer.SetSnapshot(state, 1); await peer.TrackAsync();
        var ct = TestContext.Current.CancellationToken; peer.AutoSnapshot = false; peer.HoldDiscovery = count => count == 3;
        var pending = peer.Subscriptions.PendingInputsAsync("fixture", true, ct); var held = await peer.HeldDiscoveries.Reader.ReadAsync(ct);
        peer.EmitSnapshot(); await peer.BarrierAsync(); Assert.False(pending.IsCompleted);
        peer.ReleaseDiscovery(held); await peer.Following.Reader.ReadAsync(ct); await peer.Following.Reader.ReadAsync(ct); await peer.BarrierAsync(); Assert.False(pending.IsCompleted);
        state["requests"] = new JsonArray(Question("Current question")); peer.SetSnapshot(state, 2); peer.EmitSnapshot();
        var result = await pending; Assert.Equal("Current question", result.Requests[0]!["params"]!["message"]!.GetValue<string>()); Assert.True(result.IsCurrent);
    }
    [Fact(Timeout = 30000)]
    public async Task PendingClonesCannotChangeAuthorityAndDetailPatchesRequireCanonicalRefresh()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); var state = peer.Snapshot(); state["requests"] = new JsonArray(Question("Original")); peer.SetSnapshot(state, 1); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        var first = await peer.Subscriptions.PendingInputsAsync("fixture", false, ct); first.Requests[0]!["params"]!["message"] = "caller";
        Assert.Equal("Original", (await peer.Subscriptions.PendingInputsAsync("fixture", false, ct)).Requests[0]!["params"]!["message"]!.GetValue<string>());
        state["requests"] = new JsonArray(Question("Changed")); peer.SetSnapshot(state, 2);
        peer.EmitPatches(JsonNode.Parse("[{\"op\":\"replace\",\"path\":[\"requests\",0,\"params\",\"message\"],\"value\":\"Changed\"}]")!.AsArray()); await peer.Changes.Reader.ReadAsync(ct); Assert.False(first.IsCurrent);
        var second = await peer.Subscriptions.PendingInputsAsync("fixture", false, ct); Assert.Equal("Changed", second.Requests[0]!["params"]!["message"]!.GetValue<string>()); Assert.True(second.IsCurrent);
    }
    [Fact(Timeout = 30000)]
    public async Task DetachingAnInterestCannotFollowItAfterItsDelayedDiscoveryReturns()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); var ct = TestContext.Current.CancellationToken; peer.HoldDiscovery = _ => true;
        peer.Subscriptions.Track(new("fixture", "Synthetic", 1, "unknown", false, null)); var discovery = await peer.HeldDiscoveries.Reader.ReadAsync(ct);
        peer.Subscriptions.Unwatch("fixture"); peer.ReleaseDiscovery(discovery); await peer.BarrierAsync(); Assert.Empty(peer.Subscriptions.Observed()); Assert.False(peer.Following.Reader.TryRead(out _));
    }
    [Fact(Timeout = 30000)]
    public async Task DetachingAfterOwnerLossStillCleansThePreviouslyAdmittedNativeFollow()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        await peer.Following.Reader.ReadAsync(ct); peer.Owner = "new-owner"; peer.HoldDiscovery = _ => true; peer.EmitSnapshot();
        var discovery = await peer.HeldDiscoveries.Reader.ReadAsync(ct);
        peer.Subscriptions.Unwatch("fixture"); peer.ReleaseDiscovery(discovery); await peer.BarrierAsync();
        var detached = await peer.Following.Reader.ReadAsync(ct);
        Assert.Equal("owner", detached["targetClientIds"]![0]!.GetValue<string>()); Assert.False(detached["params"]!["following"]!.GetValue<bool>());
        Assert.Empty(peer.Subscriptions.Observed()); Assert.False(peer.Following.Reader.TryRead(out _));
    }
    [Fact(Timeout = 30000)]
    public async Task RapidReattachmentCannotBeDisabledByAnOlderDetachedCleanup()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        for (var iteration = 0; iteration < 64; iteration++)
        {
            peer.Subscriptions.Unwatch("fixture"); await peer.TrackAsync(); await peer.BarrierAsync();
            Assert.True(peer.NativeFollowing); Assert.Equal("running", peer.Subscriptions.Observed().Single().Phase);
            var flags = new List<bool>(); while (peer.Following.Reader.TryRead(out var changed)) flags.Add(changed["params"]!["following"]!.GetValue<bool>());
            Assert.True(flags.Last());
        }
    }
    [Fact(Timeout = 30000)]
    public async Task SubscriptionShutdownDrainsBlockedUnfollowAndClosesOnlyItsObserver()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        peer.Stream.BlockBodyWrites = true; peer.Subscriptions.Unwatch("fixture"); await peer.Stream.BodyWriteStarted.Task.WaitAsync(ct);
        await Task.WhenAll(peer.Subscriptions.DisposeAsync().AsTask(), peer.Subscriptions.DisposeAsync().AsTask()); Assert.True(peer.Stream.Closed); Assert.False(peer.Client.Available); Assert.Empty(peer.Subscriptions.Observed());
    }
    [Fact(Timeout = 30000)]
    public async Task SaturatedCleanupRetiresItsObserverInsteadOfOrphaningNativeFollows()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        // Fault-inject the worker limit after a real framed follow is admitted.
        // This tests cleanup under saturation without creating 64 native peers.
        var type = typeof(DesktopSubscriptions);
        var gate = type.GetField("gate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(peer.Subscriptions)!;
        var workers = (HashSet<Task>)type.GetField("workers", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(peer.Subscriptions)!;
        var held = Enumerable.Range(0, 64).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        try
        {
            lock (gate) foreach (var item in held) workers.Add(item.Task);
            peer.Subscriptions.Unwatch("fixture");
            await peer.Stream.Closing.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.False(peer.Client.Available); Assert.True(peer.Stream.Closed); Assert.Empty(peer.Subscriptions.Observed());
        }
        finally { foreach (var item in held) item.TrySetResult(); }
    }

    [Fact(Timeout = 30000)]
    public async Task ObserverReconnectRestoresReadOnlyFollowingWithoutReplayingAnOwnerCommand()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        var oldScope = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct); peer.Stream.Disconnect();
        await peer.Stream.Closing.Task.WaitAsync(ct); Assert.False(oldScope.IsCurrent);
        peer.Clock.Now += TimeSpan.FromSeconds(31); Assert.True(await peer.Subscriptions.TryConnectAsync(ct));
        await peer.Changes.Reader.ReadAsync(ct); Assert.Equal(2, peer.Factory.Connections.Count); Assert.Equal("running", peer.Subscriptions.Observed().Single().Phase);
        Assert.False(peer.Operations.Reader.TryRead(out _));
        Assert.True((await peer.Subscriptions.OwnerSettingsAsync("fixture", ct)).IsCurrent);
    }
    [Fact(Timeout = 30000)]
    public async Task FailedOldUnsubscribeCannotPreventFollowingAfterReconnect()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        var old = peer.Stream; old.BlockBodyWrites = true; peer.Owner = "new-owner"; peer.EmitSnapshot();
        await old.BodyWriteStarted.Task.WaitAsync(ct); old.Disconnect(); await old.Closing.Task.WaitAsync(ct);
        peer.Clock.Now += TimeSpan.FromSeconds(31); Assert.True(await peer.Subscriptions.TryConnectAsync(ct));
        await peer.Changes.Reader.ReadAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.Equal("running", peer.Subscriptions.Observed().Single().Phase);
        Assert.Contains("thread-stream-following-changed", peer.Stream.Methods); Assert.Equal(2, peer.Factory.Connections.Count);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }
    [Fact(Timeout = 30000)]
    public async Task CleanupWaitingBehindAMutationWriterRetiresRatherThanOrphaningTheFollow()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        var owner = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct); var old = peer.Stream; old.BlockBodyWrites = true;
        var sending = peer.Commands.StartTurnAsync(owner, new(), ct); await old.BodyWriteStarted.Task.WaitAsync(ct);
        peer.Owner = "new-owner"; peer.EmitSnapshot();
        // Unsubscribe cannot obtain the writer held by the longer mutation.
        // Its own deadline must close that generation, including pre-admission.
        await old.Closing.Task.WaitAsync(TimeSpan.FromSeconds(7), ct);
        Assert.Equal("command_outcome_unknown", (await Assert.ThrowsAsync<ApiFault>(() => sending)).Code);
        Assert.True(old.Closed); Assert.False(peer.Client.Available);
        peer.Clock.Now += TimeSpan.FromSeconds(31); Assert.True(await peer.Subscriptions.TryConnectAsync(ct));
        await peer.Changes.Reader.ReadAsync(ct); Assert.Equal("running", peer.Subscriptions.Observed().Single().Phase);
        Assert.DoesNotContain("thread-follower-start-turn", peer.Stream.Methods);
    }
}
