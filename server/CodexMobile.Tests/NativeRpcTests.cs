using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class RpcClock : TimeProvider
{
    private long timestamp;
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => Interlocked.Read(ref timestamp);
    public void Advance(int milliseconds) => Interlocked.Add(ref timestamp, milliseconds);
}

internal sealed class FixtureRpcTransport : IRpcTransport
{
    private readonly Channel<byte[]> incoming = Channel.CreateUnbounded<byte[]>();
    public Channel<JsonElement> Sent { get; } = Channel.CreateUnbounded<JsonElement>();
    public Channel<JsonElement> Replies { get; } = Channel.CreateUnbounded<JsonElement>();
    public ConcurrentQueue<string> Methods { get; } = new();
    public bool HandshakeAutomatically { get; set; } = true;
    public string UserAgent { get; set; } = "codex/0.166.0 fixture";
    public bool Closed { get; private set; }
    public Action<JsonElement>? OnSend { get; set; }
    public Task SendAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var document = JsonDocument.Parse(message); var request = document.RootElement.Clone();
        if (!request.TryGetProperty("method", out var methodNode)) { Replies.Writer.TryWrite(request); return Task.CompletedTask; }
        var method = methodNode.GetString()!; Methods.Enqueue(method);
        if (method == "initialize" && HandshakeAutomatically) Reply(request, new { userAgent = UserAgent });
        Sent.Writer.TryWrite(request); OnSend?.Invoke(request); return Task.CompletedTask;
    }
    public async Task<byte[]> ReceiveAsync(CancellationToken cancellationToken) => await incoming.Reader.ReadAsync(cancellationToken);
    public void Reply(JsonElement request, object result) => incoming.Writer.TryWrite(NativeJson.Serialize(new { id = request.GetProperty("id"), result }));
    public void Error(JsonElement request, int code, string message) => incoming.Writer.TryWrite(JsonSerializer.SerializeToUtf8Bytes(new { id = request.GetProperty("id"), error = new { code, message } }, ApiJson.Wire));
    public void Feed(string raw) => incoming.Writer.TryWrite(Encoding.UTF8.GetBytes(raw));
    public void Disconnect() => incoming.Writer.TryComplete(new IOException("Synthetic connection loss."));
    public async Task<JsonElement> Next(string method, CancellationToken cancellationToken)
    {
        while (true)
        {
            var sent = await Sent.Reader.ReadAsync(cancellationToken);
            if (sent.GetProperty("method").GetString() == method) return sent;
        }
    }
    public ValueTask DisposeAsync() { Closed = true; incoming.Writer.TryComplete(); return ValueTask.CompletedTask; }
}

internal sealed class FixtureRpcFactory : IRpcTransportFactory
{
    public ConcurrentQueue<FixtureRpcTransport> Connections { get; } = new();
    public Func<FixtureRpcTransport> Create { get; set; } = () => new();
    public Task<IRpcTransport> ConnectAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested(); var value = Create(); Connections.Enqueue(value); return Task.FromResult<IRpcTransport>(value);
    }
}

public sealed class NativeRpcTests
{
    [Fact]
    public async Task ConcurrentReadersWaitForTheOneAuditedHandshake()
    {
        var transport = new FixtureRpcTransport { HandshakeAutomatically = false }; var factory = new FixtureRpcFactory { Create = () => transport };
        await using var rpc = new NativeRpc(factory, new RpcClock()); var ct = TestContext.Current.CancellationToken;
        var start = rpc.StartAsync(ct); var initialize = await transport.Next("initialize", ct);
        var read = rpc.ReadAsync("thread/list", new { limit = 2 }, ct);
        Assert.Equal(new[] { "initialize" }, transport.Methods.ToArray()); Assert.False(read.IsCompleted);
        transport.Reply(initialize, new { userAgent = "codex/0.166.0 fixture" });
        await start; var request = await transport.Next("thread/list", ct); transport.Reply(request, new { data = Array.Empty<object>() }); await read;
        Assert.Single(factory.Connections); Assert.Equal(1, transport.Methods.Count(value => value == "initialize")); Assert.Equal("ready", rpc.Phase);
    }

