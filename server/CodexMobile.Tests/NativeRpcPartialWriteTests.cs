using System.IO.Pipelines;
using System.Reflection;
using System.Text;
using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class PartialRpcLines : Stream, IRpcTransportFactory
{
    private readonly Pipe responses = new();
    private readonly MemoryStream bytes = new();
    private int lineStart;
    private bool partial;
    public string PartialToken { get; set; } = "\"method\":\"turn/start\"";
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource FailWrite { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Closing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ReleaseClose { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public long Written => bytes.Length;
    public Task<IRpcTransport> ConnectAsync(CancellationToken ct) => Task.FromResult<IRpcTransport>(new JsonLineTransport(responses.Reader.AsStream(), this, async () => { Closing.TrySetResult(); await ReleaseClose.Task; await responses.Writer.CompleteAsync(); }));
    public async Task FeedAsync(string line, CancellationToken ct) => _ = await responses.Writer.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), ct);
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
    {
        if (!partial && Encoding.UTF8.GetString(buffer.Span).Contains(PartialToken, StringComparison.Ordinal))
        {
            partial = true; bytes.Write(buffer.Span[..Math.Min(16, buffer.Length)]); Started.TrySetResult();
            await FailWrite.Task.WaitAsync(ct); throw new IOException("Synthetic partial JSONL write failure.");
        }
        bytes.Write(buffer.Span);
        if (buffer.Length != 1 || buffer.Span[0] != '\n') return;
        var captured = bytes.ToArray(); var count = captured.Length - lineStart - 1;
        try
        {
            using var document = JsonDocument.Parse(captured.AsMemory(lineStart, count)); var frame = document.RootElement;
            if (frame.TryGetProperty("id", out var id))
            {
                var result = frame.GetProperty("method").GetString() == "initialize" ? (object)new { userAgent = "codex/0.166.0 synthetic" } : new { data = Array.Empty<object>() };
                var response = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { id, result }) + "\n"); await responses.Writer.WriteAsync(response, ct);
            }
        }
        catch (JsonException) { /* Keep observing corruption instead of hiding it with an unrelated stream failure. */ }
        lineStart = captured.Length;
    }
    public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => bytes.Length;
    public override long Position { get => bytes.Position; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

public sealed class NativeRpcPartialWriteTests
{
    [Theory(Timeout = 30000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NativeJsonLineAuxiliaryWritersRetireWithoutSelfWaitingAndShareRpcShutdown(bool serverReply)
    {
        var ct = TestContext.Current.CancellationToken; var transport = new PartialRpcLines { PartialToken = serverReply ? "\"id\":\"native-refresh\"" : "\"method\":\"initialized\"" }; await using var rpc = new NativeRpc(transport, new RpcClock());
        Task? startup = null;
        try
        {
            if (serverReply)
            {
                await rpc.StartAsync(ct);
                await transport.FeedAsync("{\"id\":\"native-refresh\",\"method\":\"account/chatgptAuthTokens/refresh\",\"params\":{}}", ct);
            }
            else startup = rpc.StartAsync(ct);
            await transport.Started.Task.WaitAsync(ct); var before = transport.Written;
            var queued = rpc.ReadAsync("thread/read", new { threadId = "other" }, ct); transport.FailWrite.TrySetResult();
            await transport.Closing.Task.WaitAsync(ct);
            var first = rpc.DisposeAsync().AsTask(); var second = rpc.DisposeAsync().AsTask(); Assert.Same(first, second); Assert.False(first.IsCompleted); Assert.Equal(before, transport.Written);
            transport.ReleaseClose.TrySetResult(); await Task.WhenAll(first, second);
            await Assert.ThrowsAnyAsync<Exception>(() => queued); if (startup is not null) await Assert.ThrowsAnyAsync<Exception>(() => startup);
            Assert.Equal(before, transport.Written); Assert.Equal("closed", rpc.Phase);
        }
        finally { transport.FailWrite.TrySetResult(); transport.ReleaseClose.TrySetResult(); }
    }
    [Theory(Timeout = 30000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PartialNativeJsonLineRetiresUnderWriterAndNeverAppendsTheQueuedRequest(bool cancel)
    {
        var ct = TestContext.Current.CancellationToken; var transport = new PartialRpcLines(); await using var rpc = new NativeRpc(transport, new RpcClock());
        try
        {
            await rpc.StartAsync(ct);
            var connection = typeof(NativeRpc).GetField("current", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(rpc)!;
            var writer = (SemaphoreSlim)connection.GetType().GetProperty("Write")!.GetValue(connection)!;
            using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var first = rpc.CommandAsync(NativeCommand.StartTurn, new { threadId = "chat" }, canceled.Token); await transport.Started.Task.WaitAsync(ct); var before = transport.Written;
            var queued = rpc.ReadAsync("thread/read", new { threadId = "other" }, ct); Assert.False(queued.IsCompleted);
            if (cancel) canceled.Cancel(); else transport.FailWrite.TrySetResult();
            var transition = await Task.WhenAny(first, transport.Closing.Task).WaitAsync(ct);
            Assert.Same(transport.Closing.Task, transition); Assert.Equal(0, writer.CurrentCount); Assert.Equal(before, transport.Written); Assert.False(first.IsCompleted);
            transport.ReleaseClose.TrySetResult();
            Assert.Equal("command_outcome_unknown", (await Assert.ThrowsAsync<ApiFault>(() => first)).Code);
            Assert.Equal("codex_disconnected", (await Assert.ThrowsAsync<ApiFault>(() => queued)).Code); Assert.Equal(before, transport.Written);
            Assert.Equal("codex_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => rpc.StartAsync(ct))).Code);
        }
        finally { transport.FailWrite.TrySetResult(); transport.ReleaseClose.TrySetResult(); }
    }
}
