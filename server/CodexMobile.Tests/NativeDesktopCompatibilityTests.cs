using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.Observation;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeDesktopCompatibilityTests
{
    [Fact(Timeout = 30000)]
    public async Task ConfirmedUnsupportedOwnerStreamReportsExplicitCompatibilityInsteadOfAnUnknownSummary()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = await DesktopPeerFixture.CreateAsync();
        peer.StreamVersion = 13; await peer.TrackAsync();
        var previous = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        peer.AutoSnapshot = false; peer.StreamVersion = 14; peer.EmitSnapshot(); await peer.Changes.Reader.ReadAsync(ct);
        var fault = await Assert.ThrowsAnyAsync<ApiFault>(() => peer.Subscriptions.OwnerSettingsAsync("fixture", ct));
        Assert.Equal(503, fault.Status); Assert.Equal("desktop_incompatible", fault.Code); Assert.False(fault.Retryable);
        Assert.Equal("adapt_pc_server", fault.RequiredAction);
        Assert.Contains("PC server changes are required for this Desktop version.", fault.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("No message was queued", fault.Message, StringComparison.Ordinal);
        Assert.True(previous.IsCurrent); Assert.False(previous.IsQueueProtocolCurrent);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    private static async Task MarkUnsupported(DesktopPeerFixture peer, CancellationToken ct)
    {
        peer.AutoSnapshot = false; peer.StreamVersion = 14; peer.EmitSnapshot();
        await peer.Changes.Reader.ReadAsync(ct);
    }
    private static JsonObject Packet(DesktopPeerFixture peer) => new()
    {
        ["type"] = "broadcast", ["method"] = "thread-stream-state-changed", ["version"] = 14, ["sourceClientId"] = peer.Owner,
        ["params"] = new JsonObject { ["hostId"] = "local", ["conversationId"] = "fixture", ["change"] = new JsonObject { ["type"] = "snapshot", ["revision"] = 2, ["conversationState"] = peer.Snapshot() } }
    };
    private static async Task Emit(DesktopPeerFixture peer, JsonObject message, CancellationToken ct)
    {
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Observed(JsonObject _) => received.TrySetResult();
        peer.Client.Broadcast += Observed;
        try { peer.Stream.Feed(JsonSerializer.Serialize(message)); await received.Task.WaitAsync(ct); }
        finally { peer.Client.Broadcast -= Observed; }
    }

    [Fact(Timeout = 30000)]
    public async Task AColdConfirmedOwnerReportsUnsupportedStreamWithoutReturningAnInventedLegacyProtocol()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = await DesktopPeerFixture.CreateAsync(); peer.StreamVersion = 14;
        var fault = await Assert.ThrowsAsync<DesktopCompatibilityFault>(() => peer.Subscriptions.OwnerSettingsAsync("fixture", ct));
        Assert.Equal(14, fault.StreamVersion); Assert.Equal("adapt_pc_server", fault.RequiredAction);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task ConfirmedIncompatibilitySurvivesMalformedFramesAndRefollowUntilAValidSupportedSnapshotArrives()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = await DesktopPeerFixture.CreateAsync();
        peer.StreamVersion = 13; await peer.TrackAsync(); await MarkUnsupported(peer, ct);
        var malformed = Packet(peer); malformed["version"] = 13; malformed["params"]!["change"] = new JsonObject { ["type"] = "snapshot" };
        await Emit(peer, malformed, ct);
        while (peer.Following.Reader.TryRead(out _)) { }
        peer.Clock.Now += TimeSpan.FromSeconds(64); peer.Subscriptions.RefreshSubscriptions(); await peer.Following.Reader.ReadAsync(ct);
        var fault = await Assert.ThrowsAsync<DesktopCompatibilityFault>(() => peer.Subscriptions.OwnerSettingsAsync("fixture", ct));
        Assert.Equal(14, fault.StreamVersion);
        peer.StreamVersion = 13; peer.EmitSnapshot(); await peer.BarrierAsync();
        var recovered = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        Assert.Equal(13, recovered.StreamVersion); Assert.True(recovered.IsQueueProtocolCurrent);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task AForeignPacketCannotEraseTheIssueForTheSameRediscoveredOwner()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = await DesktopPeerFixture.CreateAsync();
        peer.StreamVersion = 13; await peer.TrackAsync(); await MarkUnsupported(peer, ct);
        var foreign = Packet(peer); foreign["sourceClientId"] = "foreign-peer"; foreign["version"] = 13;
        await Emit(peer, foreign, ct);
        var fault = await Assert.ThrowsAsync<DesktopCompatibilityFault>(() => peer.Subscriptions.OwnerSettingsAsync("fixture", ct));
        Assert.Equal(14, fault.StreamVersion); Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task VerifiedOwnerReplacementClearsTheOldIssueWithoutRequiringANewSummary()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = await DesktopPeerFixture.CreateAsync();
        peer.StreamVersion = 13; await peer.TrackAsync(); await MarkUnsupported(peer, ct);
        peer.Owner = "replacement-owner";
        var owner = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        Assert.Equal("replacement-owner", owner.Owner); Assert.Equal(0, owner.StreamVersion); Assert.True(owner.IsCurrent);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task OfflineAndAReplacementConnectionDoNotReuseTheOldCompatibilityIssue()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = await DesktopPeerFixture.CreateAsync();
        peer.StreamVersion = 13; await peer.TrackAsync(); await MarkUnsupported(peer, ct);
        peer.Stream.Disconnect(); await peer.Stream.Closing.Task.WaitAsync(ct);
        var offline = await Assert.ThrowsAsync<ApiFault>(() => peer.Subscriptions.OwnerSettingsAsync("fixture", ct));
        Assert.Equal("desktop_unavailable", offline.Code); Assert.Null(offline.RequiredAction);
        peer.Clock.Now += TimeSpan.FromSeconds(31); Assert.True(await peer.Subscriptions.TryConnectAsync(ct));
        var owner = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        Assert.Equal(0, owner.StreamVersion); Assert.True(owner.IsCurrent); Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData("missing-version")]
    [InlineData("fractional-version")]
    [InlineData("nonpositive-version")]
    [InlineData("malformed-change")]
    [InlineData("foreign-owner")]
    [InlineData("untracked-thread")]
    [InlineData("wrong-host")]
    public async Task UnconfirmedOrMalformedSignalsNeverBecomeACompatibilityWarning(string kind)
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = await DesktopPeerFixture.CreateAsync();
        peer.StreamVersion = 13; await peer.TrackAsync(); peer.AutoSnapshot = false;
        var message = Packet(peer);
        switch (kind)
        {
            case "missing-version": message.Remove("version"); break;
            case "fractional-version": message["version"] = 14.5; break;
            case "nonpositive-version": message["version"] = -1; break;
            case "malformed-change": message["params"]!["change"] = new JsonObject { ["type"] = "snapshot", ["conversationState"] = new JsonArray() }; break;
            case "foreign-owner": message["sourceClientId"] = "foreign-peer"; break;
            case "untracked-thread": message["params"]!["conversationId"] = "untracked"; break;
            case "wrong-host": message["params"]!["hostId"] = "remote"; break;
        }
        await Emit(peer, message, ct);
        var failure = await Record.ExceptionAsync(() => peer.Subscriptions.OwnerSettingsAsync("fixture", ct));
        Assert.False(failure is DesktopCompatibilityFault);
        if (failure is ApiFault api) { Assert.NotEqual("desktop_incompatible", api.Code); Assert.Null(api.RequiredAction); }
        Assert.DoesNotContain(peer.Subscriptions.Observed(), thread => thread.Id == "untracked");
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task ConfirmedCompatibilityFailureNeverFallsBackToAcquiringANativeWriter()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = await DesktopPeerFixture.CreateAsync();
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(peer.Subscriptions));
        var epoch = await native.Context.IdentityAsync(ct); peer.StreamVersion = 13; await peer.TrackAsync(); await MarkUnsupported(peer, ct);
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, peer.Subscriptions); var owner = new NativeMessageOwner(reads, peer.Commands);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        var fault = await Assert.ThrowsAsync<DesktopCompatibilityFault>(() => NativeOwnerRouting.HoldFallbackAsync(native.Context, native.Observations, owner, sessions, "fixture", native.Context.Capture(epoch), native.Thread, allowSharedDesktopQueue: false, ct));
        Assert.Equal("desktop_incompatible", fault.Code);
        Assert.DoesNotContain(native.Requests, request => request.GetProperty("method").GetString() is "thread/resume" or "thread/queue/add" or "turn/start" or "turn/steer");
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task AnUnsupportedPacketBeforeFollowAdmissionCannotEstablishCompatibilityFailure()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = await DesktopPeerFixture.CreateAsync();
        peer.AutoSnapshot = false; peer.HoldDiscovery = _ => true;
        peer.Subscriptions.Track(new("fixture", "Synthetic", 0, "unknown", false, null));
        var discovery = await peer.HeldDiscoveries.Reader.ReadAsync(ct);
        await Emit(peer, Packet(peer), ct);
        peer.HoldDiscovery = null; peer.ReleaseDiscovery(discovery); await peer.Following.Reader.ReadAsync(ct);
        var owner = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        Assert.Equal(0, owner.StreamVersion); Assert.True(owner.IsCurrent);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact]
    public void KnownQueueHandlerIncompatibilityUsesTheInstalledApkRefusalStatusAndExplicitAction()
    {
        var fault = DesktopCompatibilityFault.QueueHandler();
        Assert.Equal(422, fault.Status); Assert.Equal("desktop_incompatible", fault.Code); Assert.False(fault.Retryable);
        Assert.Equal("adapt_pc_server", fault.RequiredAction); Assert.Equal("adapt_pc_server", fault.Body.RequiredAction);
        Assert.Contains("PC server changes are required for this Desktop version.", fault.Message, StringComparison.Ordinal);
        Assert.Contains("No message was queued. Your draft has been kept.", fault.Message, StringComparison.Ordinal);
    }
}
