using System.Net;
using System.Net.Sockets;

namespace CodexMobile.Contracts;

/// <summary>Explicit unicast interface and immediate peers of a trusted HTTPS edge.</summary>
public sealed record MobileListenerOptions
{
    public string Address { get; init; } = "";
    public string[] AllowedPeers { get; init; } = [];

    public void Validate()
    {
        if (!Unicast(Address) || AllowedPeers is not { Length: > 0 and <= 16 }
            || AllowedPeers.Any(peer => !Unicast(peer))
            || AllowedPeers.Select(peer => Normalize(IPAddress.Parse(peer))).Distinct().Count() != AllowedPeers.Length)
            throw new InvalidDataException("Mobile ingress requires an explicit unicast address and distinct allowed peer addresses.");
    }

    public string Url(int port)
    {
        var address = Normalize(IPAddress.Parse(Address));
        return address.AddressFamily == AddressFamily.InterNetworkV6 ? $"http://[{address}]:{port}" : $"http://{address}:{port}";
    }

    public static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    private static bool Unicast(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 64 || text != text.Trim() || text.Contains('%') || !IPAddress.TryParse(text, out var parsed)) return false;
        var address = Normalize(parsed);
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)
            || address.Equals(IPAddress.Broadcast) || address.IsIPv6Multicast) return false;
        return address.AddressFamily != AddressFamily.InterNetwork || address.GetAddressBytes()[0] is > 0 and < 224;
    }
}
