using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace CodexMobile.Host;

internal sealed class BridgeLocalNotReadyException : IOException;

/// <summary>Local admin transport pinned to the current user's exact Bridge and listening child.</summary>
internal sealed class BridgeLocalAdmin : IDisposable
{
    private readonly HostSettings settings;
    private readonly Process backend;
    private readonly int session;
    private readonly string backendPath;
    private readonly string token;
    private readonly HttpClient client;

    private BridgeLocalAdmin(HostSettings settings, int pid, int maximumResponseBytes)
    {
        this.settings = settings;
        using var current = Process.GetCurrentProcess();
        session = current.SessionId;
        backendPath = Path.Combine(settings.RuntimeDirectory, "CodexMobile.Server.exe");
        backend = Process.GetProcessById(pid);
        try
        {
            _ = backend.Handle;
            RequireOwner();
            using var admin = ReadLocalFile(Path.Combine(settings.StateDirectory, "admin.json"), 4096);
            var root = admin.RootElement;
            if (root.GetProperty("pid").GetInt32() != pid || root.GetProperty("port").GetInt32() != settings.Port ||
                root.GetProperty("token").GetString() is not { Length: 64 } secret ||
                secret.Any(value => value is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
                throw new InvalidDataException("The local Bridge admin record is unavailable.");
            token = secret;
            client = new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                UseCookies = false,
                PooledConnectionLifetime = TimeSpan.Zero,
                ConnectCallback = ConnectLoopbackAsync
            }) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = maximumResponseBytes };
        }
        catch { backend.Dispose(); throw; }
    }

    public static async Task<BridgeLocalAdmin> OpenAsync(HostSettings settings, string bridgeExecutable,
        bool requireReadySource, int maximumResponseBytes, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new IOException("Local Bridge management requires Windows.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        await using var pipe = new NamedPipeClientStream(".", BridgeControlWire.PipeName(settings.StateDirectory), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
        var windows = new BridgeSupervisionClient.WindowsSupervisionPlatform();
        using var peer = windows.OpenPeer(pipe);
        var request = new BridgeControlRequest("status", Guid.NewGuid().ToString("D"));
        await BridgeControlWire.WriteAsync(pipe, request, deadline.Token).ConfigureAwait(false);
        var reply = await BridgeControlWire.ReadAsync<BridgeControlReply>(pipe, deadline.Token).ConfigureAwait(false);
        if (reply.OperationId != request.OperationId || reply.Error is not null || reply.Status is not { Schema: 1 } status ||
            status.Address != settings.Address || status.Preview != settings.Preview || status.ProfileId != settings.ProfileId ||
            !Guid.TryParseExact(status.HostInstance, "D", out _) ||
            peer.Verify(status.HostPid, bridgeExecutable, windows.CurrentSessionId) != BridgeProcessVerification.Verified)
            throw new IOException("The local Bridge owner could not be verified.");
        if (!CanUseBackend(status.Backend, requireReadySource)) throw new BridgeLocalNotReadyException();
        return new BridgeLocalAdmin(settings, status.Backend.ProcessId!.Value, maximumResponseBytes);
    }

    internal static bool CanUseBackend(BridgeSnapshot backend, bool requireReadySource) => backend.ProcessId is > 0 &&
        (backend.Phase == BridgePhase.Ready || !requireReadySource && backend.Phase == BridgePhase.WaitingForCodex);

    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri is not { IsAbsoluteUri: false } path || !IsLocalOperation(request.Method, path.OriginalString))
            throw new InvalidDataException("Unsupported Bridge admin operation.");
        RequireOwner();
        request.RequestUri = new Uri(settings.Address + path.OriginalString);
        request.Headers.Add("X-PC-Admin", token);
        var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        try { RequireOwner(); return response; }
        catch { response.Dispose(); throw; }
    }

    internal static bool IsLocalOperation(HttpMethod method, string route) =>
        method == HttpMethod.Get && route is ("/internal/readiness" or "/internal/devices") ||
        method == HttpMethod.Post && route is ("/internal/pair" or "/internal/revoke") ||
        (method == HttpMethod.Get || method == HttpMethod.Put) && route == BridgeUsageLimitPreference.Route;

    private void RequireOwner()
    {
        if (backend.HasExited || backend.SessionId != session || !SamePath(backend.MainModule?.FileName, backendPath))
            throw new IOException("The local Bridge owner changed.");
    }

    private async ValueTask<Stream> ConnectLoopbackAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        if (context.DnsEndPoint.Host != "127.0.0.1" || context.DnsEndPoint.Port != settings.Port)
            throw new IOException("The local Bridge address changed.");
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, settings.Port, ct).ConfigureAwait(false);
            if (!OwnsLoopbackConnection(backend.Id, settings.Port, ((IPEndPoint)socket.LocalEndPoint!).Port))
                throw new IOException("The local Bridge listener changed.");
            RequireOwner();
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    internal static JsonDocument ReadLocalFile(string path, int maximum)
    {
        HostSettings.RejectLinkedAncestors(Path.GetDirectoryName(path)!);
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException("Invalid Bridge file.");
        using var file = File.OpenRead(path);
        if (file.Length > maximum) throw new InvalidDataException("The Bridge file is too large.");
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return JsonDocument.Parse(bytes.AsMemory().Span.StartsWith("\ufeff"u8) ? bytes.AsMemory(3) : bytes,
            new JsonDocumentOptions { MaxDepth = 16 });
    }

    internal static bool SamePath(string? first, string second) => first is not null && Path.IsPathFullyQualified(first) &&
        string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal static bool IsExpected(Exception error) => error is IOException or InvalidDataException or InvalidOperationException or JsonException or HttpRequestException or
        UnauthorizedAccessException or ArgumentException or KeyNotFoundException or FormatException or System.ComponentModel.Win32Exception;

    private static bool OwnsLoopbackConnection(int processId, int port, int clientPort)
    {
        const int ipv4 = 2, ownerConnections = 4, rowSize = 24, established = 5, loopback = 0x0100007f;
        uint size = 0;
        if (GetExtendedTcpTable(nint.Zero, ref size, false, ipv4, ownerConnections, 0) != 122 || size is < 4 or > 4 * 1024 * 1024) return false;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, false, ipv4, ownerConnections, 0) != 0 || size < 4) return false;
            var count = Marshal.ReadInt32(buffer);
            if (count < 0 || count > (size - 4) / rowSize) return false;
            for (var offset = 4; offset < 4 + count * rowSize; offset += rowSize)
                if (Marshal.ReadInt32(buffer, offset) == established && Marshal.ReadInt32(buffer, offset + 20) == processId &&
                    Marshal.ReadInt32(buffer, offset + 4) == loopback && Marshal.ReadInt32(buffer, offset + 12) == loopback &&
                    unchecked((ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(buffer, offset + 8))) == port &&
                    unchecked((ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(buffer, offset + 16))) == clientPort)
                    return true;
            return false;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetExtendedTcpTable(nint table, ref uint size, [MarshalAs(UnmanagedType.Bool)] bool order, int family, int kind, uint reserved);

    public void Dispose() { client.Dispose(); backend.Dispose(); }
}
