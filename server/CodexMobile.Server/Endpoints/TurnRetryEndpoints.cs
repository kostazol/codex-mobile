using System.Security.Claims;
using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.History;
using CodexMobile.Contracts;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class TurnRetryEndpoints
{
    public static void MapTurnRetry(this WebApplication app)
    {
        app.MapPost("/v1/threads/{id}/retry-turn", async (string id, HttpContext http, TurnRetry retry, CommandAdmission admission, LazyHistoryIndex history, CancellationToken ct) =>
        {
            var context = admission.Capture((string)http.Items[SourceFence.EpochKey]!, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, http.Request.Headers.Authorization.ToString()[7..]);
            var turnId = (string)http.Items["Bff.RetryTurn"]!;
            var result = http.Items["Bff.ContinueAfterUsageLimit"] is true
                ? await retry.ContinueUsageLimitManuallyAsync(id, turnId, context, ct)
                : await retry.ExecuteAsync(id, turnId, context, ct, http.Items["Bff.ContinueInterrupted"] is true);
            if (result.Status == CommandState.Accepted) history.Invalidate(id);
            return TypedResults.Ok(result);
        }).AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext; var body = await RequestFields.LimitedJsonAsync(http.Request, 8192, http.RequestAborted);
            if (body.ValueKind != System.Text.Json.JsonValueKind.Object || !body.TryGetProperty("turnId", out _)) throw ApiFault.InvalidRequest();
            var turn = RequestFields.CoercedString(body.GetProperty("turnId"));
            if (body.TryGetProperty("continueInterrupted", out var continuation))
            {
                if (continuation.ValueKind is not (System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)) throw ApiFault.InvalidRequest();
                http.Items["Bff.ContinueInterrupted"] = continuation.GetBoolean();
            }
            if (body.TryGetProperty("continueAfterUsageLimit", out var usageLimit))
            {
                if (usageLimit.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                    usageLimit.GetBoolean() && http.Items["Bff.ContinueInterrupted"] is not true) throw ApiFault.InvalidRequest();
                http.Items["Bff.ContinueAfterUsageLimit"] = usageLimit.GetBoolean();
            }
            TurnRetry.Validate((string)http.Request.RouteValues["id"]!, turn); http.Items["Bff.RetryTurn"] = turn; return await next(context);
        }).WithSourceFence();
    }
}
