using System.Security.Claims;
using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Push;
using CodexMobile.Server.Hosting;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class PushEndpoints
{
    public static void MapPush(this WebApplication app)
    {
        var api = app.MapGroup("/v1/push").WithSourceFence();
        api.MapGet("", (HttpContext http, PushBridge push, CancellationToken ct) => push.StatusAsync(Device(http), ct));
        app.MapGet("/v1/push/client-config", async (HttpContext http, PushBridge push, PushClientConfiguration configuration, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(await configuration.ReadAsync(push.RelayOrigin, ct));
        }).WithSourceFence();
        api.MapPost("/register", async (HttpContext http, PushBridge push, DeviceAuthorization auth, CommandAdmission admission, CancellationToken ct) =>
        {
            var input = await Fields(http, ["token", "key"], ct); var token = input["token"]; var key = input["key"];
            if (token.Length is < 32 or > 2048 || !PushProtocol.Pattern(key, "\\A[A-Za-z0-9_-]{43}\\z")) throw ApiFault.InvalidRequest();
            RequireConfigured(push); var id = Device(http); auth.Rate("push-register:" + id, 3);
            return await push.RegisterAsync(id, token, key, Admit(http, admission), ct);
        });
        api.MapPost("/confirm", async (HttpContext http, PushBridge push, CommandAdmission admission, CancellationToken ct) =>
        {
            var input = await Fields(http, ["bindingId", "challenge"], ct);
            if (!PushProtocol.Pattern(input["bindingId"], "\\A[a-f0-9]{64}\\z") || !PushProtocol.Pattern(input["challenge"], "\\A[A-Za-z0-9_-]{43}\\z")) throw ApiFault.InvalidRequest();
            RequireConfigured(push); return await push.ConfirmAsync(Device(http), input["bindingId"], input["challenge"], Admit(http, admission), ct);
        });
        app.MapPost("/v1/push/receipt", async (HttpContext http, PushBridge push, DeviceAuthorization auth, CommandAdmission admission, CancellationToken ct) =>
        {
            var input = await RequestFields.LimitedJsonAsync(http.Request, 2048, ct);
            if (!PushProtocol.Closed(input, "bindingId", "eventId", "sealedDigest", "stage") ||
                PushProtocol.String(input, "bindingId") is not { } binding || PushProtocol.String(input, "eventId") is not { } eventId ||
                PushProtocol.String(input, "sealedDigest") is not { } sealedDigest || PushProtocol.String(input, "stage") is not { } stage)
                throw new ApiFault(400, "invalid_push_receipt", "Invalid notification receipt.");
            var id = Device(http);
            auth.Rate("push-receipt:" + id, 120);
            await push.RecordDeviceReceiptAsync(id, binding, eventId, sealedDigest, stage, Admit(http, admission), ct);
            return TypedResults.NoContent();
        }).WithSourceFence();
        api.MapPost("/disable", async (HttpContext http, PushBridge push, CommandAdmission admission, CancellationToken ct) =>
        {
            await Fields(http, [], ct); RequireConfigured(push); await push.DisableAsync(Device(http), Admit(http, admission), ct); return new { disabled = true };
        });
        api.MapPost("/test", async (HttpContext http, PushBridge push, DeviceAuthorization auth, CommandAdmission admission, CancellationToken ct) =>
        {
            await Fields(http, [], ct); RequireConfigured(push); var id = Device(http); auth.Rate("push-test:" + id, 2); return await push.TestAsync(id, Admit(http, admission), ct);
        });
    }
    private static string Device(HttpContext http) => http.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    private static void RequireConfigured(PushBridge push) { if (!push.Configured) throw new ApiFault(501, "push_unconfigured", "The notification service is not configured."); }
    private static Func<Task> Admit(HttpContext http, CommandAdmission admission)
    {
        var authority = admission.Capture((string)http.Items[SourceFence.EpochKey]!, Device(http), http.Request.Headers.Authorization.ToString()[7..]);
        return async () => { await authority.Admit(); authority.RequireDispatch(); };
    }
    private static async Task<Dictionary<string, string>> Fields(HttpContext http, string[] names, CancellationToken ct)
    {
        var body = await RequestFields.LimitedJsonAsync(http.Request, 8192, ct, allowDuplicateMembers: true);
        if (body.ValueKind == JsonValueKind.Object && !PushProtocol.Only(body, names) || body.ValueKind == JsonValueKind.Array && body.GetArrayLength() > 0) throw new ApiFault(400, "invalid_push_registration", "Unexpected notification fields.");
        if (!PushProtocol.Closed(body, names)) throw ApiFault.InvalidRequest();
        return names.ToDictionary(name => name, name => RequestFields.CoercedString(body.GetProperty(name)));
    }
}
