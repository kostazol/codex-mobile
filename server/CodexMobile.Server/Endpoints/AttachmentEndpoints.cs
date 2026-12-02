using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class AttachmentEndpoints
{
    public static void MapAttachmentUploads(this WebApplication app)
    {
        app.MapPost("/v1/attachment-transfers", async (HttpContext http, AttachmentStore store, SourceBoundary source, DeviceAuthorization auth) =>
        {
            var input = AttachmentWire.Normalize(await RequestFields.LimitedJsonAsync(http.Request, 8192, http.RequestAborted), "operationId", "name", "mimeType", "size"); AttachmentRequests.Begin(input); Supported(source);
            var context = RequestAdmission.Capture(http, source, auth); return await store.BeginAsync(context.Scope, input, context.Verify);
        }).WithSourceFence();
        var transfer = app.MapGroup("/v1/attachment-transfers/{operationId}");
        transfer.MapPost("/chunks", async (HttpContext http, AttachmentStore store, SourceBoundary source, DeviceAuthorization auth) =>
        {
            var operation = Operation(http); var input = AttachmentWire.Normalize(await RequestFields.LimitedJsonAsync(http.Request, 1024 * 1024, http.RequestAborted), "offset", "dataBase64"); var chunk = AttachmentRequests.Chunk(input); Supported(source);
            var context = RequestAdmission.Capture(http, source, auth); return await store.AppendAsync(context.Scope, operation, chunk.Offset, chunk.Data, context.Verify, http.RequestAborted);
        }).WithSourceFence();
        transfer.MapPost("/complete", async (HttpContext http, AttachmentStore store, SourceBoundary source, DeviceAuthorization auth) =>
        {
            var operation = Operation(http); var input = AttachmentWire.Normalize(await RequestFields.LimitedJsonAsync(http.Request, 8192, http.RequestAborted), "size", "sha256"); var complete = AttachmentRequests.Complete(input); Supported(source);
            var context = RequestAdmission.Capture(http, source, auth); return await store.CompleteAsync(context.Scope, operation, complete.Size, complete.Digest, context.Verify, http.RequestAborted);
        }).WithSourceFence();
        transfer.MapPost("/cancel", async (HttpContext http, AttachmentStore store, SourceBoundary source, DeviceAuthorization auth) =>
        {
            var operation = Operation(http); var input = AttachmentWire.Normalize(await RequestFields.LimitedJsonAsync(http.Request, 8192, http.RequestAborted)); AttachmentRequests.Object(input);
            var context = RequestAdmission.Capture(http, source, auth); return await store.CancelAsync(context.Scope, operation, context.Verify);
        }).WithSourceFence();
    }
    private static string Operation(HttpContext http) => AttachmentRequests.Operation(http.Request.RouteValues["operationId"] as string ?? throw ApiFault.InvalidRequest());
    private static void Supported(SourceBoundary source) { if (!source.Identity.Capabilities.Attachments) throw new ApiFault(501, "not_supported", "Attachments are not supported by this backend."); }
}
