using System.Security.Claims;
using System.Text.Json;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Goals;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class GoalEndpoints
{
    public static void MapGoals(this WebApplication app)
    {
        app.MapGet("/v1/threads/{id}/goal", async (string id, HttpContext http, GoalQuery goals, CancellationToken ct) => TypedResults.Ok(await goals.ReadAsync(id, (string)http.Items[SourceFence.EpochKey]!, ct))).WithSourceFence();
        app.MapPost("/v1/threads/{id}/goal", async (string id, HttpContext http, GoalCommands goals, CommandAdmission admission, CancellationToken ct) =>
        {
            var authority = admission.Capture((string)http.Items[SourceFence.EpochKey]!, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, http.Request.Headers.Authorization.ToString()[7..]);
            return TypedResults.Ok(await goals.ExecuteAsync(id, (JsonElement)http.Items["Bff.GoalBody"]!, authority, ct));
        }).AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext; http.Items["Bff.GoalBody"] = GoalWire.Normalize(await RequestFields.LimitedJsonAsync(http.Request, 65536, http.RequestAborted)); return await next(context);
        }).WithSourceFence();
    }
}
