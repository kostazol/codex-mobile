using System.Security.Claims;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class EditMessageEndpoints
{
    public static void MapEditMessage(this WebApplication app)
    {
        const string route = "/v1/threads/{id}/edit-message";
        app.MapGet(route, async (string id, HttpContext http, EditMessage edit, CancellationToken ct) =>
        {
            var (turnId, messageId) = Query(http);
            var result = await edit.PreviewAsync(id, turnId, messageId, (string)http.Items[SourceFence.EpochKey]!, ct);
            http.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(result);
        }).AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var (turnId, messageId) = Query(http);
            EditMessage.Validate((string)http.Request.RouteValues["id"]!, turnId, messageId);
            return await next(context);
        }).WithSourceFence();

        app.MapPost(route, async (string id, HttpContext http, EditMessage edit, CommandAdmission admission, CancellationToken ct) =>
        {
            if (http.Request.Query.Count != 0) throw ApiFault.InvalidRequest();
            var body = await RequestFields.LimitedJsonAsync(http.Request, 131072, ct);
            var request = body.Deserialize<EditMessageRequest>(ApiJson.Requests) ?? throw ApiFault.InvalidRequest();
            var authority = admission.Capture((string)http.Items[SourceFence.EpochKey]!,
                http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, http.Request.Headers.Authorization.ToString()[7..]);
            return TypedResults.Ok(await edit.ExecuteAsync(id, request, authority, ct));
        }).WithSourceFence();
    }

    private static (string TurnId, string MessageId) Query(HttpContext http)
    {
        var query = http.Request.Query;
        if (query.Count != 2 || !query.TryGetValue("turnId", out var turns) || turns.Count != 1 ||
            !query.TryGetValue("messageId", out var messages) || messages.Count != 1)
            throw ApiFault.InvalidRequest();
        return (turns[0] ?? throw ApiFault.InvalidRequest(), messages[0] ?? throw ApiFault.InvalidRequest());
    }
}
