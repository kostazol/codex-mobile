using System.Net;
using CodexMobile.Contracts;
using CodexMobile.Server.Hosting;

namespace CodexMobile.Server.Http;

/// <summary>Keep PC controls on loopback; the optional edge-facing socket serves mobile routes only.</summary>
public sealed class MobileIngressBoundary(RequestDelegate next, ServerSettings settings)
{
    private readonly IPAddress? address = settings.MobileListener is { } listener ? MobileListenerOptions.Normalize(IPAddress.Parse(listener.Address)) : null;
    private readonly HashSet<IPAddress> peers = settings.MobileListener?.AllowedPeers.Select(peer => MobileListenerOptions.Normalize(IPAddress.Parse(peer))).ToHashSet() ?? [];

    public Task InvokeAsync(HttpContext context)
    {
        var local = context.Connection.LocalIpAddress;
        if (local is not null && IPAddress.IsLoopback(MobileListenerOptions.Normalize(local))) return next(context);

        var remote = context.Connection.RemoteIpAddress;
        if (local is null || address is null || !address.Equals(MobileListenerOptions.Normalize(local))
            || remote is null || !peers.Contains(MobileListenerOptions.Normalize(remote))
            || !(context.Request.Path.Equals("/healthz", StringComparison.OrdinalIgnoreCase)
                || context.Request.Path.StartsWithSegments("/v1", StringComparison.OrdinalIgnoreCase)))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }

        // Forwarded headers never grant PC authority or replace the actual socket peer.
        context.Request.Headers.Remove("X-PC-Admin");
        context.Request.Headers.Remove("Cookie");
        return next(context);
    }
}
