using System.Text.Json;
using System.Text.Json.Nodes;
using System.Reflection;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core.Push;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

public sealed class DesktopPushVerificationTests
{
    private static string EventId => PushProtocol.Digest("completed:fixture:turn");

    private static JsonObject Completed() => new()
    {
        ["resumeState"] = "resumed",
        ["threadRuntimeStatus"] = new JsonObject { ["type"] = "idle" },
        ["turns"] = new JsonArray(new JsonObject { ["turnId"] = "turn", ["status"] = "completed" }),
        ["requests"] = new JsonArray()
    };

    private static JsonObject HistoryOnly(bool targetFirst)
    {
        var expected = new JsonObject { ["turnId"] = "turn", ["status"] = "completed" };
        var older = new JsonObject { ["turnId"] = "older", ["status"] = "completed" };
        var entities = new JsonObject();
        if (targetFirst) { entities["target"] = expected; entities["older"] = older; }
        else { entities["older"] = older; entities["target"] = expected; }
        var state = Completed(); state["turns"] = new JsonArray();
        state["turnHistory"] = new JsonObject { ["history"] = new JsonObject { ["entitiesByKey"] = entities } };
        return state;
    }

    private static void LatestNative(NativeSourcePeer native, string turn = "turn", string status = "completed", string runtime = "idle")
    {
        native.Thread = JsonSerializer.SerializeToElement(new { id = "fixture", status = new { type = runtime } });
        native.ExtraSend = (stream, request) =>
        {
            Assert.Equal("thread/turns/list", request.GetProperty("method").GetString());
            Assert.Equal("fixture", request.GetProperty("params").GetProperty("threadId").GetString());
            stream.Reply(request, new { data = new[] { new { id = turn, status } }, nextCursor = (string?)null });
        };
    }

    private static async Task<PushObservation> Start(NativeSourcePeer native, DesktopPeerFixture peer, DesktopPushSubscriptions push, CancellationToken ct)
    {
        LatestNative(native);
        peer.SetSnapshot(Completed(), 1);
        var baseline = new TaskCompletionSource<PushObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
        push.Changed += observation => baseline.TrySetResult(observation);
        var epoch = await native.Source.IdentityAsync(ct);
        await push.ConnectAsync(epoch, ct);
        push.Track(new ThreadSummary("fixture", "Synthetic", 1, "unknown", false, null), epoch);
        return await baseline.Task.WaitAsync(ct);
    }

