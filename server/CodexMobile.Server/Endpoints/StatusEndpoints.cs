using CodexMobile.Core;
using CodexMobile.Core.Status;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class StatusEndpoints
{
    public static void MapStatus(this WebApplication app)
    {
        app.MapGet("/v1/threads/{id}/status", async (string id, HttpContext http, SessionStatusQuery query, CancellationToken ct) =>
            TypedResults.Ok(await query.ReadAsync(id, (string)http.Items[SourceFence.EpochKey]!, ct)))
            .AddEndpointFilter(async (context, next) =>
            {
                var request = context.HttpContext.Request;
                if (context.HttpContext.Request.RouteValues["id"] is not string id || id.Length is 0 or > 128 || id.Any(value => !char.IsAsciiLetterOrDigit(value) && value is not ('_' or '-')) || request.Query.Count != 0) throw ApiFault.InvalidRequest();
                return await next(context);
            })
            .WithSourceFence();
    }
}
