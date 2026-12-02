using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeRpcUserInputTests
{
    [Fact(Timeout = 10000)]
    public async Task ExplicitReplyPreservesTypedIdAndOwnsOnlyThatPendingRequest()
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureRpcFactory();
        await using var rpc = new NativeRpc(factory, new RpcClock(), preserveUnhandledServerRequests: true);
        await rpc.StartAsync(ct);
        var transport = factory.Connections.Single();
        var generation = rpc.CaptureState().Generation;
        transport.Feed(Request(8));
        transport.Feed(Request("8", thread: "another-chat"));
        transport.Feed("""{"id":9,"method":"mcpServer/elicitation/request","params":{"threadId":"chat","turnId":"turn"}}""");
        await ObserveFrames(rpc, transport, ct);

        var pending = Assert.Single(rpc.PendingUserInputs(generation, "chat"));
        Assert.Equal("call_input", pending.ItemId);
        Assert.Equal(JsonValueKind.Number, pending.RequestId.ValueKind);
        Assert.Equal(JsonValueKind.String, Assert.Single(rpc.PendingUserInputs(generation, "another-chat")).RequestId.ValueKind);
        Assert.False(transport.Replies.Reader.TryRead(out _));

        var refused = await Assert.ThrowsAsync<ApiFault>(() =>
            rpc.ReplyUserInputAsync(pending, "choice", "Beta", () => throw ApiFault.SourceChanged(), ct));
        Assert.Equal("source_changed", refused.Code);
        Assert.Same(pending, Assert.Single(rpc.PendingUserInputs(generation, "chat")));

        await rpc.ReplyUserInputAsync(pending, "choice", "Beta", () => { }, ct);
        var reply = await transport.Replies.Reader.ReadAsync(ct);
        Assert.Equal(8, reply.GetProperty("id").GetInt32());
        Assert.Equal("Beta", reply.GetProperty("result").GetProperty("answers").GetProperty("choice")
            .GetProperty("answers")[0].GetString());
        Assert.False(reply.TryGetProperty("method", out _));
        Assert.Equal("question_changed", (await Assert.ThrowsAsync<ApiFault>(() =>
            rpc.ReplyUserInputAsync(pending, "choice", "Alpha", () => { }, ct))).Code);
        Assert.Empty(rpc.PendingUserInputs(generation, "chat"));
        Assert.Single(rpc.PendingUserInputs(generation, "another-chat"));
        Assert.False(transport.Replies.Reader.TryRead(out _));
    }

    [Fact(Timeout = 10000)]
    public async Task DesktopResolutionTerminalTurnAndDisconnectInvalidateExactInput()
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureRpcFactory();
        var clock = new RpcClock();
        await using var rpc = new NativeRpc(factory, clock, preserveUnhandledServerRequests: true);
        await rpc.StartAsync(ct);
        var transport = factory.Connections.Single();
        var generation = rpc.CaptureState().Generation;
        transport.Feed(Request(8));
        transport.Feed(Request(9, turn: "other-turn"));
        transport.Feed(Request(11, secret: true));
        await ObserveFrames(rpc, transport, ct);
        Assert.Equal(2, rpc.PendingUserInputs(generation, "chat").Length);
        var desktopAnswer = rpc.PendingUserInputs(generation, "chat").Single(request => request.TurnId == "turn");

        transport.Feed("""{"method":"serverRequest/resolved","params":{"threadId":"other-chat","requestId":8}}""");
        await ObserveFrames(rpc, transport, ct);
        Assert.Equal(2, rpc.PendingUserInputs(generation, "chat").Length);
        transport.Feed("""{"method":"serverRequest/resolved","params":{"threadId":"chat","requestId":8}}""");
        transport.Feed(Request(8)); // A relay must not resurrect an already resolved callback.
        await ObserveFrames(rpc, transport, ct);
        Assert.Equal("other-turn", Assert.Single(rpc.PendingUserInputs(generation, "chat")).TurnId);
        Assert.Equal("question_changed", (await Assert.ThrowsAsync<ApiFault>(() =>
            rpc.ReplyUserInputAsync(desktopAnswer, "choice", "Beta", () => { }, ct))).Code);

        transport.Feed("""{"method":"turn/completed","params":{"threadId":"chat","turn":{"id":"other-turn"}}}""");
        await ObserveFrames(rpc, transport, ct);
        Assert.Empty(rpc.PendingUserInputs(generation, "chat"));
        transport.Feed(Request(12));
        await ObserveFrames(rpc, transport, ct);
        var retired = Assert.Single(rpc.PendingUserInputs(generation, "chat"));

        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rpc.Disconnected += () => disconnected.TrySetResult();
        transport.Disconnect();
        await disconnected.Task.WaitAsync(ct);
        clock.Advance(31000);
        await rpc.StartAsync(ct);
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() =>
            rpc.ReplyUserInputAsync(retired, "choice", "Beta", () => { }, ct))).Code);
        Assert.Empty(rpc.PendingUserInputs(rpc.CaptureState().Generation, "chat"));
        Assert.All(factory.Connections, connection => Assert.False(connection.Replies.Reader.TryRead(out _)));
    }

    private static string Request(object id, string thread = "chat", string turn = "turn", bool secret = false) =>
        JsonSerializer.Serialize(new
        {
            id,
            method = "item/tool/requestUserInput",
            @params = new
            {
                threadId = thread, turnId = turn, itemId = "call_input", isBlocking = true,
                questions = new[] { new { id = "choice", isSecret = secret, question = "Choose.", options = new[] { new { label = "Beta" } } } }
            }
        });

    private static async Task ObserveFrames(NativeRpc rpc, FixtureRpcTransport transport, CancellationToken ct)
    {
        var barrier = rpc.ReadAsync("thread/list", new { }, ct);
        var request = await transport.Next("thread/list", ct);
        transport.Reply(request, new { data = Array.Empty<object>() });
        await barrier;
    }
}