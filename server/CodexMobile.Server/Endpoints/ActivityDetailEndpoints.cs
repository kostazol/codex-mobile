using CodexMobile.Core;
using CodexMobile.Core.History;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class ActivityDetailEndpoints
{
    public static void MapActivityDetails(this WebApplication app)
    {
        app.MapGet("/v1/threads/{id}/activity/detail", async (string id, HttpContext http, ActivityDetailQuery query, CancellationToken ct) =>
        {
            var detail = await query.ReadAsync(id, Value(http.Request, "turnId"), Value(http.Request, "itemId"), (string)http.Items[SourceFence.EpochKey]!, ct);
            var etag = "\"" + detail.Revision + "\""; http.Response.Headers.ETag = etag;
            return http.Request.Headers.IfNoneMatch.ToString() == etag ? (IResult)TypedResults.StatusCode(304) : TypedResults.Ok(detail);
        }).AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (http.Request.Query.Any(pair => pair.Key is not ("turnId" or "itemId") || pair.Value.Count != 1) || http.Request.RouteValues["id"] is not string id) throw ApiFault.InvalidRequest();
            ActivityDetailQuery.Validate(id, Value(http.Request, "turnId"), Value(http.Request, "itemId")); return await next(context);
        }).WithSourceFence();
    }
    private static string Value(HttpRequest request, string key) => request.Query.TryGetValue(key, out var value) && value.Count == 1 && value[0] is { } text ? text : throw ApiFault.InvalidRequest();
}
