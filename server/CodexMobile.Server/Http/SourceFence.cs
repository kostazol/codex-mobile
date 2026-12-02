using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;

namespace CodexMobile.Server.Http;

public sealed class SourceFence(SourceBoundary source, DeviceAuthorization authorization, CommandRuntime? runtime = null) : IEndpointFilter
{
    public const string EpochKey = "Bff.SourceEpoch";
    private const string SnapshotKey = "Bff.RequestSourceSnapshot";
    internal static async Task CaptureBeforeBodyAsync(HttpContext http, SourceBoundary source, DeviceAuthorization authorization, CommandRuntime? runtime)
    {
        runtime?.RequireOpen();
        var epoch = await source.EnsureAsync(http.RequestAborted);
        Reauthorize(http, authorization);
        http.Items[EpochKey] = epoch;
        http.Items[SnapshotKey] = source.CaptureSnapshot(epoch);
    }
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        runtime?.RequireOpen();
        // Read-only routes keep their established closed-query validation
        // before touching the native source. Only mutations need early capture.
        if (HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method))
            await CaptureBeforeBodyAsync(http, source, authorization, runtime);
        if (http.Items[EpochKey] is not string epoch) throw new InvalidOperationException("Source-sensitive route has no request-entry admission.");
        var snapshot = http.Items[SnapshotKey] as SourceSnapshot;
        // Match the old onRequest/preHandler split without adding another
        // native identity read to ordinary GET/HEAD polling.
        if (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method))
            await source.RequireAsync(epoch, http.RequestAborted);
        snapshot?.RequireCurrent();
        Reauthorize(http, authorization);
        var result = await next(context);
        await source.RequireAsync(epoch, http.RequestAborted);
        snapshot?.RequireCurrent();
        Reauthorize(http, authorization);
        return result;
    }
    private static void Reauthorize(HttpContext http, DeviceAuthorization authorization)
    {
        // The authentication handler already required loopback and the PC
        // administrator credential. A phone token does not authorize this lane.
        if (http.Request.Path.StartsWithSegments("/internal")) return;
        if (!http.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.Ordinal)) return;
        authorization.Authorize(http.Request.Headers.Authorization.ToString()[7..]);
    }
}

public sealed class SourceSensitiveRequest;

public static class SourceFenceEndpoints
{
    private static readonly SourceSensitiveRequest Metadata = new();
    public static RouteHandlerBuilder WithSourceFence(this RouteHandlerBuilder endpoint) => endpoint.WithMetadata(Metadata).AddEndpointFilter<SourceFence>();
    public static RouteGroupBuilder WithSourceFence(this RouteGroupBuilder group) => group.WithMetadata(Metadata).AddEndpointFilter<SourceFence>();
}

/// <summary>Endpoint filters run after body binding; capture the original authority earlier.</summary>
public sealed class RequestSourceCapture(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http, SourceBoundary source, DeviceAuthorization authorization, CommandRuntime runtime)
    {
        if (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method)
            && http.GetEndpoint()?.Metadata.GetMetadata<SourceSensitiveRequest>() is not null)
            await SourceFence.CaptureBeforeBodyAsync(http, source, authorization, runtime);
        await next(http);
    }
}
