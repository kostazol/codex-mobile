using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Starts only an owned native proxy; never owns the shared daemon.</summary>
public sealed class ProxyTransportFactory(string executable, string? codexHome = null) : IRpcTransportFactory
{
    public async Task<IRpcTransport> ConnectAsync(CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable) || executable.Any(char.IsControl))
            throw new InvalidDataException("An existing absolute Codex executable is required.");
        if (codexHome is not null && (!Path.IsPathFullyQualified(codexHome) || !Directory.Exists(codexHome) || codexHome.Any(char.IsControl))) throw new InvalidDataException("An existing absolute Codex profile is required.");
        Process? proxy = null;
        var handler = new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5),
            ConnectCallback = (_, _) =>
            {
                if (proxy is not null) throw new IOException("A proxy connection cannot be reused or redirected.");
                var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
                if (codexHome is not null) info.Environment["CODEX_HOME"] = codexHome;
                info.ArgumentList.Add("app-server"); info.ArgumentList.Add("proxy");
                proxy = Process.Start(info) ?? throw new IOException("Cannot start the native proxy.");
                // The native stderr stream may contain private paths. Drain bytes
                // directly without buffering, decoding or logging them.
                _ = DrainAsync(proxy.StandardError.BaseStream);
                return ValueTask.FromResult<Stream>(new ProxyStream(proxy));
            }
        };
        var invoker = new HttpMessageInvoker(handler);
        var socket = new ClientWebSocket();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await socket.ConnectAsync(new Uri("ws://localhost/"), invoker, timeout.Token).ConfigureAwait(false);
            return new WebSocketTransport(socket, invoker);
        }
        catch
        {
            socket.Dispose(); invoker.Dispose();
            if (proxy is not null) StopOwnedProxy(proxy);
            if (cancellationToken.IsCancellationRequested) cancellationToken.ThrowIfCancellationRequested();
            throw new ApiFault(503, "codex_unavailable", "Cannot connect to the native app-server proxy.", true);
        }
    }
    private static async Task DrainAsync(Stream error)
    { try { await error.CopyToAsync(Stream.Null).ConfigureAwait(false); } catch (Exception failure) when (failure is IOException or ObjectDisposedException) { } }
    internal static void StopOwnedProxy(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill();
            // Termination is asynchronous. Do not release this owned handle
            // or report complete cleanup while the child can still be alive.
            if (!process.WaitForExit(5000)) throw new IOException("The owned native process did not finish terminating.");
        }
        catch (InvalidOperationException) { }
        finally { process.Dispose(); }
    }

    private sealed class ProxyStream(Process process) : Stream
    {
        private readonly Stream input = process.StandardInput.BaseStream;
        private readonly Stream output = process.StandardOutput.BaseStream;
        private int disposed;
        public override bool CanRead => output.CanRead;
        public override bool CanWrite => input.CanWrite;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => output.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => input.Write(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => output.ReadAsync(buffer, cancellationToken);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => input.WriteAsync(buffer, cancellationToken);
        public override void Flush() => input.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => input.FlushAsync(cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref disposed, 1) == 0)
            {
                try { input.Dispose(); output.Dispose(); }
                finally { StopOwnedProxy(process); }
            }
            base.Dispose(disposing);
        }
    }
}

public sealed class WebSocketTransport(ClientWebSocket socket, HttpMessageInvoker owner) : IRpcTransport
{
    public async Task SendAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken) =>
        await socket.SendAsync(message, WebSocketMessageType.Text, true, cancellationToken).ConfigureAwait(false);
    public async Task<byte[]> ReceiveAsync(CancellationToken cancellationToken)
    {
        using var message = new MemoryStream(); var buffer = new byte[65536];
        while (true)
        {
            var received = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (received.MessageType == WebSocketMessageType.Close) throw new IOException("Native proxy closed.");
            if (received.MessageType != WebSocketMessageType.Text) throw new ApiFault(502, "codex_protocol_error", "Expected a native JSON text frame.");
            if (message.Length + received.Count > NativeRpc.MaximumItemPageFrameBytes) throw new ApiFault(502, "source_budget_exceeded", "Codex response exceeded the local frame budget.");
            message.Write(buffer, 0, received.Count);
            if (received.EndOfMessage) return message.ToArray();
        }
    }
    public ValueTask DisposeAsync() { socket.Abort(); socket.Dispose(); owner.Dispose(); return ValueTask.CompletedTask; }
}
