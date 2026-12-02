using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.Observation;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeQueueWriterTests
{
    private static Task Invoke(DesktopOwnerCommands commands, DesktopOwnerObservation owner, string operation, Action verify, CancellationToken ct, DesktopSubscriptions subscriptions) => operation switch
    {
        "start" => commands.StartTurnAsync(owner, new JsonObject { ["input"] = new JsonArray() }, ct, () => { verify(); return true; }),
        "mcp" => commands.ReplyMcpElicitationAsync(owner, new(owner.Owner, 1, [], "waiting", true, () => true), JsonValue.Create(42)!, new JsonObject { ["action"] = "decline" }, ct, verify),
        "composer" => commands.UpdateComposerSettingsAsync(owner, new JsonObject { ["model"] = "changed", ["effort"] = "high" }, "original", "low", ct, verify),
        "settings" => commands.UpdateQueueSettingsAsync(owner, new JsonObject { ["model"] = "changed", ["effort"] = "high" }, "low", ct, verify),
        "claim" => commands.ClaimQueuedAsync(owner, "item", ct, verify),
        "set" => commands.SetQueuedAsync(owner, new JsonArray(new JsonObject { ["id"] = "item", ["context"] = new JsonObject { ["prompt"] = "Original" } }), [], ct, verify),
        "steer" => commands.SteerClaimedAsync(owner, new JsonObject { ["serverSubmission"] = new JsonObject { ["id"] = "item", ["clientUserMessageId"] = "client", ["input"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Original" }) }, ["message"] = new JsonObject { ["id"] = "item", ["context"] = new JsonObject { ["prompt"] = "Original" } } }, ct, verify),
        "stop" => StopThroughProductionOwner(commands, owner, verify, ct, subscriptions),
        _ => throw new InvalidOperationException()
    };
    [Theory(Timeout = 30000)]
    [InlineData("settings", false)] [InlineData("claim", false)] [InlineData("set", false)] [InlineData("steer", false)] [InlineData("stop", false)] [InlineData("start", false)] [InlineData("mcp", false)] [InlineData("composer", false)]
    [InlineData("settings", true)] [InlineData("claim", true)] [InlineData("set", true)] [InlineData("steer", true)] [InlineData("stop", true)] [InlineData("start", true)] [InlineData("mcp", true)] [InlineData("composer", true)]
    public async Task HostShutdownAtEveryFramedDesktopWriterIsKnownOnlyBeforeTheFirstHeader(string operation, bool partial)
    {
        var ct = TestContext.Current.CancellationToken; await using var desktop = await DesktopPeerFixture.CreateAsync(); await desktop.TrackAsync(); var owner = await desktop.Subscriptions.OwnerSettingsAsync("fixture", ct); var runtime = new CommandRuntime();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct); desktop.Stream.BlockBodyWrites = true; desktop.Stream.BodyWriteRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? blocker = null;
        if (!partial) { blocker = desktop.Client.RequestAsync(DesktopOperation.ReadModelSettings, new { conversationId = "fixture" }, "owner", ct); await desktop.Stream.BodyWriteStarted.Task.WaitAsync(ct); }
        var headers = desktop.Stream.HeaderWrites; var sending = Invoke(desktop.Commands, owner, operation, runtime.RequireOpen, cancel.Token, desktop.Subscriptions);
        try
        {
            if (partial) await desktop.Stream.BodyWriteStarted.Task.WaitAsync(ct); Assert.False(sending.IsCompleted); runtime.Close();
            if (partial) cancel.Cancel(); else { desktop.Stream.BodyWriteRelease.TrySetResult(); await blocker!; }
            var fault = await Assert.ThrowsAsync<ApiFault>(() => sending); Assert.Equal(partial ? "command_outcome_unknown" : "server_closing", fault.Code); Assert.Equal(partial ? 504 : 503, fault.Status);
            Assert.Equal(headers + (partial ? 1 : 0), desktop.Stream.HeaderWrites); Assert.False(desktop.Operations.Reader.TryRead(out _)); Assert.Equal(partial, desktop.Stream.Closed);
        }
        finally { desktop.Stream.BodyWriteRelease.TrySetResult(); }
    }
    private static async Task StopThroughProductionOwner(DesktopOwnerCommands commands, DesktopOwnerObservation owner, Action verify, CancellationToken ct, DesktopSubscriptions subscriptions)
    {
        // The read dependency is real but remains unopened: this forwarding
        // wrapper must carry the final verify to the existing framed writer.
        await using var native = new NativeSourcePeer(_ => new CatalogObservations());
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, subscriptions);
        var adapter = new NativeMessageOwner(reads, commands);
        await adapter.InterruptAsync(owner, new JsonObject { ["mode"] = "user-stop", ["expectedTurnId"] = "turn" }, verify, ct);
    }
    [Fact(Timeout = 60000)]
    public async Task AllDesktopQueueWritersRecheckLogoutAndExpiryAtTheActualQueuedFrameWithoutSendingAnyBytes()
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var operation in new[] { "settings", "claim", "set", "steer", "stop" }) foreach (var code in new[] { "device_revoked", "access_expired" })
        {
            await using var desktop = await DesktopPeerFixture.CreateAsync(); await desktop.TrackAsync(); var owner = await desktop.Subscriptions.OwnerSettingsAsync("fixture", ct);
            desktop.Stream.BlockBodyWrites = true; desktop.Stream.BodyWriteRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var blocking = desktop.Client.RequestAsync(DesktopOperation.ReadModelSettings, new { conversationId = "fixture" }, "owner", ct); await desktop.Stream.BodyWriteStarted.Task.WaitAsync(ct);
            var authorized = true; var checks = 0;
            void Verify() { checks++; if (!authorized) throw new ApiFault(401, code, "Synthetic queue authority refusal."); }
            try
            {
                var sending = Invoke(desktop.Commands, owner, operation, Verify, ct, desktop.Subscriptions); Assert.False(sending.IsCompleted); Assert.True(checks > 0);
                var headers = desktop.Stream.HeaderWrites; authorized = false; desktop.Stream.BodyWriteRelease.TrySetResult(); await blocking;
                var denied = await Assert.ThrowsAsync<ApiFault>(() => sending); Assert.Equal(401, denied.Status); Assert.Equal(code, denied.Code); Assert.True(checks >= 2);
                Assert.Equal(headers, desktop.Stream.HeaderWrites); Assert.False(desktop.Operations.Reader.TryRead(out _)); Assert.False(desktop.Stream.Closed);
            }
            finally { desktop.Stream.BodyWriteRelease.TrySetResult(); }
        }
    }
    [Fact(Timeout = 60000)]
    public async Task PartiallyWrittenDesktopQueueFramesRemainUncertainAndRetireTheirConnection()
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var operation in new[] { "settings", "claim", "set", "steer", "stop" })
        {
            await using var desktop = await DesktopPeerFixture.CreateAsync(); await desktop.TrackAsync(); var owner = await desktop.Subscriptions.OwnerSettingsAsync("fixture", ct);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct); desktop.Stream.BlockBodyWrites = true;
            var sending = Invoke(desktop.Commands, owner, operation, () => { }, cancel.Token, desktop.Subscriptions); await desktop.Stream.BodyWriteStarted.Task.WaitAsync(ct); cancel.Cancel();
            var uncertain = await Assert.ThrowsAsync<ApiFault>(() => sending); Assert.Equal(504, uncertain.Status); Assert.Equal("command_outcome_unknown", uncertain.Code);
            Assert.True(desktop.Stream.Closed); Assert.False(desktop.Operations.Reader.TryRead(out _));
        }
    }
}
