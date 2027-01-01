using System.Security.Claims;
using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Status;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class UsageLimitContinuationEndpoints
{
    public static void MapUsageLimitContinuations(this WebApplication app)
    {
        MapSetting(app, "/v1/settings/usage-limit-continuation", paired: true);
        MapSetting(app, "/internal/settings/usage-limit-continuation", paired: false);
        var route = app.MapGroup("/v1/threads/{id}/usage-limit-continuation").WithSourceFence();
        route.MapGet("", async (string id, HttpContext http, UsageLimitContinuations continuations, CancellationToken ct) =>
        {
            if (http.Request.Query.Count != 0) throw ApiFault.InvalidRequest();
            return TypedResults.Ok(await continuations.ReadAsync(id, Epoch(http), ct));
        });
        route.MapPut("", async (string id, HttpContext http, UsageLimitContinuations continuations, CommandAdmission admission, CancellationToken ct) =>
        {
            if (http.Request.Query.Count != 0) throw ApiFault.InvalidRequest();
            var body = await RequestFields.LimitedJsonAsync(http.Request, 8192, ct);
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("turnId", out var turn) ||
                turn.ValueKind != JsonValueKind.String || body.EnumerateObject().Count() != 1)
                throw ApiFault.InvalidRequest();
            return TypedResults.Ok(await continuations.ScheduleAsync(id, turn.GetString()!, Authority(http, admission), ct));
        });
        route.MapDelete("", async (string id, HttpContext http, UsageLimitContinuations continuations, CommandAdmission admission, CancellationToken ct) =>
        {
            if (http.Request.Query.Count != 1 || !http.Request.Query.TryGetValue("turnId", out var turn) || turn.Count != 1)
                throw ApiFault.InvalidRequest();
            return TypedResults.Ok(await continuations.CancelAsync(id, turn[0]!, Authority(http, admission), ct));
        });
    }

    private static void MapSetting(WebApplication app, string path, bool paired)
    {
        app.MapGet(path, async (HttpContext http, UsageLimitAutoSettings settings, CancellationToken ct) =>
        {
            if (http.Request.Query.Count != 0) throw ApiFault.InvalidRequest();
            return TypedResults.Ok(await settings.ReadAsync(ct));
        });
        app.MapPut(path, async (HttpContext http, UsageLimitAutoSettings settings, DeviceAuthorization authorization,
            CommandRuntime runtime, CancellationToken ct) =>
        {
            if (http.Request.Query.Count != 0) throw ApiFault.InvalidRequest();
            var body = await RequestFields.LimitedJsonAsync(http.Request, 4096, ct);
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("enabled", out var enabled) ||
                enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False) || body.EnumerateObject().Count() != 1)
                throw ApiFault.InvalidRequest();
            void Verify()
            {
                runtime.RequireOpen();
                if (paired && authorization.Authorize(http.Request.Headers.Authorization.ToString()[7..]) != Device(http))
                    throw ApiFault.SourceChanged();
            }
            return TypedResults.Ok(await settings.SetAsync(enabled.GetBoolean(), Verify, ct));
        });
    }

    private static string Epoch(HttpContext http) => (string)http.Items[SourceFence.EpochKey]!;
    private static string Device(HttpContext http) => http.User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    private static CommandContext Authority(HttpContext http, CommandAdmission admission) =>
        admission.Capture(Epoch(http), Device(http), http.Request.Headers.Authorization.ToString()[7..]);
}