    [Fact]
    public async Task LostCommandAcknowledgementBecomesUnknownAndIsNeverReplayed()
    {
        var factory = new FixtureRpcFactory(); var clock = new RpcClock(); await using var rpc = new NativeRpc(factory, clock); var ct = TestContext.Current.CancellationToken;
        await rpc.StartAsync(ct); var first = factory.Connections.Single();
        var send = rpc.CommandAsync(NativeCommand.StartTurn, new { threadId = "fixture" }, ct);
        await first.Next("turn/start", ct); first.Disconnect();
        Assert.Equal("command_outcome_unknown", (await Assert.ThrowsAsync<ApiFault>(() => send)).Code);
        Assert.Equal("codex_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => rpc.StartAsync(ct))).Code);
        clock.Advance(31000); await rpc.StartAsync(ct);
        Assert.Equal(2, factory.Connections.Count); Assert.True(first.Closed);
        Assert.Equal(1, factory.Connections.Sum(connection => connection.Methods.Count(value => value == "turn/start")));
    }

    [Fact]
    public async Task NativeRequestsCannotResolveCollidingClientResponses()
    {
        var factory = new FixtureRpcFactory(); await using var rpc = new NativeRpc(factory, new RpcClock()); var ct = TestContext.Current.CancellationToken;
        await rpc.StartAsync(ct); var transport = factory.Connections.Single();
        var read = rpc.ReadAsync("thread/list", new { }, ct); var request = await transport.Next("thread/list", ct);
        var native = JsonSerializer.Serialize(new { id = request.GetProperty("id"), method = "account/chatgptAuthTokens/refresh", @params = new { } }, ApiJson.Wire);
        // Fixture transport normally expects outgoing requests; the native error
        // response is accepted here without interpreting it as a client request.
        transport.Feed(native);
        await transport.Replies.Reader.ReadAsync(ct); Assert.False(read.IsCompleted);
        // A normal response still has to arrive before this read can complete.
        transport.Reply(request, new { fixture = "correct-response" });
        var result = await read; Assert.Equal("correct-response", result.GetProperty("fixture").GetString());
    }

    [Theory(Timeout = 10000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedDesktopSubscriberLeavesUnhandledRequestsPendingAndStillRefreshesAccount(bool preserveUnhandled)
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureRpcFactory();
        var clock = new AccountClock();
        var account = new FixtureAccountSource(clock);
        await using var refreshes = new NativeRefreshCache(clock);
        await using var rpc = new NativeRpc(factory, clock, localAccount: new(account, refreshes),
            preserveUnhandledServerRequests: preserveUnhandled);
        await rpc.StartAsync(ct);
        var transport = factory.Connections.Single();
        string[] methods = ["item/tool/requestUserInput", "item/commandExecution/requestApproval", "item/tool/call", "mcpServer/elicitation/request"];
        var ids = methods.Select((method, index) => "native-request-" + index).ToArray();
        for (var index = 0; index < methods.Length; index++)
            transport.Feed(JsonSerializer.Serialize(new { id = ids[index], method = methods[index], @params = new { threadId = "fixture", turnId = "current" } }, ApiJson.Wire));

        if (!preserveUnhandled)
        {
            var remaining = ids.ToHashSet(StringComparer.Ordinal);
            for (var index = 0; index < ids.Length; index++)
            {
                var refused = await transport.Replies.Reader.ReadAsync(ct);
                Assert.True(remaining.Remove(refused.GetProperty("id").GetString()!));
                Assert.Equal(-32000, refused.GetProperty("error").GetProperty("code").GetInt32());
            }
        }

        transport.Feed("""{"id":"native-refresh","method":"account/chatgptAuthTokens/refresh","params":{"previousAccountId":"current"}}""");
        var refresh = await transport.Replies.Reader.ReadAsync(ct);
        Assert.Equal("native-refresh", refresh.GetProperty("id").GetString());
        Assert.Equal(account.Value.Auth.GetProperty("authToken").GetString(), refresh.GetProperty("result").GetProperty("accessToken").GetString());
        Assert.Equal(1, account.Refreshes);

        // Give a wrongly scheduled background refusal time to reach the wire.
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await transport.Replies.Reader.ReadAsync(idle.Token));
    }

    [Fact]
    public async Task ReadAllowlistRejectsWritesBeforeStartingAnyTransport()
    {
        var factory = new FixtureRpcFactory(); await using var rpc = new NativeRpc(factory, new RpcClock());
        var failure = await Assert.ThrowsAsync<ApiFault>(() => rpc.ReadAsync("turn/start", new { }, TestContext.Current.CancellationToken));
        Assert.Equal("rpc_forbidden", failure.Code); Assert.Empty(factory.Connections);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"userAgent\":123}")]
    [InlineData("{\"userAgent\":\" \"}")]
    [InlineData("{\"userAgent\":\"fixture\"}")]
    [InlineData("{\"userAgent\":\"codex/0.167\"}")]
    [InlineData("{\"userAgent\":\"codex/0.167.1\\nfixture\"}")]
    [InlineData("{\"userAgent\":\"Codex Other/0.173.0 (Windows)\"}")]
    [InlineData("{\"userAgent\":\"Codex  Desktop/0.173.0 (Windows)\"}")]
    [InlineData("{\"userAgent\":\"Codex Desktop/0.173 (Windows)\"}")]
    [InlineData("{\"userAgent\":\"Codex Desktop/0.173.0\\t(Windows)\"}")]
    public async Task MalformedHandshakeClosesOnlyTheOwnedTransport(string initialization)
    {
        var transport = new FixtureRpcTransport { HandshakeAutomatically = false };
        var factory = new FixtureRpcFactory { Create = () => transport };
        await using var rpc = new NativeRpc(factory, new RpcClock());
        var ct = TestContext.Current.CancellationToken;
        var start = rpc.StartAsync(ct);
        transport.Reply(await transport.Next("initialize", ct), JsonSerializer.Deserialize<JsonElement>(initialization));
        var failure = await Assert.ThrowsAsync<ApiFault>(() => start);
        Assert.Equal(502, failure.Status);
        Assert.Equal("codex_protocol_error", failure.Code);
        Assert.True(transport.Closed);
        Assert.Equal(new[] { "initialize" }, transport.Methods.ToArray());
    }