    [Fact(Timeout = 30000)]
    public async Task FreshDesktopCompletionUsesIndependentReadOnlySnapshotsAndKeepsTheLiveBaseline()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        await using var peer = await DesktopPeerFixture.CreateAsync();
        await using var push = new DesktopPushSubscriptions(native.Context, () => new DesktopIpcClient(peer.Factory, peer.Clock), peer.Clock);
        var baseline = await Start(native, peer, push, ct);
        var verifier = Assert.IsAssignableFrom<IPushCompletionVerifier>(push);
        Assert.True(await verifier.VerifyIdleAsync("fixture", EventId, ct));
        Assert.True(await verifier.VerifyIdleAsync("fixture", EventId, ct));
        Assert.True(baseline.IsCurrentSource); Assert.True(baseline.IsCurrentIdle);
        Assert.Equal(4, peer.Factory.Connections.Count);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData("idle", true)]
    [InlineData("idle", false)]
    [InlineData("notLoaded", true)]
    [InlineData("notLoaded", false)]
    public async Task FreshDesktopCompletionAcceptsHistoryOnlyStateUsingTheNewestNativeTurn(string runtime, bool targetFirst)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        await using var peer = await DesktopPeerFixture.CreateAsync();
        await using var push = new DesktopPushSubscriptions(native.Context, () => new DesktopIpcClient(peer.Factory, peer.Clock), peer.Clock);
        var baseline = await Start(native, peer, push, ct);
        peer.SetSnapshot(HistoryOnly(targetFirst), 2); LatestNative(native, runtime: runtime);
        var verifier = Assert.IsAssignableFrom<IPushCompletionVerifier>(push);
        Assert.True(await verifier.VerifyIdleAsync("fixture", EventId, ct));
        Assert.True(await verifier.VerifyIdleAsync("fixture", EventId, ct));
        Assert.Equal(2, native.Requests.Count(request => request.GetProperty("method").GetString() == "thread/turns/list"));
        Assert.True(baseline.IsCurrentSource); Assert.True(baseline.IsCurrentIdle);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData("newer", "completed", "idle", true)]
    [InlineData("newer", "completed", "notLoaded", false)]
    [InlineData("newer", "inProgress", "active", true)]
    [InlineData("turn", "completed", "active", false)]
    [InlineData("turn", "completed", "unknown", true)]
    [InlineData("turn", "failed", "idle", false)]
    [InlineData("turn", "interrupted", "notLoaded", true)]
    public async Task FreshDesktopHistoryCompletionRejectsAChangedNativeLatestTurn(string latestTurn, string status, string runtime, bool targetFirst)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        await using var peer = await DesktopPeerFixture.CreateAsync();
        await using var push = new DesktopPushSubscriptions(native.Context, () => new DesktopIpcClient(peer.Factory, peer.Clock), peer.Clock);
        await Start(native, peer, push, ct);
        var state = HistoryOnly(targetFirst);
        state["turnHistory"]!["history"]!["entitiesByKey"]!["newer"] = new JsonObject { ["turnId"] = "newer", ["status"] = "completed" };
        peer.SetSnapshot(state, 2); LatestNative(native, latestTurn, status, runtime);
        var verifier = Assert.IsAssignableFrom<IPushCompletionVerifier>(push);
        Assert.False(await verifier.VerifyIdleAsync("fixture", EventId, ct));
        Assert.Contains(native.Requests, request => request.GetProperty("method").GetString() == "thread/turns/list");
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData("active-history")]
    [InlineData("missing-completion")]
    public async Task FreshDesktopHistoryCompletionRequiresAnExactCompletedTurnAndNoActiveHistory(string fault)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        await using var peer = await DesktopPeerFixture.CreateAsync();
        await using var push = new DesktopPushSubscriptions(native.Context, () => new DesktopIpcClient(peer.Factory, peer.Clock), peer.Clock);
        await Start(native, peer, push, ct);
        var state = HistoryOnly(true);
        var entities = state["turnHistory"]!["history"]!["entitiesByKey"]!.AsObject();
        if (fault == "active-history") entities["active"] = new JsonObject { ["turnId"] = "active", ["status"] = "inProgress" };
        else entities.Remove("target");
        peer.SetSnapshot(state, 2);
        var verifier = Assert.IsAssignableFrom<IPushCompletionVerifier>(push);
        Assert.False(await verifier.VerifyIdleAsync("fixture", EventId, ct));
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData("active")]
    [InlineData("newer-active")]
    [InlineData("newer-completed")]
    [InlineData("pending-input")]
    [InlineData("unknown-runtime")]
    [InlineData("missing-runtime")]
    [InlineData("failed")]
    [InlineData("interrupted")]
    [InlineData("not-resumed")]
    [InlineData("history-active")]
    public async Task FreshDesktopCompletionRejectsChangedOrIncompleteStateDespiteAnIdleCachedSnapshot(string fault)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        await using var peer = await DesktopPeerFixture.CreateAsync();
        await using var push = new DesktopPushSubscriptions(native.Context, () => new DesktopIpcClient(peer.Factory, peer.Clock), peer.Clock);
        var baseline = await Start(native, peer, push, ct);
        var current = Completed();
        switch (fault)
        {
            case "active": current["threadRuntimeStatus"]!["type"] = "active"; break;
            case "newer-active":
                current["turns"]!.AsArray().Add(new JsonObject { ["turnId"] = "newer", ["status"] = "inProgress" });
                current["threadRuntimeStatus"]!["type"] = "active"; break;
            case "newer-completed": current["turns"]!.AsArray().Add(new JsonObject { ["turnId"] = "newer", ["status"] = "completed" }); break;
            case "pending-input": current["requests"] = new JsonArray(new JsonObject()); break;
            case "unknown-runtime": current["threadRuntimeStatus"]!["type"] = "unknown"; break;
            case "missing-runtime": current.Remove("threadRuntimeStatus"); break;
            case "failed": current["turns"]![0]!["status"] = "failed"; break;
            case "interrupted": current["turns"]![0]!["status"] = "interrupted"; break;
            case "not-resumed": current["resumeState"] = "suspended"; break;
            case "history-active":
                current["turnHistory"] = new JsonObject { ["history"] = new JsonObject { ["entitiesByKey"] = new JsonObject
                { ["active"] = new JsonObject { ["turnId"] = "active", ["status"] = "inProgress" } } } }; break;
        }
        peer.SetSnapshot(current, 2);
        var verifier = Assert.IsAssignableFrom<IPushCompletionVerifier>(push);
        Assert.False(await verifier.VerifyIdleAsync("fixture", EventId, ct));
        Assert.True(baseline.IsCurrentIdle);
        Assert.Equal(3, peer.Factory.Connections.Count);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData("owner")]
    [InlineData("source")]
    public async Task FreshDesktopCompletionRejectsOwnershipOrAccountChangesDuringItsRead(string changed)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        await using var peer = await DesktopPeerFixture.CreateAsync();
        await using var push = new DesktopPushSubscriptions(native.Context, () => new DesktopIpcClient(peer.Factory, peer.Clock), peer.Clock);
        var baseline = await Start(native, peer, push, ct);
        var live = peer.Factory.Connections.ElementAt(1);
        peer.HoldDiscovery = count => count == 2;
        var verifier = Assert.IsAssignableFrom<IPushCompletionVerifier>(push);
        var verifying = verifier.VerifyIdleAsync("fixture", EventId, ct);
        var held = await peer.HeldDiscoveries.Reader.ReadAsync(ct);
        if (changed == "owner")
        {
            peer.Owner = "replacement-owner"; peer.EmitSnapshot("fixture", live);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(5));
            while (baseline.IsCurrentSource) await Task.Delay(5, deadline.Token);
        }
        else { native.AccountId = "workspace-two"; await native.Source.IdentityAsync(ct); }
        peer.ReleaseDiscovery(held);
        Assert.False(await verifying);
        Assert.False(baseline.IsCurrentSource);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task DesktopCompletionShutdownCancelsAndDrainsItsHeldFreshRead()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        await using var peer = await DesktopPeerFixture.CreateAsync();
        var push = new DesktopPushSubscriptions(native.Context, () => new DesktopIpcClient(peer.Factory, peer.Clock), peer.Clock);
        try
        {
            await Start(native, peer, push, ct);
            peer.HoldDiscovery = count => count == 2;
            var verifier = Assert.IsAssignableFrom<IPushCompletionVerifier>(push);
            var verifying = verifier.VerifyIdleAsync("fixture", EventId, ct);
            await peer.HeldDiscoveries.Reader.ReadAsync(ct);
            await push.DisposeAsync();
            try { Assert.False(await verifying); }
            catch (OperationCanceledException) { }
            Assert.All(peer.Factory.Connections.Skip(1), connection => Assert.True(connection.Closed));
            Assert.False(peer.Operations.Reader.TryRead(out _));
        }
        finally { await push.DisposeAsync(); }
    }

    [Fact(Timeout = 30000)]
    public async Task DesktopCompletionSnapshotsRetainOnlyTheCurrentBoundedInterests()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        await using var peer = await DesktopPeerFixture.CreateAsync();
        await using var push = new DesktopPushSubscriptions(native.Context, () => new DesktopIpcClient(peer.Factory, peer.Clock), peer.Clock);
        await Start(native, peer, push, ct);
        var registration = typeof(DesktopPushSubscriptions).GetField("current", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(push)!;
        var subscriptions = (DesktopSubscriptions)registration.GetType().GetProperty("Subscriptions")!.GetValue(registration)!;
        var latest = (Dictionary<string, DesktopStatusChange>)registration.GetType().GetProperty("Latest", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(registration)!;
        var changes = Channel.CreateUnbounded<string>();
        push.Changed += observation => changes.Writer.TryWrite(observation.Thread.Id);
        for (var index = 0; index < 36; index++)
        {
            var id = "chat-" + index;
            await subscriptions.OwnerSettingsAsync(id, ct);
            while (await changes.Reader.ReadAsync(ct) != id) { }
            Assert.InRange(latest.Count, 1, 32);
        }
        Assert.Equal(subscriptions.Observed().Select(thread => thread.Id).Order(), latest.Keys.Order());
        Assert.DoesNotContain("fixture", latest.Keys);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }
}
