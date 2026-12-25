using System.Security.Claims;
using System.Security.Cryptography;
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
    private enum DownloadMode { Metadata, Transfer, IssueTicket, SystemTransfer }

    public static void MapHistoricalMedia(this WebApplication app)
    {
        var tickets = new DownloadTickets(app.Services.GetRequiredService<TimeProvider>());
        Configure(app.MapGet(Route, async (HttpContext http, HistoricalAttachmentQuery query, SourceBoundary source, DeviceAuthorization auth) =>
        {
            Supported(source);
            var admission = RequestAdmission.Capture(http, source, auth);
            var content = await query.ReadAsync(Value(http, "id"), Value(http, "turnId"), Value(http, "itemId"), Value(http, "attachmentId"), (string)http.Items[SourceFence.EpochKey]!, admission.Verify, http.RequestAborted);
            http.Response.Headers.ContentDisposition = (content.MimeType.StartsWith("image/", StringComparison.Ordinal) ? "inline" : "attachment") + "; filename*=UTF-8''" + Filename(content.Name);
            return Results.Bytes(content.Data, content.MimeType);
        }));
        Configure(app.MapGet(Route + "/metadata", (HttpContext http, HistoricalAttachmentQuery query, SourceBoundary source, DeviceAuthorization auth) =>
            Download(http, query, source, auth, tickets, DownloadMode.Metadata)));
        Configure(app.MapGet(Route + "/download", (HttpContext http, HistoricalAttachmentQuery query, SourceBoundary source, DeviceAuthorization auth) =>
            Download(http, query, source, auth, tickets, DownloadMode.Transfer)));
        Configure(app.MapGet(Route + "/download-ticket", (HttpContext http, HistoricalAttachmentQuery query, SourceBoundary source, DeviceAuthorization auth) =>
            Download(http, query, source, auth, tickets, DownloadMode.IssueTicket)));
        // Android's DownloadManager may replay request headers across redirects.
        // Only a scoped credential can enter this route, never a device bearer.
        Configure(app.MapGet(Route + "/system-download", (HttpContext http, HistoricalAttachmentQuery query, SourceBoundary source, DeviceAuthorization auth) =>
            Download(http, query, source, auth, tickets, DownloadMode.SystemTransfer)).AllowAnonymous(), http =>
        {
            var auth = http.RequestServices.GetRequiredService<DeviceAuthorization>();
            var ticket = tickets.Require(http, Target.From(http), auth);
            auth.Rate("device:" + ticket.Device, 180);
        });
    }

    private static void Configure(RouteHandlerBuilder endpoint, Action<HttpContext>? admit = null) => endpoint.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (http.Features.Get<IHttpRequestFeature>()?.RawTarget?.Contains('?') == true || http.Request.QueryString.HasValue) throw new ApiFault(400, "invalid_request", "Attachment reads do not accept path, URL or other query parameters.");
        HistoricalAttachmentQuery.Validate(Value(http, "id"), Value(http, "turnId"), Value(http, "itemId"), Value(http, "attachmentId"));
        admit?.Invoke(http);
        return await next(context);
        }).WithSourceFence();

    private static IResult Download(HttpContext http, HistoricalAttachmentQuery query, SourceBoundary source, DeviceAuthorization auth, DownloadTickets tickets, DownloadMode mode)
    {
        Supported(source);
        var epoch = (string)http.Items[SourceFence.EpochKey]!;
        var target = Target.From(http);
        var grant = mode == DownloadMode.SystemTransfer ? tickets.Require(http, target, auth, epoch) : null;
        var device = grant?.Device ?? http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw ApiFault.InvalidRequest();
        var scope = auth.Identity.AccountEpoch + ":" + device;
        var verifyDevice = grant is null ? RequestAdmission.Capture(http, source, auth).Verify : VerifyTicket;
        var snapshot = source.CaptureSnapshot(epoch);
        async Task VerifyTicket()
        {
            await source.RequireAsync(epoch, http.RequestAborted);
            tickets.Require(http, target, auth, epoch);
        }
        async Task Verify()
        {
            await verifyDevice();
            snapshot?.RequireCurrent();
        }
        async Task VerifyTransfer(CancellationToken ct)
        {
            await source.RequireAsync(epoch, ct);
            snapshot?.RequireCurrent();
            grant?.Snapshot?.RequireCurrent();
            if (auth.Identity.AccountEpoch + ":" + device != scope) throw ApiFault.SourceChanged();
            // The credential admitted the HTTP request. Refresh can rotate access while
            // the same paired device still owns this stream.
            if (!auth.Devices().Any(value => value.Id == device)) throw new ApiFault(401, "device_revoked", "This device was explicitly revoked. Pair again to restore access.");
        }

        // SourceFence must complete before the result can commit response headers.
        if (mode == DownloadMode.IssueTicket)
            return new DownloadResult(ct => query.InspectDownloadAsync(target.Thread, target.Turn, target.Item, target.Attachment, epoch, Verify, VerifyTransfer, async (details, token) =>
            {
                token.ThrowIfCancellationRequested();
                var metadata = Normalize(details);
                var ticket = tickets.Issue(target, metadata, device, auth.Identity.AccountEpoch, epoch, snapshot);
                await http.Response.WriteAsJsonAsync(new { metadata.Name, metadata.SizeBytes, Ticket = ticket }, ApiJson.Wire, token);
            }, ct));

        async Task Transfer(AttachmentDownload download, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var metadata = Normalize(download.Metadata);
            if (mode == DownloadMode.Metadata)
            {
                await http.Response.WriteAsJsonAsync(metadata, ApiJson.Wire, token);
                return;
            }
            if (grant is not null && metadata != grant.Metadata)
                throw new ApiFault(409, "attachment_download_changed", "The attachment changed before the download started. Confirm it again.");
            http.Response.ContentType = "application/octet-stream";
            http.Response.ContentLength = download.Metadata.SizeBytes;
            http.Response.Headers.ContentDisposition = "attachment; filename*=UTF-8''" + Filename(metadata.Name, download: true);
            await download.CopyToAsync(http.Response.Body);
        }

        return new DownloadResult(async ct =>
        {
            try { await query.UseDownloadAsync(target.Thread, target.Turn, target.Item, target.Attachment, epoch, Verify, VerifyTransfer, Transfer, ct); }
            catch (ApiFault error) when (mode == DownloadMode.SystemTransfer && error.Code == "attachment_busy" && !http.Response.HasStarted)
            {
                // DownloadManager treats 429 as terminal and 503 as retryable.
                throw new ApiFault(503, error.Code, error.Message, true, error);
            }
        });
    }

    // Use the same UTF-8 filename in metadata and the download header.
    private static AttachmentDownloadMetadata Normalize(AttachmentDownloadMetadata metadata) =>
        metadata with { Name = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(metadata.Name)) };

    private sealed record Target(string Thread, string Turn, string Item, string Attachment)
    {
        public static Target From(HttpContext http) => new(Value(http, "id"), Value(http, "turnId"), Value(http, "itemId"), Value(http, "attachmentId"));
    }

    private sealed record DownloadGrant(Target Target, AttachmentDownloadMetadata Metadata, string Device, string Account, string Epoch, SourceSnapshot? Snapshot,
        DateTimeOffset ExpiresAt);

    private sealed class DownloadTickets(TimeProvider clock)
    {
        private readonly object gate = new();
        private readonly Dictionary<string, DownloadGrant> grants = new(StringComparer.Ordinal);

        public string Issue(Target target, AttachmentDownloadMetadata metadata, string device, string account, string epoch, SourceSnapshot? snapshot)
        {
            var ticket = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            lock (gate)
            {
                var now = clock.GetUtcNow();
                foreach (var expired in grants.Where(row => row.Value.ExpiresAt <= now).Select(row => row.Key).ToArray()) grants.Remove(expired);
                if (grants.Count >= 512) throw new ApiFault(429, "download_ticket_limit", "Too many system downloads are pending. Try again later.", true);
                grants.Add(Hash(ticket), new(target, metadata, device, account, epoch, snapshot, now.AddMinutes(30)));
            }
            return ticket;
        }

        public DownloadGrant Require(HttpContext http, Target target, DeviceAuthorization auth, string? epoch = null)
        {
            const string scheme = "Download ";
            var authorization = http.Request.Headers.Authorization;
            var header = authorization.ToString();
            if (authorization.Count != 1 || !header.StartsWith(scheme, StringComparison.Ordinal) || header.Length != scheme.Length + 43)
                throw Unavailable();
            DownloadGrant grant;
            lock (gate)
            {
                if (!grants.TryGetValue(Hash(header[scheme.Length..]), out var found) || found.ExpiresAt <= clock.GetUtcNow() || found.Target != target)
                    throw Unavailable();
                grant = found;
            }
            if (grant.Account != auth.Identity.AccountEpoch || epoch is not null && grant.Epoch != epoch) throw ApiFault.SourceChanged();
            grant.Snapshot?.RequireCurrent();
            if (!auth.Devices().Any(value => value.Id == grant.Device)) throw Unavailable();
            return grant;
        }

        private static string Hash(string ticket) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ticket)));
        private static ApiFault Unavailable() => new(401, "download_ticket_unavailable", "The system download credential is invalid or expired. Request the download again.");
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