    [Fact]
    public async Task DesktopAppServerDisplayNameCompletesTheObservedHandshake()
    {
        var transport = new FixtureRpcTransport { UserAgent = "Codex Desktop/0.173.0 (Windows 10.0.26200; x86_64) synthetic" };
        var factory = new FixtureRpcFactory { Create = () => transport };
        await using var rpc = new NativeRpc(factory, new RpcClock());
        var ct = TestContext.Current.CancellationToken;

        await rpc.StartAsync(ct);

        var read = rpc.ReadAsync("thread/list", null, ct);
        transport.Reply(await transport.Next("thread/list", ct), new { synthetic = true });
        Assert.True((await read).GetProperty("synthetic").GetBoolean());
        Assert.Equal("ready", rpc.Phase);
        Assert.Equal(new[] { "initialize", "initialized", "thread/list" }, transport.Methods.ToArray());
    }

    [Theory]
    [InlineData("codex/0.165.0 fixture", NativeRpcMode.Shared, "thread/list")]
    [InlineData("codex/0.166.0 fixture", NativeRpcMode.Shared, "thread/list")]
    [InlineData("codex/0.167.0 fixture", NativeRpcMode.Shared, "thread/list")]
    [InlineData("codex_cli_rs/0.167.1 (Windows 10.0.26200; x86_64)", NativeRpcMode.Shared, "thread/list")]
    [InlineData("codex/0.167.0-alpha.1 fixture", NativeRpcMode.Shared, "thread/list")]
    [InlineData("codex/0.168.0 fixture", NativeRpcMode.Shared, "thread/list")]
    [InlineData("codex/0.167.1 fixture", NativeRpcMode.ManagedAccountReader, "account/read")]
    public async Task ValidHandshakeWithUpdatedProviderAllowsARead(string userAgent, NativeRpcMode mode, string method)
    {
        var transport = new FixtureRpcTransport { UserAgent = userAgent };
        var factory = new FixtureRpcFactory { Create = () => transport };
        await using var rpc = new NativeRpc(factory, new RpcClock(), mode);
        var ct = TestContext.Current.CancellationToken;
        var read = rpc.ReadAsync(method, null, ct);
        transport.Reply(await transport.Next(method, ct), new { synthetic = true });
        Assert.True((await read).GetProperty("synthetic").GetBoolean());
        Assert.Equal("ready", rpc.Phase);
        Assert.Equal(new[] { "initialize", "initialized", method }, transport.Methods.ToArray());
    }

    [Fact]
    public async Task UpdatedPeerCanStillRejectAnUnsupportedOperation()
    {
        var transport = new FixtureRpcTransport { UserAgent = "codex/0.167.1 fixture" };
        var factory = new FixtureRpcFactory { Create = () => transport };
        await using var rpc = new NativeRpc(factory, new RpcClock());
        var ct = TestContext.Current.CancellationToken;
        var read = rpc.ReadAsync("thread/list", null, ct);
        transport.Error(await transport.Next("thread/list", ct), -32601, "private synthetic method detail");
        var failure = await Assert.ThrowsAsync<ApiFault>(() => read);
        Assert.Equal("codex_read_failed", failure.Code);
        Assert.DoesNotContain("private synthetic", failure.Message);
    }

    [Fact]
    public async Task ClosedObjectCannotReconnectOrDispatchAgain()
    {
        var factory = new FixtureRpcFactory(); var rpc = new NativeRpc(factory, new RpcClock()); await rpc.StartAsync(TestContext.Current.CancellationToken);
        await rpc.DisposeAsync();
        Assert.Equal("codex_disconnected", (await Assert.ThrowsAsync<ApiFault>(() => rpc.ReadAsync("thread/list", new { }, TestContext.Current.CancellationToken))).Code);
        Assert.Single(factory.Connections); Assert.True(factory.Connections.Single().Closed);
    }

