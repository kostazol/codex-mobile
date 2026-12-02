using System.Net;
using System.Security.Cryptography;
using CodexMobile.Infrastructure.Push;

namespace CodexMobile.Server.Hosting;

/// <summary>Only an authenticated local TLS proxy can supply a public client IP.</summary>
internal sealed class RelayIngress(string? keyFile) : IDisposable
{
    private readonly object gate = new();
    private byte[]? key;
    private bool closed;
    internal async Task InitializeAsync(CancellationToken ct)
    {
        if (keyFile is not null) key = await RelayIngressKey.ReadAsync(keyFile, ct).ConfigureAwait(false);
    }
    internal string? Peer(HttpContext http)
    {
        lock (gate)
        {
            if (closed) return null;
            var peer = http.Connection.RemoteIpAddress;
            if (keyFile is null) return peer?.ToString();
            if (key is null || peer is null || !IPAddress.IsLoopback(peer)) return null;
            var credential = http.Request.Headers["X-Codex-Relay-Key"];
            var address = http.Request.Headers["X-Codex-Relay-IP"];
            if (credential.Count != 1 || address.Count != 1 || credential[0] is not { Length: 64 } token
                || token.Any(c => c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))) return null;
            if (!CryptographicOperations.FixedTimeEquals(key, Convert.FromHexString(token))) return null;
            var original = address[0];
            if (!IPAddress.TryParse(original, out var parsed) || parsed.ToString() != original
                || parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && parsed.ScopeId != 0) return null;
            return parsed.IsIPv4MappedToIPv6 ? parsed.MapToIPv4().ToString() : parsed.ToString();
        }
    }
    public void Dispose()
    {
        lock (gate) { closed = true; if (key is not null) CryptographicOperations.ZeroMemory(key); key = null; }
    }
}
