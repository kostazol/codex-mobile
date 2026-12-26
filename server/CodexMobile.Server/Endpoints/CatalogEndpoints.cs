using System.Security.Claims;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Catalog;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class CatalogEndpoints
{
    public static void MapCatalog(this WebApplication app)
    {
        app.MapGet("/v1/threads/lookup", async (HttpContext http, CatalogQueries queries, CancellationToken ct) =>
        {
            ValidateKeys(http.Request, "ids");
            var ids = Value(http.Request, "ids")?.Split(',') ?? [];
            var page = await queries.LookupAsync((string)http.Items[SourceFence.EpochKey]!, ids, ct);
            return Conditional(http, page, page.Revision);
        }).WithSourceFence();
        app.MapGet("/v1/projects", async (HttpContext http, CatalogQueries queries, CancellationToken ct) =>
        {
            var page = await queries.ProjectsAsync((string)http.Items[SourceFence.EpochKey]!, Value(http.Request, "cursor"), Value(http.Request, "q") ?? "", ct);
            return Conditional(http, page, page.Revision);
        }).AddEndpointFilter(async (context, next) =>
        {
            ValidateKeys(context.HttpContext.Request, "cursor", "q"); CatalogQueries.Cursor(Value(context.HttpContext.Request, "cursor"));
            CatalogQueries.Query(Value(context.HttpContext.Request, "q") ?? "");
            return await next(context);
        }).WithSourceFence();
        app.MapGet("/v1/threads", async (HttpContext http, CatalogQueries queries, CancellationToken ct) =>
        {
            var page = await queries.ThreadsAsync((string)http.Items[SourceFence.EpochKey]!, Value(http.Request, "cursor"), Filter(http.Request), ct,
                Value(http.Request, "q") ?? "", http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "");
            return Conditional(http, page, page.Revision);
        }).AddEndpointFilter(async (context, next) =>
        {
            var request = context.HttpContext.Request; ValidateKeys(request, "cursor", "projectId", "projectless", "q");
            CatalogQueries.Cursor(Value(request, "cursor")); CatalogQueries.Filter(Filter(request)); CatalogQueries.Query(Value(request, "q") ?? "");
            return await next(context);
        }).WithSourceFence();
    }
    private static ThreadFilter Filter(HttpRequest request)
    {
        var projectless = Value(request, "projectless"); if (projectless is not null && projectless != "true") throw ApiFault.InvalidRequest();
        return new(Value(request, "projectId"), projectless is not null);
    }
    private static string? Value(HttpRequest request, string key) => request.Query.TryGetValue(key, out var value) ? value.Count == 1 ? value[0] : throw ApiFault.InvalidRequest() : null;
    private static void ValidateKeys(HttpRequest request, params string[] keys)
    { if (request.Query.Any(pair => !keys.Contains(pair.Key, StringComparer.Ordinal) || pair.Value.Count != 1)) throw ApiFault.InvalidRequest(); }
    private static IResult Conditional<T>(HttpContext http, T page, string revision)
    {
        var etag = "\"" + revision + "\""; http.Response.Headers.ETag = etag;
        // SourceFence runs after the handler for both body and empty304 results.
        return http.Request.Headers.IfNoneMatch.ToString() == etag ? TypedResults.StatusCode(304) : TypedResults.Ok(page);
    }
}
