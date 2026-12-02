using CodexMobile.Core;
using CodexMobile.Core.Observation;
using CodexMobile.Core.Codex;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class ObservationEndpoints
{
    public static void MapObservations(this WebApplication app)
    {
        app.MapGet("/v1/threads/{id}/activity", async (string id, HttpContext http, ActivityQuery query, CancellationToken ct) =>
        {
            var page = await query.ReadAsync(id, (string)http.Items[SourceFence.EpochKey]!, ct); return Conditional(http, page, page.Revision);
        }).AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext; var query = http.Request.Query;
            if (query.Count != 1 || query.Any(pair => pair.Key != "view" || pair.Value.Count != 1 || pair.Value[0] != "compact")) throw ApiFault.InvalidRequest();
            ActivityQuery.Validate((string)http.Request.RouteValues["id"]!); return await next(context);
        }).WithSourceFence();
        app.MapGet("/v1/threads/{id}/questions", async (string id, HttpContext http, QuestionQuery query, ICodexSource source, CancellationToken ct) =>
        {
            if (!source.Capabilities.Questions) throw new ApiFault(501, "not_supported", "Update the PC backend to view questions.");
            var page = await query.ReadAsync(id, (string)http.Items[SourceFence.EpochKey]!, ct); return Conditional(http, page, page.Revision);
        }).AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext; if (http.Request.Query.Count != 0) throw ApiFault.InvalidRequest(); QuestionQuery.Validate((string)http.Request.RouteValues["id"]!); return await next(context);
        }).WithSourceFence();
    }
    private static IResult Conditional<T>(HttpContext http, T page, string revision)
    { var etag = "\"" + revision + "\""; http.Response.Headers.ETag = etag; return http.Request.Headers.IfNoneMatch.ToString() == etag ? TypedResults.StatusCode(304) : TypedResults.Ok(page); }
}
