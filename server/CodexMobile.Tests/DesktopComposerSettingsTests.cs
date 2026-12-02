using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using Xunit;

namespace CodexMobile.Tests;

public sealed class DesktopComposerSettingsTests
{
    private static void Settings(DesktopPeerFixture peer, string instructions = "Preserve these synthetic developer instructions.", double revision = 1)
    {
        var state = peer.Snapshot();
        state["latestCollaborationMode"] = new JsonObject
        {
            ["mode"] = "default", ["settings"] = new JsonObject
            { ["model"] = "model", ["reasoning_effort"] = "low", ["developer_instructions"] = instructions }
        };
        peer.SetSnapshot(state, revision);
    }

    [Fact(Timeout = 30000)]
    public async Task SelectedChatGetsItsFullSettingsWhenThirtyTwoBackgroundInterestsAlreadyExist()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); var ct = TestContext.Current.CancellationToken; Settings(peer);
        for (var index = 0; index < 32; index++)
        {
            peer.Subscriptions.Track(new("background-" + index, "Synthetic background", 0, "unknown", false, null));
            await peer.Changes.Reader.ReadAsync(ct);
        }
        Assert.Equal(32, peer.Subscriptions.Observed().Length);
        var owner = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        Assert.Equal("Preserve these synthetic developer instructions.", owner.Settings["collaborationModeObservation"]?["settings"]?["developer_instructions"]?.GetValue<string>());
        Assert.Equal("priority", owner.Settings["serviceTier"]?.GetValue<string>());
        Assert.Equal("turn", owner.ActiveTurnId); Assert.True(owner.IsCurrent);
        Assert.Contains(peer.Subscriptions.Observed(), thread => thread.Id == "fixture"); Assert.Equal(32, peer.Subscriptions.Observed().Length);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task FirstReadWaitsForTheActualSettingsSnapshotInsteadOfReturningIncompleteSettings()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); var ct = TestContext.Current.CancellationToken; Settings(peer); peer.AutoSnapshot = false;
        peer.Subscriptions.Track(new("fixture", "Synthetic", 0, "unknown", false, null));
        var reading = peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        await peer.Following.Reader.ReadAsync(ct);
        var refreshed = await peer.Following.Reader.ReadAsync(ct);
        Assert.Equal("fixture", refreshed["params"]!["conversationId"]!.GetValue<string>());
        Assert.True(refreshed["params"]!["following"]!.GetValue<bool>());
        await peer.BarrierAsync(); Assert.False(reading.IsCompleted);
        peer.EmitSnapshot(); var owner = await reading;
        Assert.Equal("low", owner.Settings["collaborationModeObservation"]?["settings"]?["reasoning_effort"]?.GetValue<string>());
        Assert.True(owner.IsCurrent); Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task ARevisionGapRecoversTheRealSettingsWithoutChangingTheChatMode()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); var ct = TestContext.Current.CancellationToken; Settings(peer); await peer.TrackAsync();
        Settings(peer, "Current synthetic instructions after the missing patch.", 4);
        peer.EmitPatches(JsonNode.Parse("[{\"op\":\"replace\",\"path\":[\"threadRuntimeStatus\",\"type\"],\"value\":\"active\"}]")!.AsArray(), 3, 4);
        await peer.BarrierAsync();
        var owner = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        Assert.Equal("Current synthetic instructions after the missing patch.", owner.Settings["collaborationModeObservation"]?["settings"]?["developer_instructions"]?.GetValue<string>());
        Assert.Equal("default", owner.Mode); Assert.True(owner.IsCurrent); Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task ColdSettingsRecoveryRetainsCancellationAndNeverSubmitsACommand()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); var ct = TestContext.Current.CancellationToken; Settings(peer); peer.AutoSnapshot = false;
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reading = peer.Subscriptions.OwnerSettingsAsync("fixture", canceled.Token); await peer.BarrierAsync(); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading); Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task HealthyForegroundReadsReuseTheSnapshotWithoutDownloadingHistoryAgain()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); var ct = TestContext.Current.CancellationToken; Settings(peer); await peer.TrackAsync();
        await peer.Subscriptions.OwnerSettingsAsync("fixture", ct); var follows = peer.Stream.Methods.Count(method => method == "thread-stream-following-changed");
        for (var index = 0; index < 5; index++) Assert.True((await peer.Subscriptions.OwnerSettingsAsync("fixture", ct)).IsCurrent);
        Assert.Equal(follows, peer.Stream.Methods.Count(method => method == "thread-stream-following-changed"));
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task CapacityRecoveryEvictsAColdInterestBeforeAnAlreadySelectedChat()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); var ct = TestContext.Current.CancellationToken; Settings(peer); await peer.TrackAsync();
        var first = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        for (var index = 0; index < 31; index++)
        {
            var id = "cold-" + index;
            peer.Subscriptions.Track(new(id, "Synthetic background", 0, "unknown", false, null));
            Assert.Equal(id, (await peer.Changes.Reader.ReadAsync(ct)).Thread.Id);
        }
        Assert.Equal(32, peer.Subscriptions.Observed().Length);
        var second = await peer.Subscriptions.OwnerSettingsAsync("selected-other", ct);
        Assert.True(first.IsCurrent); Assert.True(second.IsCurrent); Assert.Equal(32, peer.Subscriptions.Observed().Length);
        Assert.Contains(peer.Subscriptions.Observed(), thread => thread.Id == "fixture"); Assert.Contains(peer.Subscriptions.Observed(), thread => thread.Id == "selected-other");
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task OwnerChangeDuringSnapshotRecoveryCannotAdmitTheOldCommandScope()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); var ct = TestContext.Current.CancellationToken; Settings(peer); peer.AutoSnapshot = false;
        var reading = peer.Subscriptions.OwnerSettingsAsync("fixture", ct); await peer.Following.Reader.ReadAsync(ct);
        peer.Owner = "replacement-owner"; peer.EmitSnapshot();
        Assert.Equal("desktop_state_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => reading)).Code);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task ConcurrentColdReadsShareOneFreshSnapshotAdmission()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); var ct = TestContext.Current.CancellationToken; Settings(peer); peer.AutoSnapshot = false;
        var first = peer.Subscriptions.OwnerSettingsAsync("fixture", ct); var second = peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        await peer.Following.Reader.ReadAsync(ct); await peer.Following.Reader.ReadAsync(ct); peer.EmitSnapshot();
        var owners = await Task.WhenAll(first, second);
        Assert.All(owners, owner => { Assert.True(owner.IsCurrent); Assert.NotNull(owner.Settings["collaborationModeObservation"]); });
        Assert.Equal(2, peer.Stream.Methods.Count(method => method == "thread-stream-following-changed")); Assert.False(peer.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task ARealSnapshotWithoutCollaborationSettingsDoesNotInventADefaultMode()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); var ct = TestContext.Current.CancellationToken; await peer.TrackAsync();
        var owner = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        Assert.Null(owner.Settings["collaborationModeObservation"]); Assert.False(peer.Operations.Reader.TryRead(out _));
    }
}
