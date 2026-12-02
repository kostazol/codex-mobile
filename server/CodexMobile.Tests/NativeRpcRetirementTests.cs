using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class RetiringRpcTransport : IRpcTransport
{
    public FixtureRpcTransport Inner { get; } = new();
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task SendAsync(ReadOnlyMemory<byte> message, CancellationToken ct) => Inner.SendAsync(message, ct);
    public Task<byte[]> ReceiveAsync(CancellationToken ct) => Inner.ReceiveAsync(ct);
    public async ValueTask DisposeAsync() { await Inner.DisposeAsync(); await Release.Task; }
}
internal sealed class RetiringRpcFactory : IRpcTransportFactory
{
    public List<RetiringRpcTransport> Connections { get; } = [];
    public Task<IRpcTransport> ConnectAsync(CancellationToken ct)
    { var transport = new RetiringRpcTransport(); Connections.Add(transport); return Task.FromResult<IRpcTransport>(transport); }
}
internal sealed class ThrowingCancellationRpc : IRpcTransportFactory, IRpcTransport
{
    public FixtureRpcTransport Inner { get; } = new();
    private CancellationTokenRegistration registration;
    private int registered;
    public int Disposals;
    public Task<IRpcTransport> ConnectAsync(CancellationToken ct) => Task.FromResult<IRpcTransport>(this);
    public Task SendAsync(ReadOnlyMemory<byte> message, CancellationToken ct) => Inner.SendAsync(message, ct);
    public Task<byte[]> ReceiveAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref registered, 1) == 0) registration = ct.Register(() => throw new IOException("Synthetic cancellation callback failure."));
        return Inner.ReceiveAsync(ct);
    }
    public async ValueTask DisposeAsync() { Interlocked.Increment(ref Disposals); await Inner.DisposeAsync(); registration.Dispose(); }
}

public sealed class NativeRpcRetirementTests
{
    [Fact(Timeout = 30000)]
    public async Task NativeShutdownOwnsBoundedRetiredReadersEvenWhenNoCurrentConnectionExists()
    {
        var ct = TestContext.Current.CancellationToken; var factory = new RetiringRpcFactory(); var clock = new RpcClock(); await using var rpc = new NativeRpc(factory, clock);
        try
        {
            for (var index = 0; index < 16; index++)
            {
                await rpc.StartAsync(ct); var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Changed() => disconnected.TrySetResult(); rpc.Disconnected += Changed;
                factory.Connections[^1].Inner.Disconnect(); await disconnected.Task.WaitAsync(ct); rpc.Disconnected -= Changed;
                clock.Advance(31000);
            }
            Assert.False(rpc.CaptureState().Available);
            Assert.Equal("source_busy", (await Assert.ThrowsAsync<ApiFault>(() => rpc.StartAsync(ct))).Code); Assert.Equal(16, factory.Connections.Count);
            var first = rpc.DisposeAsync().AsTask(); var second = rpc.DisposeAsync().AsTask(); Assert.Same(first, second); Assert.False(first.IsCompleted);
            foreach (var transport in factory.Connections) transport.Release.TrySetResult(); await Task.WhenAll(first, second);
            Assert.All(factory.Connections, transport => Assert.True(transport.Inner.Closed)); Assert.Equal("closed", rpc.Phase);
        }
        finally { foreach (var transport in factory.Connections) transport.Release.TrySetResult(); }
    }
    [Fact(Timeout = 30000)]
    public async Task NativeCancellationCallbackFailureStillDisposesTransportAndSharesTheFailureAfterDrain()
    {
        var ct = TestContext.Current.CancellationToken; var transport = new ThrowingCancellationRpc(); var rpc = new NativeRpc(transport, new RpcClock());
        try
        {
            await rpc.StartAsync(ct); var first = rpc.DisposeAsync().AsTask(); var second = rpc.DisposeAsync().AsTask(); Assert.Same(first, second);
            Assert.NotNull(await Record.ExceptionAsync(() => first)); Assert.NotNull(await Record.ExceptionAsync(() => second));
            Assert.Equal(1, transport.Disposals); Assert.True(transport.Inner.Closed); Assert.Equal("closed", rpc.Phase);
        }
        finally { await transport.Inner.DisposeAsync(); }
    }
}
