using System.Security.Claims;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Catalog;
using CodexMobile.Core.Observation;
using CodexMobile.Core.Codex;
using CodexMobile.Core.History;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class ObservationEndpoints
{
    private const int DefaultWaitMs = 15_000;
    private const int MinWaitMs = 1_000;
    private const int MaxWaitMs = 25_000;
    private const int WaitStepMs = 400;
    private static readonly HashSet<string> WaitQueryKeys = new(StringComparer.Ordinal)
    {
        "threadId", "catalogRevision", "historyRevision", "activityRevision", "timeoutMs"
    };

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
        app.MapGet("/v1/events/wait", async (HttpContext http, CatalogQueries catalog, LazyHistoryIndex history, ActivityQuery activity, ICodexSource source, TimeProvider clock, IHostApplicationLifetime lifetime, CancellationToken ct) =>
        {
            if (!source.Capabilities.LiveEvents) throw new ApiFault(501, "not_supported", "Live event waiting is unavailable.");
            var request = http.Request;
            var threadId = QueryValue(request, "threadId");
            var catalogRevision = QueryValue(request, "catalogRevision");
            var historyRevision = QueryValue(request, "historyRevision");
            var activityRevision = QueryValue(request, "activityRevision");
            var timeoutMs = ParseTimeoutMs(QueryValue(request, "timeoutMs"));
            var epoch = (string)http.Items[SourceFence.EpochKey]!;
            var deviceId = http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
            var deadline = clock.GetUtcNow().AddMilliseconds(timeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.ApplicationStopping);
            while (true)
            {
                if (lifetime.ApplicationStopping.IsCancellationRequested)
                    return TypedResults.Ok(new LiveWaitResult(false, false, false, false));
                var catalogChanged = false;
                var historyChanged = false;
                var activityChanged = false;
                if (catalogRevision is not null)
                {
                    var page = await catalog.ThreadsAsync(epoch, null, new(null, false), linked.Token, "", deviceId);
                    catalogChanged = !string.Equals(page.Revision, catalogRevision, StringComparison.Ordinal);
                }
                if (threadId is not null && historyRevision is not null)
                {
                    var page = await history.HistoryAsync(threadId, epoch, null, linked.Token);
                    historyChanged = !string.Equals(page.Revision, historyRevision, StringComparison.Ordinal);
                }
                if (threadId is not null && activityRevision is not null && source.Capabilities.Activity)
                {
                    var page = await activity.ReadAsync(threadId, epoch, linked.Token);
                    activityChanged = !string.Equals(page.Revision, activityRevision, StringComparison.Ordinal);
                }
                if (catalogChanged || historyChanged || activityChanged)
                    return TypedResults.Ok(new LiveWaitResult(true, catalogChanged, historyChanged, activityChanged));
                var remaining = (int)Math.Ceiling((deadline - clock.GetUtcNow()).TotalMilliseconds);
                if (remaining <= 0)
                    return TypedResults.Ok(new LiveWaitResult(false, false, false, false));
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(WaitStepMs, remaining)), clock, linked.Token);
                }
                catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested && !ct.IsCancellationRequested)
                {
                    return TypedResults.Ok(new LiveWaitResult(false, false, false, false));
                }
            }
        }).AddEndpointFilter(async (context, next) =>
        {
            var request = context.HttpContext.Request;
            if (request.Query.Any(pair => !WaitQueryKeys.Contains(pair.Key) || pair.Value.Count != 1)) throw ApiFault.InvalidRequest();
            var threadId = QueryValue(request, "threadId");
            if (threadId is not null) ActivityQuery.Validate(threadId);
            ValidateRevision(QueryValue(request, "catalogRevision"));
            ValidateRevision(QueryValue(request, "historyRevision"));
            ValidateRevision(QueryValue(request, "activityRevision"));
            ParseTimeoutMs(QueryValue(request, "timeoutMs"));
            return await next(context);
        }).WithSourceFence();
    }
    private static string? QueryValue(HttpRequest request, string key) =>
        request.Query.TryGetValue(key, out var values) ? values.Count == 1 ? values[0] : throw ApiFault.InvalidRequest() : null;
    private static void ValidateRevision(string? revision)
    {
        if (revision is null) return;
        if (revision.Length is 0 or > 128 || revision.Any(char.IsControl)) throw ApiFault.InvalidRequest();
    }
    private static int ParseTimeoutMs(string? raw)
    {
        if (raw is null) return DefaultWaitMs;
        if (!int.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ms) || ms is < MinWaitMs or > MaxWaitMs)
            throw ApiFault.InvalidRequest();
        return ms;
    }
    private static IResult Conditional<T>(HttpContext http, T page, string revision)
    { var etag = "\"" + revision + "\""; http.Response.Headers.ETag = etag; return http.Request.Headers.IfNoneMatch.ToString() == etag ? TypedResults.StatusCode(304) : TypedResults.Ok(page); }
}
