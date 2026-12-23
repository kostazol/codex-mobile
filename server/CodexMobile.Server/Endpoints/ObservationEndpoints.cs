using System.Security.Claims;
using System.Text.Json;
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
    private const int DefaultKeepaliveMs = 15_000;
    private const int FallbackProbeMs = 5_000;
    private const int MinimumProbeIntervalMs = 1_000;
    private static readonly HashSet<string> WaitQueryKeys = new(StringComparer.Ordinal)
    {
        "threadId", "catalogRevision", "historyRevision", "activityRevision", "timeoutMs"
    };
    private static readonly HashSet<string> StreamQueryKeys = new(StringComparer.Ordinal)
    {
        "threadId", "catalogRevision", "historyRevision", "activityRevision", "keepaliveMs"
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
        app.MapGet("/v1/events/wait", async (HttpContext http, CatalogQueries catalog, LazyHistoryIndex history, ActivityQuery activity, ICodexSource source, LiveEventHub liveEvents, TimeProvider clock, IHostApplicationLifetime lifetime, CancellationToken ct) =>
        {
            if (!source.Capabilities.LiveEvents) throw new ApiFault(501, "not_supported", "Live event waiting is unavailable.");
            var request = http.Request;
            var threadId = QueryValue(request, "threadId");
            var catalogRevision = QueryValue(request, "catalogRevision");
            var historyRevision = QueryValue(request, "historyRevision");
            var activityRevision = QueryValue(request, "activityRevision");
            var timeoutMs = ParseTimeoutMs(QueryValue(request, "timeoutMs"), DefaultWaitMs);
            var epoch = (string)http.Items[SourceFence.EpochKey]!;
            var deviceId = http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
            var deadline = clock.GetUtcNow().AddMilliseconds(timeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.ApplicationStopping);
            using var subscription = liveEvents.Subscribe(threadId);
            while (true)
            {
                if (lifetime.ApplicationStopping.IsCancellationRequested)
                    return TypedResults.Ok(new LiveWaitResult(false, false, false, false));
                var probeStarted = clock.GetTimestamp();
                subscription.DrainPending();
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
                    await WaitForProbeAsync(subscription, clock, probeStarted, remaining, linked.Token);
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
            ParseTimeoutMs(QueryValue(request, "timeoutMs"), DefaultWaitMs);
            return await next(context);
        }).WithSourceFence();
        app.MapGet("/v1/events/stream", async (HttpContext http, CatalogQueries catalog, LazyHistoryIndex history, ActivityQuery activity, ICodexSource source, LiveEventHub liveEvents, TimeProvider clock, IHostApplicationLifetime lifetime, CancellationToken ct) =>
        {
            if (!source.Capabilities.LiveEvents) throw new ApiFault(501, "not_supported", "Live event streaming is unavailable.");
            var request = http.Request;
            var threadId = QueryValue(request, "threadId");
            var trackedCatalog = QueryValue(request, "catalogRevision");
            var trackedHistory = QueryValue(request, "historyRevision");
            var trackedActivity = QueryValue(request, "activityRevision");
            var trackCatalog = trackedCatalog is not null || (threadId is null && trackedHistory is null && trackedActivity is null);
            var trackHistory = threadId is not null && (trackedHistory is not null || (trackedCatalog is null && trackedActivity is null));
            var trackActivity = threadId is not null && source.Capabilities.Activity && (trackedActivity is not null || (trackedCatalog is null && trackedHistory is null));
            var keepaliveMs = ParseTimeoutMs(QueryValue(request, "keepaliveMs"), DefaultKeepaliveMs);
            var epoch = (string)http.Items[SourceFence.EpochKey]!;
            var deviceId = http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.ApplicationStopping);
            using var subscription = liveEvents.Subscribe(threadId);
            var response = http.Response;
            response.Headers.ContentType = "text/event-stream; charset=utf-8";
            response.Headers.CacheControl = "no-cache, no-store";
            response.Headers["X-Accel-Buffering"] = "no";
            await response.WriteAsync(": connected\n\n", linked.Token);
            await response.Body.FlushAsync(linked.Token);
            var lastWrite = clock.GetUtcNow();
            try
            {
                while (!linked.IsCancellationRequested)
                {
                    var probeStarted = clock.GetTimestamp();
                    subscription.DrainPending();
                    var catalogChanged = false;
                    var historyChanged = false;
                    var activityChanged = false;
                    if (trackCatalog)
                    {
                        var page = await catalog.ThreadsAsync(epoch, null, new(null, false), linked.Token, "", deviceId);
                        if (trackedCatalog is null) trackedCatalog = page.Revision;
                        else if (!string.Equals(page.Revision, trackedCatalog, StringComparison.Ordinal))
                        {
                            trackedCatalog = page.Revision;
                            catalogChanged = true;
                        }
                    }
                    if (trackHistory && threadId is not null)
                    {
                        var page = await history.HistoryAsync(threadId, epoch, null, linked.Token);
                        if (trackedHistory is null) trackedHistory = page.Revision;
                        else if (!string.Equals(page.Revision, trackedHistory, StringComparison.Ordinal))
                        {
                            trackedHistory = page.Revision;
                            historyChanged = true;
                        }
                    }
                    if (trackActivity && threadId is not null)
                    {
                        var page = await activity.ReadAsync(threadId, epoch, linked.Token);
                        if (trackedActivity is null) trackedActivity = page.Revision;
                        else if (!string.Equals(page.Revision, trackedActivity, StringComparison.Ordinal))
                        {
                            trackedActivity = page.Revision;
                            activityChanged = true;
                        }
                    }
                    if (catalogChanged || historyChanged || activityChanged)
                    {
                        var payload = JsonSerializer.Serialize(new LiveWaitResult(true, catalogChanged, historyChanged, activityChanged), ApiJson.Wire);
                        await response.WriteAsync($"event: changed\ndata: {payload}\n\n", linked.Token);
                        await response.Body.FlushAsync(linked.Token);
                        lastWrite = clock.GetUtcNow();
                    }
                    var untilKeepalive = keepaliveMs - (int)(clock.GetUtcNow() - lastWrite).TotalMilliseconds;
                    if (untilKeepalive <= 0)
                    {
                        await response.WriteAsync(": keepalive\n\n", linked.Token);
                        await response.Body.FlushAsync(linked.Token);
                        lastWrite = clock.GetUtcNow();
                        untilKeepalive = keepaliveMs;
                    }
                    await WaitForProbeAsync(subscription, clock, probeStarted, untilKeepalive, linked.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (ApiFault fault) when (fault.Code == "source_changed")
            {
                if (!ct.IsCancellationRequested)
                {
                    try
                    {
                        await response.WriteAsync("event: reset\ndata: {\"reason\":\"source_changed\"}\n\n", CancellationToken.None);
                        await response.Body.FlushAsync(CancellationToken.None);
                    }
                    catch { }
                }
            }
        }).AddEndpointFilter(async (context, next) =>
        {
            var request = context.HttpContext.Request;
            if (request.Query.Any(pair => !StreamQueryKeys.Contains(pair.Key) || pair.Value.Count != 1)) throw ApiFault.InvalidRequest();
            var threadId = QueryValue(request, "threadId");
            if (threadId is not null) ActivityQuery.Validate(threadId);
            ValidateRevision(QueryValue(request, "catalogRevision"));
            ValidateRevision(QueryValue(request, "historyRevision"));
            ValidateRevision(QueryValue(request, "activityRevision"));
            ParseTimeoutMs(QueryValue(request, "keepaliveMs"), DefaultKeepaliveMs);
            return await next(context);
        }).WithSourceFence();
    }
    private static async Task WaitForProbeAsync(LiveEventSubscription subscription, TimeProvider clock, long probeStarted, int remainingMs, CancellationToken ct)
    {
        await subscription.WaitAsync(TimeSpan.FromMilliseconds(Math.Min(FallbackProbeMs, remainingMs)), clock, ct);
        // A notification arriving during a projection must not spin up another
        // round of native reads. Bursts are coalesced by the next probe.
        var delay = Math.Min(remainingMs, MinimumProbeIntervalMs - clock.GetElapsedTime(probeStarted).TotalMilliseconds);
        if (delay > 0) await Task.Delay(TimeSpan.FromMilliseconds(delay), clock, ct);
    }

    private static string? QueryValue(HttpRequest request, string key) =>
        request.Query.TryGetValue(key, out var values) ? values.Count == 1 ? values[0] : throw ApiFault.InvalidRequest() : null;
    private static void ValidateRevision(string? revision)
    {
        if (revision is null) return;
        if (revision.Length is 0 or > 128 || revision.Any(char.IsControl)) throw ApiFault.InvalidRequest();
    }
    private static int ParseTimeoutMs(string? raw, int defaultMs)
    {
        if (raw is null) return defaultMs;
        if (!int.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ms) || ms is < MinWaitMs or > MaxWaitMs)
            throw ApiFault.InvalidRequest();
        return ms;
    }
    private static IResult Conditional<T>(HttpContext http, T page, string revision)
    { var etag = "\"" + revision + "\""; http.Response.Headers.ETag = etag; return http.Request.Headers.IfNoneMatch.ToString() == etag ? TypedResults.StatusCode(304) : TypedResults.Ok(page); }
}