    [Fact]
    public async Task ResponseCapacityIsBoundedAndCancellationReleasesAdmission()
    {
        var factory = new FixtureRpcFactory(); await using var rpc = new NativeRpc(factory, new RpcClock()); var ct = TestContext.Current.CancellationToken;
        await rpc.StartAsync(ct); var transport = factory.Connections.Single();
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reads = Enumerable.Range(0, 16).Select(_ => rpc.ReadAsync("thread/list", new { }, canceled.Token)).ToArray();
        for (var index = 0; index < 16; index++) await transport.Next("thread/list", ct);
        Assert.Equal("source_busy", (await Assert.ThrowsAsync<ApiFault>(() => rpc.ReadAsync("thread/list", new { }, ct))).Code);
        for (var attempt = 0; attempt < 32; ++attempt)
            Assert.Equal("source_busy", (await Assert.ThrowsAsync<ApiFault>(() => rpc.ReadAsync("account/read", new { }, ct))).Code);
        var saturated = rpc.Load;
        Assert.Equal(16, saturated.PeakOrdinary);
        Assert.Equal(33L, saturated.Counters["ordinary.rejected"]);
        Assert.Equal(32, saturated.Events.Length);
        Assert.All(saturated.Events, item =>
        {
            Assert.Equal("ordinary.rejected", item.Reason);
            Assert.Equal(16, item.Ordinary);
            Assert.Equal(0, item.Reserved);
        });
        canceled.Cancel(); foreach (var read in reads) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        Assert.Equal(0, rpc.Load.Ordinary);
        var after = rpc.ReadAsync("thread/list", new { }, ct); var request = await transport.Next("thread/list", ct); transport.Reply(request, new { data = Array.Empty<object>() }); await after;
    }

    [Fact]
    public async Task BackgroundMethodsSharePermitsAndQueuedCancellationDoesNotConsumeCapacity()
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureRpcFactory();
        await using var rpc = new NativeRpc(factory, new RpcClock());
        await rpc.StartAsync(ct);
        var transport = factory.Connections.Single();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var calls = Enumerable.Range(0, 4).Select(_ => rpc.ReadBackgroundAsync("thread/read", new { }, cancel.Token)).ToArray();
        for (var i = 0; i < calls.Length; ++i) await transport.Next("thread/read", ct);
        var queued = rpc.ReadBackgroundAsync("thread/turns/list", new { }, cancel.Token);
        Assert.False(queued.IsCompleted);
        var interactive = rpc.ReadAsync("thread/list", new { }, ct);
        var request = await transport.Next("thread/list", ct);
        var load = rpc.Load;
        Assert.Equal(1L, load.Counters["background.wait"]);
        Assert.Equal(4, load.PeakBackground);
        Assert.Equal(5, load.Ordinary);
        transport.Reply(request, new { data = Array.Empty<object>() });
        await interactive;
        cancel.Cancel();
        foreach (var call in calls.Append(queued)) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.Equal(0, rpc.Load.Background);
        Assert.Equal(0, rpc.Load.Ordinary);
    }

    [Fact]
    public async Task EmptyUnmaterializedThreadNormalizesOnlyItsExactRefusal()
    {
        var factory = new FixtureRpcFactory(); await using var rpc = new NativeRpc(factory, new RpcClock()); var ct = TestContext.Current.CancellationToken;
        await rpc.StartAsync(ct); var transport = factory.Connections.Single();
        var read = rpc.ReadAsync("thread/turns/list", new { threadId = "fixture" }, ct); var request = await transport.Next("thread/turns/list", ct);
        transport.Error(request, -32600, "thread fixture is not materialized yet; thread/turns/list is unavailable before first user message");
        Assert.Equal(0, (await read).GetProperty("data").GetArrayLength());
        var other = rpc.ReadAsync("thread/turns/list", new { threadId = "other" }, ct); var otherRequest = await transport.Next("thread/turns/list", ct);
        transport.Error(otherRequest, -32600, "thread fixture is not materialized yet; thread/turns/list is unavailable before first user message");
        Assert.Equal("codex_read_failed", (await Assert.ThrowsAsync<ApiFault>(() => other)).Code);
    }

    [Fact]
    public async Task SourceErrorsNeverExposeNativeMessages()
    {
        var factory = new FixtureRpcFactory(); await using var rpc = new NativeRpc(factory, new RpcClock()); var ct = TestContext.Current.CancellationToken;
        await rpc.StartAsync(ct); var transport = factory.Connections.Single();
        var write = rpc.CommandAsync(NativeCommand.RenameThread, new { threadId = "fixture", name = "name" }, ct);
        var request = await transport.Next("thread/name/set", ct); transport.Error(request, -32600, "private native diagnostic; already has an active writer");
        var failure = await Assert.ThrowsAsync<ApiFault>(() => write); Assert.Equal("session_in_use", failure.Code); Assert.DoesNotContain("private", failure.Message);
    }
}
