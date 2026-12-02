using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.Observation;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class MessageWriterGate : IRpcTransportFactory, IRpcTransport
{
    public FixtureRpcTransport Inner { get; } = new();
    public bool Block { get; set; }
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<IRpcTransport> ConnectAsync(CancellationToken ct) => Task.FromResult<IRpcTransport>(this);
    public async Task SendAsync(ReadOnlyMemory<byte> message, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(message);
        if (Block && document.RootElement.GetProperty("method").GetString() == "thread/read") { Entered.TrySetResult(); await Release.Task.WaitAsync(ct); }
        await Inner.SendAsync(message, ct);
    }
    public Task<byte[]> ReceiveAsync(CancellationToken ct) => Inner.ReceiveAsync(ct);
    public ValueTask DisposeAsync() => Inner.DisposeAsync();
}

public sealed class NativeMessageWriterTests
{
    [Fact(Timeout = 30000)]
    public async Task SessionCommandRechecksAuthorityAtTheQueuedWriterWithoutSendingOrClosingTheConnection()
    {
        var ct = TestContext.Current.CancellationToken; var transport = new MessageWriterGate(); var clock = new AccountClock();
        var rpc = new NativeRpc(transport, clock); var observations = new SessionThreadObservations(rpc); await using var context = new NativeSourceContext(rpc, observations);
        transport.Inner.OnSend = request =>
        {
            var method = request.GetProperty("method").GetString();
            if (method == "account/read") transport.Inner.Reply(request, new { account = new { type = "chatgpt", id = "synthetic-user" }, workspaceRouting = new { chatgptAccountId = "workspace-one" } });
            if (method == "thread/read") transport.Inner.Reply(request, new { thread = new { id = "blocker" } });
            if (method == "turn/start") transport.Inner.Reply(request, new { turn = new { id = "accepted" } });
        };
        var epoch = await context.IdentityAsync(ct); var scope = context.Capture(epoch); transport.Block = true;
        var reading = rpc.ReadAsync("thread/read", new { threadId = "blocker" }, ct); await transport.Entered.Task.WaitAsync(ct);
        var authorized = true; var checks = 0;
        void Verify() { Interlocked.Increment(ref checks); if (!authorized) throw new ApiFault(401, "device_revoked", "Synthetic revocation at queued writer."); }
        var sending = context.CommandAsync(scope, NativeCommand.StartTurn, new { threadId = "chat" }, Verify, ct);
        Assert.False(sending.IsCompleted); Assert.Equal(0, checks); authorized = false; transport.Release.TrySetResult(); await reading;
        var error = await Assert.ThrowsAsync<ApiFault>(() => sending); Assert.Equal(401, error.Status); Assert.Equal("device_revoked", error.Code); Assert.Equal(1, checks);
        Assert.DoesNotContain("turn/start", transport.Inner.Methods); Assert.False(transport.Inner.Closed);
        authorized = true; var accepted = await context.CommandAsync(scope, NativeCommand.StartTurn, new { threadId = "chat" }, Verify, ct);
        Assert.Equal("accepted", accepted.GetProperty("turn").GetProperty("id").GetString()); Assert.Equal(1, transport.Inner.Methods.Count(method => method == "turn/start"));
    }
    [Fact(Timeout = 60000)]
    public async Task NativeMessageEngineUsesRealFramedOwnerModelConditionAndInheritsPrivateModeForRichInput()
    {
        var ct = TestContext.Current.CancellationToken; await using var desktop = await DesktopPeerFixture.CreateAsync();
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop.Subscriptions));
        native.ExtraSend = (stream, request) =>
        {
            switch (request.GetProperty("method").GetString())
            {
                case "model/list": stream.Reply(request, new { data = new[] { new { model = "model-new", supportedReasoningEfforts = new[] { new { reasoningEffort = "high" } }, defaultReasoningEffort = "high" } } }); break;
                case "plugin/installed": stream.Reply(request, new { marketplaces = Array.Empty<object>() }); break;
                default: throw new InvalidOperationException("An owned Desktop message must not dispatch a raw session command.");
            }
        };
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop.Subscriptions);
        await using var messages = new NativeMessages(native.Context, native.Observations, new NativeComposerCatalog(native.Context, native.Clock), new NativeSessionConnection(native.Context, native.Rpc, native.Observations), new NativeMessageOwner(reads, desktop.Commands));
        var epoch = await native.Context.IdentityAsync(ct); var input = new MessageRequest(Guid.NewGuid().ToString(), "Synthetic", "model-new", "high", [], []);
        var files = new[] { new ResolvedUpload(new("image", "image.png", "image/png", 10, 0), "C:\\synthetic\\image.png"), new ResolvedUpload(new("file", "document.txt", "text/plain", 10, 0), "C:\\synthetic\\document.txt") };
        var sending = messages.SendAsync("fixture", input, files, new(epoch, "synthetic", () => Task.CompletedTask, () => { }), false, ct);
        var selection = await desktop.Operations.Reader.ReadAsync(ct); Assert.Equal("thread-follower-update-thread-settings", selection["method"]!.GetValue<string>());
        var parameters = selection["params"]!.AsObject(); var settings = parameters["threadSettings"]!.AsObject(); Assert.Equal(2, settings.Count); Assert.Equal("model-new", settings["model"]!.GetValue<string>()); Assert.Equal("high", settings["effort"]!.GetValue<string>());
        Assert.Equal("model", parameters["condition"]!["ifModelEquals"]!.GetValue<string>()); Assert.Equal("low", parameters["condition"]!["ifEffortEquals"]!.GetValue<string>());
        desktop.Model = "model-new"; desktop.Effort = "high"; desktop.Stream.Reply(selection, new { applied = true });
        var delivery = await desktop.Operations.Reader.ReadAsync(ct); Assert.Equal("thread-follower-start-turn", delivery["method"]!.GetValue<string>());
        var turn = delivery["params"]!["turnStart"]!.AsObject(); Assert.True(turn["context"]!["inheritThreadSettings"]!.GetValue<bool>());
        var request = turn["request"]!.AsObject(); Assert.False(request.ContainsKey("collaborationMode")); Assert.False(request.ContainsKey("useUserMessageAdmission")); Assert.Equal(input.OperationId, request["clientUserMessageId"]!.GetValue<string>());
        var payload = request["input"]!.AsArray(); Assert.Equal(4, payload.Count); Assert.Equal("localImage", payload[1]!["type"]!.GetValue<string>()); Assert.Equal("mention", payload[3]!["type"]!.GetValue<string>());
        desktop.Stream.Reply(delivery, new { result = new { turn = new { id = "turn" } } }); Assert.Equal(CommandAction.Steer, await sending);
        Assert.DoesNotContain(native.Requests, request => request.GetProperty("method").GetString() is "thread/resume" or "thread/settings/update" or "turn/start" or "turn/steer");
    }
}
