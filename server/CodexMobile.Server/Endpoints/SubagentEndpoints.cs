using CodexMobile.Core;
using CodexMobile.Core.Subagents;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class SubagentEndpoints
{
    public static void MapSubagents(this WebApplication app)
    {
        app.MapGet("/v1/threads/{id}/subagents", async (string id, HttpContext http, SubagentQuery query, CancellationToken ct) =>
        {
            var page = await query.ReadAsync(id, (string)http.Items[SourceFence.EpochKey]!, Cursor(http.Request), ct);
            var etag = "\"" + page.Revision + "\""; http.Response.Headers.ETag = etag;
            return http.Request.Headers.IfNoneMatch.ToString() == etag ? (IResult)TypedResults.StatusCode(304) : TypedResults.Ok(page);
        }).AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (http.Request.Query.Any(pair => pair.Key != "cursor" || pair.Value.Count != 1) || http.Request.RouteValues["id"] is not string id) throw ApiFault.InvalidRequest();
            SubagentQuery.Validate(id, Cursor(http.Request)); return await next(context);
        }).WithSourceFence();
    }
    private static string? Cursor(HttpRequest request) => request.Query.TryGetValue("cursor", out var value) ? value[0] : null;
}
