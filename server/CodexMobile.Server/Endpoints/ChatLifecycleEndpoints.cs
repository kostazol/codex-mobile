using System.Security.Claims;
using System.Text.Json;
using CodexMobile.Core.Commands;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class ChatLifecycleEndpoints
{
    public static void MapChatLifecycle(this WebApplication app)
    {
        app.MapPost("/v1/threads", async (HttpContext http, ChatLifecycle lifecycle, CommandAdmission admission, CancellationToken ct) =>
            TypedResults.Json(await lifecycle.CreateAsync(Body(http), Authority(http, admission), ct), statusCode: 201)).AddEndpointFilter(Normalize("create")).WithSourceFence();
        app.MapPost("/v1/threads/{id}/name", async (string id, HttpContext http, ChatLifecycle lifecycle, CommandAdmission admission, CancellationToken ct) =>
            TypedResults.Ok(await lifecycle.RenameAsync(id, Body(http), Authority(http, admission), ct))).AddEndpointFilter(Normalize("rename")).WithSourceFence();
        app.MapPost("/v1/threads/{id}/branch", async (string id, HttpContext http, ChatLifecycle lifecycle, CommandAdmission admission, CancellationToken ct) =>
            TypedResults.Json(await lifecycle.BranchAsync(id, Body(http), Authority(http, admission), ct), statusCode: 201)).AddEndpointFilter(Normalize("branch")).WithSourceFence();
    }
    private static JsonElement Body(HttpContext http) => (JsonElement)http.Items["Bff.LifecycleBody"]!;
    private static CommandContext Authority(HttpContext http, CommandAdmission admission) => admission.Capture((string)http.Items[SourceFence.EpochKey]!, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, http.Request.Headers.Authorization.ToString()[7..]);
    private static Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> Normalize(string kind) => async (context, next) =>
    {
        var http = context.HttpContext; http.Items["Bff.LifecycleBody"] = ChatLifecycleWire.Normalize(await RequestFields.LimitedJsonAsync(http.Request, 8192, http.RequestAborted), kind); return await next(context);
    };
}
