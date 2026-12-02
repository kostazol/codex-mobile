using System.Text;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

public sealed class JsonLineTransportTests
{
    private sealed class SplitStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => base.ReadAsync(buffer[..Math.Min(buffer.Length, 2)], cancellationToken);
    }

    [Fact]
    public async Task JsonLinesHandleSplitAdjacentAndCrLfFramesAndCloseOnlyOwnedStreams()
    {
        var ct = TestContext.Current.CancellationToken; var closed = 0;
        using var input = new MemoryStream(); using var output = new SplitStream(Encoding.UTF8.GetBytes("\n\r\n \t\r\n{\"one\":1}\r\n{\"two\":\"🌍\"}\n"));
        await using (var transport = new JsonLineTransport(output, input, () => { closed++; return ValueTask.CompletedTask; }))
        {
            Assert.Equal("{\"one\":1}", Encoding.UTF8.GetString(await transport.ReceiveAsync(ct)));
            Assert.Equal("{\"two\":\"🌍\"}", Encoding.UTF8.GetString(await transport.ReceiveAsync(ct)));
            await transport.SendAsync("{\"out\":1}"u8.ToArray(), ct); Assert.Equal("{\"out\":1}\n", Encoding.UTF8.GetString(input.ToArray()));
            await Assert.ThrowsAsync<IOException>(() => transport.ReceiveAsync(ct));
            await Assert.ThrowsAsync<IOException>(() => transport.SendAsync("{}\n{}"u8.ToArray(), ct));
        }
        Assert.Equal(1, closed); Assert.False(input.CanWrite); Assert.False(output.CanRead);
    }

    [Fact]
    public async Task JsonLinesRejectOversizeOrIncompleteInputInsteadOfTruncatingIt()
    {
        var ct = TestContext.Current.CancellationToken;
        using var output = new MemoryStream(new byte[NativeRpc.MaximumFrameBytes + 1]); using var input = new MemoryStream();
        await using var transport = new JsonLineTransport(output, input, () => ValueTask.CompletedTask);
        Assert.Equal("source_budget_exceeded", (await Assert.ThrowsAsync<ApiFault>(() => transport.ReceiveAsync(ct))).Code);
        await Assert.ThrowsAsync<IOException>(() => transport.SendAsync(new byte[NativeRpc.MaximumFrameBytes + 1], ct));
        using var truncated = new MemoryStream("{\"incomplete\":true}"u8.ToArray());
        await using var partial = new JsonLineTransport(truncated, new MemoryStream(), () => ValueTask.CompletedTask);
        await Assert.ThrowsAsync<IOException>(() => partial.ReceiveAsync(ct));
    }
}
