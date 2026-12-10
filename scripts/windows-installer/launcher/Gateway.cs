using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal sealed class Gateway : IAsyncDisposable
{
    private const int MaxConnections = 8;
    private const int MaxHeaderBytes = 8 * 1024;
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ProxyGracePeriod = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ProxyExitTimeout = TimeSpan.FromSeconds(3);
    private static readonly byte[] ProxyRequestLine = "GET / HTTP/1.1"u8.ToArray();

    private readonly string codexExe;
    private readonly string codexHome;
    private readonly string controlSocket;
    private readonly TcpListener listener;
    private readonly byte[] route;
    private readonly string numericHost;
    private readonly string localHost;
    private readonly CancellationTokenSource shutdown = new();
    private readonly ConcurrentDictionary<long, Task> sessions = new();
    private readonly Task acceptLoop;
    private readonly object disposeLock = new();
    private Task? disposal;
    private Func<string>? resolveProxyExecutable;
    private Exception? sessionFailure;
    private long nextSession;
    private int acceptedConnections;
    private int activeConnections;
    private int activeProxyProcesses;

    public Uri Url { get; }
    public int AcceptedConnections => Volatile.Read(ref acceptedConnections);
    public int ActiveConnections => Volatile.Read(ref activeConnections);
    public int ActiveProxyProcesses => Volatile.Read(ref activeProxyProcesses);

    private Gateway(string codexExe, string codexHome, string controlSocket, TcpListener listener)
    {
        this.codexExe = codexExe;
        this.codexHome = codexHome;
        this.controlSocket = controlSocket;
        this.listener = listener;
        var port = ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
        numericHost = "127.0.0.1:" + port;
        localHost = "localhost:" + port;
        var path = "/" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        route = Encoding.ASCII.GetBytes(path);
        Url = new Uri("ws://" + numericHost + path);
        acceptLoop = AcceptAsync();
    }

    public static Gateway Start(string codexExe, string codexHome, string controlSocket)
    {
        if (!Path.IsPathFullyQualified(codexExe) || !Path.IsPathFullyQualified(codexHome)
            || !Path.IsPathFullyQualified(controlSocket))
            throw new ArgumentException("The proxy executable, profile and control socket require absolute paths.");

        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.ExclusiveAddressUse = true;
            listener.Start(MaxConnections);
            return new Gateway(codexExe, codexHome, controlSocket, listener);
        }
        catch
        {
            listener.Stop();
            throw;
        }
    }

    public void UseProxyExecutableResolver(Func<string> resolve) => Volatile.Write(ref resolveProxyExecutable, resolve);

    private async Task AcceptAsync()
    {
        try
        {
            while (!shutdown.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(shutdown.Token).ConfigureAwait(false);
                if (Interlocked.Increment(ref activeConnections) > MaxConnections)
                {
                    Interlocked.Decrement(ref activeConnections);
                    client.Dispose();
                    continue;
                }

                var id = Interlocked.Increment(ref nextSession);
                var session = ServeAsync(client, shutdown.Token);
                sessions.TryAdd(id, session);
                _ = RemoveSessionAsync(id, session);
            }
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
        catch (SocketException) when (shutdown.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (shutdown.IsCancellationRequested) { }
    }

    private async Task RemoveSessionAsync(long id, Task session)
    {
        try { await session.ConfigureAwait(false); }
        catch (Exception error) { Interlocked.CompareExchange(ref sessionFailure, error, null); }
        finally { sessions.TryRemove(id, out _); }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken shutdownToken)
    {
        using (client)
        {
            try
            {
                if (client.Client.RemoteEndPoint is not IPEndPoint remote || !remote.Address.Equals(IPAddress.Loopback)) return;
                using var stream = client.GetStream();
                var buffer = new byte[MaxHeaderBytes];
                var used = 0;
                var headerEnd = -1;
                using (var headerTimeout = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken))
                {
                    headerTimeout.CancelAfter(HeaderTimeout);
                    while (used < buffer.Length)
                    {
                        var count = await stream.ReadAsync(buffer.AsMemory(used), headerTimeout.Token).ConfigureAwait(false);
                        if (count == 0) return;
                        var start = Math.Max(0, used - 3);
                        used += count;
                        var match = FindHeaderEnd(buffer, start, used);
                        if (match < 0) continue;
                        headerEnd = match + 4;
                        break;
                    }

                    if (headerEnd < 0)
                    {
                        await RejectAsync(stream, "431 Request Header Fields Too Large", headerTimeout.Token).ConfigureAwait(false);
                        return;
                    }

                    var error = ValidateRequest(buffer, headerEnd, out var lineEnd);
                    if (error is not null)
                    {
                        await RejectAsync(stream, error, headerTimeout.Token).ConfigureAwait(false);
                        return;
                    }

                    headerEnd = lineEnd;
                }

                shutdownToken.ThrowIfCancellationRequested();
                await ProxyAsync(client, stream, buffer.AsMemory(headerEnd, used - headerEnd), shutdownToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (InvalidDataException) { }
            catch (UnauthorizedAccessException) { }
            catch (SocketException) { }
            catch (Win32Exception) { }
            catch (ObjectDisposedException) { }
            finally { Interlocked.Decrement(ref activeConnections); }
        }
    }

    private static int FindHeaderEnd(byte[] buffer, int start, int used)
    {
        var index = buffer.AsSpan(start, used - start).IndexOf("\r\n\r\n"u8);
        return index < 0 ? -1 : start + index;
    }

    private string? ValidateRequest(byte[] buffer, int headerEnd, out int lineEnd)
    {
        lineEnd = buffer.AsSpan(0, headerEnd).IndexOf("\r\n"u8);
        if (lineEnd <= "GET  HTTP/1.1"u8.Length || !buffer.AsSpan(0, lineEnd).StartsWith("GET "u8)
            || !buffer.AsSpan(0, lineEnd).EndsWith(" HTTP/1.1"u8)) return "400 Bad Request";

        var target = buffer.AsSpan(4, lineEnd - 4 - " HTTP/1.1"u8.Length);
        if (!CryptographicOperations.FixedTimeEquals(target, route)) return "404 Not Found";

        var lines = Encoding.Latin1.GetString(buffer, lineEnd + 2, headerEnd - lineEnd - 6).Split("\r\n");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            var separator = line.IndexOf(':');
            if (separator <= 0 || !line.AsSpan(0, separator).ToString().All(IsHeaderToken)) return "400 Bad Request";
            var value = line[(separator + 1)..].Trim(' ', '\t');
            if (value.Any(character => character is < ' ' and not '\t' or '\u007f') || !headers.TryAdd(line[..separator], value))
                return "400 Bad Request";
        }

        var host = headers.GetValueOrDefault("Host");
        if ((!string.Equals(host, numericHost, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(host, localHost, StringComparison.OrdinalIgnoreCase))
            || !HasToken(headers.GetValueOrDefault("Connection"), "upgrade")
            || !HasToken(headers.GetValueOrDefault("Upgrade"), "websocket")
            || headers.GetValueOrDefault("Sec-WebSocket-Version") != "13"
            || !ValidWebSocketKey(headers.GetValueOrDefault("Sec-WebSocket-Key"))
            || headers.ContainsKey("Transfer-Encoding") || headers.ContainsKey("Content-Length")) return "400 Bad Request";

        return null;
    }

    private static bool IsHeaderToken(char value) => char.IsAsciiLetterOrDigit(value) || "!#$%&'*+-.^_`|~".Contains(value);

    private static bool HasToken(string? value, string token) => value?.Split(',').Any(part =>
        string.Equals(part.Trim(' ', '\t'), token, StringComparison.OrdinalIgnoreCase)) == true;

    private static bool ValidWebSocketKey(string? key)
    {
        if (key?.Length != 24 || !key.EndsWith("==", StringComparison.Ordinal)) return false;
        Span<byte> decoded = stackalloc byte[16];
        return Convert.TryFromBase64String(key, decoded, out var count) && count == decoded.Length
            && Convert.ToBase64String(decoded) == key;
    }

    private static Task RejectAsync(NetworkStream stream, string status, CancellationToken cancellationToken)
        => stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"), cancellationToken).AsTask();

    private async Task ProxyAsync(TcpClient client, NetworkStream stream, ReadOnlyMemory<byte> suffix, CancellationToken shutdownToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = Volatile.Read(ref resolveProxyExecutable)?.Invoke() ?? codexExe,
            WorkingDirectory = codexHome,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var key in startInfo.Environment.Keys.Where(key => key.StartsWith("CODEX_", StringComparison.OrdinalIgnoreCase)).ToArray())
            startInfo.Environment.Remove(key);
        startInfo.Environment["CODEX_HOME"] = codexHome;
        foreach (var argument in new[] { "app-server", "proxy", "--sock", controlSocket })
            startInfo.ArgumentList.Add(argument);

        using var proxy = Process.Start(startInfo);
        if (proxy is null) return;
        Interlocked.Increment(ref acceptedConnections);
        Interlocked.Increment(ref activeProxyProcesses);
        try
        {
            using var relayLifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
            Task? input = null, output = null, error = null, exited = null;
            try
            {
                input = ForwardInputAsync(stream, proxy.StandardInput.BaseStream, suffix, relayLifetime.Token);
                output = proxy.StandardOutput.BaseStream.CopyToAsync(stream, relayLifetime.Token);
                error = proxy.StandardError.BaseStream.CopyToAsync(Stream.Null, relayLifetime.Token);
                exited = proxy.WaitForExitAsync(relayLifetime.Token);
                await Task.WhenAny(input, output, exited).ConfigureAwait(false);
            }
            finally
            {
                await relayLifetime.CancelAsync().ConfigureAwait(false);
                client.Dispose();
                try { await RetireProxyAsync(proxy).ConfigureAwait(false); }
                catch (Exception cleanupError) { throw new InvalidOperationException("A gateway-owned proxy did not exit.", cleanupError); }
                try { await Task.WhenAll(new[] { input, output, error, exited }.OfType<Task>()).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
            }
        }
        finally { Interlocked.Decrement(ref activeProxyProcesses); }
    }

    private static async Task ForwardInputAsync(Stream client, Stream proxy, ReadOnlyMemory<byte> suffix, CancellationToken cancellationToken)
    {
        await proxy.WriteAsync(ProxyRequestLine, cancellationToken).ConfigureAwait(false);
        await proxy.WriteAsync(suffix, cancellationToken).ConfigureAwait(false);
        await proxy.FlushAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[8192];
        while (true)
        {
            var count = await client.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (count == 0) return;
            await proxy.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            await proxy.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task RetireProxyAsync(Process proxy)
    {
        if (proxy.HasExited) return;
        try { proxy.StandardInput.Close(); }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        try
        {
            await proxy.WaitForExitAsync().WaitAsync(ProxyGracePeriod).ConfigureAwait(false);
            return;
        }
        catch (TimeoutException) { }

        try { if (!proxy.HasExited) proxy.Kill(entireProcessTree: false); }
        catch (InvalidOperationException) when (proxy.HasExited) { }
        await proxy.WaitForExitAsync().WaitAsync(ProxyExitTimeout).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        lock (disposeLock) return new ValueTask(disposal ??= ShutDownAsync());
    }

    private async Task ShutDownAsync()
    {
        try
        {
            await shutdown.CancelAsync().ConfigureAwait(false);
            listener.Stop();
            await acceptLoop.ConfigureAwait(false);
            await Task.WhenAll(sessions.Values).ConfigureAwait(false);
            if (Volatile.Read(ref sessionFailure) is { } error) throw new InvalidOperationException("The gateway did not retire all of its sessions cleanly.", error);
        }
        finally { shutdown.Dispose(); }
    }
}
