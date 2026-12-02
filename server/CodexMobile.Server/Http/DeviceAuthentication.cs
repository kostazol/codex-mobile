using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Authorization;
using CodexMobile.Server.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace CodexMobile.Server.Http;

public sealed class DeviceAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    DeviceAuthorization authorization, ServerLifetime lifetime) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "DeviceOrPc";
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>() is not null)
            return Task.FromResult(AuthenticateResult.NoResult());
        string id;
        if (Request.Path.StartsWithSegments("/internal"))
        {
            var address = Context.Connection.RemoteIpAddress;
            var local = Context.Connection.LocalIpAddress;
            if (address is null || !IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)
                || local is null || !IPAddress.IsLoopback(local.IsIPv4MappedToIPv6 ? local.MapToIPv4() : local)
                || Request.Headers["x-pc-admin"].Count != 1 || !Same(Request.Headers["x-pc-admin"].ToString(), lifetime.AdminToken))
                throw new ApiFault(401, "unauthorized", "PC authorization required.");
            id = "pc";
        }
        else
        {
            var header = Request.Headers.Authorization;
            id = authorization.Authorize(header.Count == 1 && header.ToString().StartsWith("Bearer ", StringComparison.Ordinal) ? header.ToString()[7..] : null);
            var upload = Request.Path.StartsWithSegments("/v1/attachment-transfers");
            authorization.Rate((upload ? "upload:" : "device:") + id, upload ? 1200 : 180);
        }
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.NameIdentifier, id)], SchemeName));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
    private static bool Same(string supplied, string expected)
    {
        if (supplied.Length != expected.Length) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), Encoding.UTF8.GetBytes(expected));
    }
    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = 401;
        await Response.WriteAsJsonAsync(new ApiError("unauthorized", "A valid device access token is required.", false), ApiJson.Wire, Context.RequestAborted);
    }
}
