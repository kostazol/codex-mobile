using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.History;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class HistoryEndpoints
{
    public static void MapHistory(this WebApplication app)
    {
        app.MapGet("/v1/threads/{id}/working-directory", async (string id, HttpContext http, ICodexSource source, CancellationToken ct) =>
        {
            if (source is not IThreadWorkingDirectorySource directories)
                throw new ApiFault(501, "not_supported", "Update the PC backend to copy the working directory.");
            return TypedResults.Ok(await directories.WorkingDirectoryAsync(id, (string)http.Items[SourceFence.EpochKey]!, ct));
        }).AddEndpointFilter(async (context, next) =>
        {
            var request = context.HttpContext.Request;
            if (request.Query.Count != 0) throw ApiFault.InvalidRequest();
            HistoryQuery.Validate(Route(context.HttpContext, "id"), null);
            return await next(context);
        }).WithSourceFence();

        app.MapGet("/v1/threads/{id}/turns", async (string id, HttpContext http, LazyHistoryIndex index, CancellationToken ct) =>
        {
            var page = await index.HistoryAsync(id, (string)http.Items[SourceFence.EpochKey]!, Value(http.Request, "cursor"), ct);
            HistoryQuery.ValidatePage(id, page); return Conditional(http, page, page.Revision);
        }).AddEndpointFilter(async (context, next) =>
        { Validate(context.HttpContext.Request, true); HistoryQuery.Validate(Route(context.HttpContext, "id"), Value(context.HttpContext.Request, "cursor")); return await next(context); }).WithSourceFence();

        app.MapGet("/v1/threads/{id}/turns/{turnId}/events", async (string id, string turnId, HttpContext http, LazyHistoryIndex index, ICodexSource source, CancellationToken ct) =>
        {
            if (!source.Capabilities.Timeline) throw new ApiFault(501, "not_supported", "Update the PC backend to view ordered turn events.");
            var page = await index.OutlineAsync(id, turnId, (string)http.Items[SourceFence.EpochKey]!, Value(http.Request, "cursor"), ct);
            Budget(page, 60, "Turn events exceeded their mobile response budget."); return Conditional(http, page, page.Revision);
        }).AddEndpointFilter(async (context, next) =>
        { var http = context.HttpContext; Validate(http.Request, true); TimelineQuery.Validate(Route(http, "id"), Route(http, "turnId"), Value(http.Request, "cursor")); return await next(context); }).WithSourceFence();

        app.MapGet("/v1/threads/{id}/turns/{turnId}/groups/{groupId}", async (string id, string turnId, string groupId, HttpContext http, LazyHistoryIndex index, ICodexSource source, CancellationToken ct) =>
        {
            if (!source.Capabilities.Timeline) throw new ApiFault(501, "not_supported", "Grouped history is unavailable.");
            var page = await index.GroupAsync(id, turnId, groupId, (string)http.Items[SourceFence.EpochKey]!, Value(http.Request, "cursor"), ct);
            Budget(page, 512, "This group exceeded its response budget."); return Conditional(http, page, page.Revision);
        }).AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext; Validate(http.Request, false); TimelineQuery.Validate(Route(http, "id"), Route(http, "turnId"), Value(http.Request, "cursor"));
            var group = Route(http, "groupId"); if (group.Length != 64 || group.Any(value => !char.IsAsciiHexDigitLower(value))) throw ApiFault.InvalidRequest(); return await next(context);
        }).WithSourceFence();
    }
    private static void Budget(TimelinePage page, int maximum, string message)
    { if (page.Events.Length > maximum || JsonSerializer.SerializeToUtf8Bytes(page, ApiJson.Wire).Length > HistoryReadLimits.ResponseBytes) throw new ApiFault(502, "source_budget_exceeded", message); }
    private static string Route(HttpContext http, string key) => http.Request.RouteValues[key] as string ?? throw ApiFault.InvalidRequest();
    private static string? Value(HttpRequest request, string key) => request.Query.TryGetValue(key, out var values) ? values.Count == 1 ? values[0] : throw ApiFault.InvalidRequest() : null;
    private static void Validate(HttpRequest request, bool desktop)
    {
        if (request.Query.Any(pair => pair.Key != "cursor" && (!desktop || pair.Key != "view") || pair.Value.Count != 1)) throw ApiFault.InvalidRequest();
        if (desktop && Value(request, "view") != "desktop") throw ApiFault.InvalidRequest();
    }
    private static IResult Conditional<T>(HttpContext http, T page, string revision)
    {
        var etag = "\"" + revision + "\""; http.Response.Headers.ETag = etag;
        return http.Request.Headers.IfNoneMatch.ToString() == etag ? TypedResults.StatusCode(304) : TypedResults.Ok(page);
    }
}
