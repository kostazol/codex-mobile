using System.Security.Claims;
using System.Text;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.History;
using CodexMobile.Server.Http;
using Microsoft.AspNetCore.Http.Features;

namespace CodexMobile.Server.Endpoints;

public static class HistoricalMediaEndpoints
{
    private const string Route = "/v1/threads/{id}/turns/{turnId}/items/{itemId}/attachments/{attachmentId}";

    public static void MapHistoricalMedia(this WebApplication app)
    {
        Configure(app.MapGet(Route, async (HttpContext http, HistoricalAttachmentQuery query, SourceBoundary source, DeviceAuthorization auth) =>
        {
            Supported(source);
            var admission = RequestAdmission.Capture(http, source, auth);
            var content = await query.ReadAsync(Value(http, "id"), Value(http, "turnId"), Value(http, "itemId"), Value(http, "attachmentId"), (string)http.Items[SourceFence.EpochKey]!, admission.Verify, http.RequestAborted);
            http.Response.Headers.ContentDisposition = (content.MimeType.StartsWith("image/", StringComparison.Ordinal) ? "inline" : "attachment") + "; filename*=UTF-8''" + Filename(content.Name);
            return Results.Bytes(content.Data, content.MimeType);
        }));
        Configure(app.MapGet(Route + "/metadata", (HttpContext http, HistoricalAttachmentQuery query, SourceBoundary source, DeviceAuthorization auth) =>
            Download(http, query, source, auth, metadataOnly: true)));
        Configure(app.MapGet(Route + "/download", (HttpContext http, HistoricalAttachmentQuery query, SourceBoundary source, DeviceAuthorization auth) =>
            Download(http, query, source, auth, metadataOnly: false)));
    }

    private static void Configure(RouteHandlerBuilder endpoint) => endpoint.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (http.Features.Get<IHttpRequestFeature>()?.RawTarget?.Contains('?') == true || http.Request.QueryString.HasValue) throw new ApiFault(400, "invalid_request", "Attachment reads do not accept path, URL or other query parameters.");
            HistoricalAttachmentQuery.Validate(Value(http, "id"), Value(http, "turnId"), Value(http, "itemId"), Value(http, "attachmentId")); return await next(context);
        }).WithSourceFence();

    private static IResult Download(HttpContext http, HistoricalAttachmentQuery query, SourceBoundary source, DeviceAuthorization auth, bool metadataOnly)
    {
        Supported(source);
        var epoch = (string)http.Items[SourceFence.EpochKey]!;
        var admission = RequestAdmission.Capture(http, source, auth);
        var snapshot = source.CaptureSnapshot(epoch);
        var device = http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw ApiFault.InvalidRequest();
        async Task Verify()
        {
            await admission.Verify();
            snapshot?.RequireCurrent();
        }
        async Task VerifyTransfer(CancellationToken ct)
        {
            await source.RequireAsync(epoch, ct);
            snapshot?.RequireCurrent();
            if (auth.Identity.AccountEpoch + ":" + device != admission.Scope) throw ApiFault.SourceChanged();
            // The bearer admitted the HTTP request. Refresh can rotate it while
            // the same paired device still owns this stream.
            if (!auth.Devices().Any(value => value.Id == device)) throw new ApiFault(401, "device_revoked", "This device was explicitly revoked. Pair again to restore access.");
        }

        // SourceFence must complete before the result can commit response headers.
        return new DownloadResult(ct => query.UseDownloadAsync(Value(http, "id"), Value(http, "turnId"), Value(http, "itemId"), Value(http, "attachmentId"), epoch, Verify, VerifyTransfer, async (download, token) =>
        {
            token.ThrowIfCancellationRequested();
            // Use the same UTF-8 filename in metadata and the download header.
            var name = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(download.Metadata.Name));
            if (metadataOnly)
            {
                await http.Response.WriteAsJsonAsync(download.Metadata with { Name = name }, ApiJson.Wire, token);
                return;
            }
            http.Response.ContentType = "application/octet-stream";
            http.Response.ContentLength = download.Metadata.SizeBytes;
            http.Response.Headers.ContentDisposition = "attachment; filename*=UTF-8''" + Filename(name, download: true);
            await download.CopyToAsync(http.Response.Body);
        }, ct));
    }

    private sealed class DownloadResult(Func<CancellationToken, Task> execute) : IResult
    {
        public async Task ExecuteAsync(HttpContext http)
        {
            var stopping = http.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
            using var canceled = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, stopping);
            try { await execute(canceled.Token); }
            catch (OperationCanceledException) when (canceled.IsCancellationRequested) { http.Abort(); }
            catch (Exception error) when (http.Response.HasStarted && error is ApiFault or IOException) { http.Abort(); }
        }
    }

    private static void Supported(SourceBoundary source)
    {
        if (!source.Identity.Capabilities.HistoricalAttachments) throw new ApiFault(501, "not_supported", "Update the PC backend to open message attachments.");
    }

    private static string Value(HttpContext http, string field) => field == "itemId" ? RequestFields.RawRouteSegment(http, field, 7) : http.Request.RouteValues[field] as string ?? throw ApiFault.InvalidRequest();
    private static string Filename(string value, bool download = false)
    {
        // HTTP filename* is UTF-8. A source's clipped UTF-16 name can end with a
        // lone surrogate; use its well-formed replacement without changing bytes.
        var output = new StringBuilder();
        foreach (var rune in value.EnumerateRunes())
        {
            if (rune.IsAscii && (char.IsAsciiLetterOrDigit((char)rune.Value) || "-_.!~".Contains((char)rune.Value) || !download && "*()".Contains((char)rune.Value))) output.Append((char)rune.Value);
            else foreach (var octet in Encoding.UTF8.GetBytes(rune.ToString())) output.Append('%').Append(octet.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }
        return output.ToString();
    }
}
