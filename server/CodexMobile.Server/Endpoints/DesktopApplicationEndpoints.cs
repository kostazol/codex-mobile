using System.Security.Claims;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Hosting;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

/// <summary>PC/device authority, deliberately independent of Codex source availability.</summary>
public static class DesktopApplicationEndpoints
{
    public static void MapDesktopApplication(this WebApplication app)
    {
        app.MapGet("/v1/desktop", async (HttpContext http, DesktopApplication desktop, DeviceAuthorization auth) =>
        {
            if (http.Request.Query.Count != 0) throw ApiFault.InvalidRequest();
            var authority = Capture(http, auth);
            var result = await desktop.ReadAsync(http.RequestAborted);
            authority.Verify(); return result;
        });
        app.MapPost("/v1/desktop/start", async (HttpContext http, DesktopApplication desktop, DeviceAuthorization auth) =>
        {
            if (http.Request.Query.Count != 0) throw ApiFault.InvalidRequest();
            var body = await RequestFields.LimitedJsonAsync(http.Request, 1024, http.RequestAborted);
            var input = body.Deserialize<DesktopApplicationStart>(ApiJson.Requests) ?? throw ApiFault.InvalidRequest();
            RequestFields.Operation(input.OperationId); RequestFields.Uuid(input.ExpectedHost);
            var authority = Capture(http, auth);
            auth.Rate("desktop-start:" + authority.Scope, 6);
            var result = await desktop.StartAsync(input, authority.Scope, authority.Verify, http.RequestAborted);
            authority.Verify(); return result;
        });
    }

    private static (string Scope, Action Verify) Capture(HttpContext http, DeviceAuthorization auth)
    {
        // Copy values before detaching admitted work; never retain HttpContext after cancellation.
        var device = http.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var token = http.Request.Headers.Authorization.ToString()[7..];
        var identity = auth.Identity;
        var scope = JsonSerializer.Serialize(new[] { identity.ServerId, identity.AccountEpoch, device }, ApiJson.Wire);
        void Verify()
        {
            if (auth.Authorize(token) != device || auth.Identity != identity) throw new ApiFault(401, "unauthorized", "A valid device access token is required.");
        }
        Verify(); return (scope, Verify);
    }
}
