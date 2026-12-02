using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;

namespace CodexMobile.Server.Http;

public sealed class ApiFailures(RequestDelegate next, ILogger<ApiFailures> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        try { await next(context); }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { context.Abort(); }
        catch (Exception failure) when (!context.Response.HasStarted)
        {
            var fault = failure switch
            {
                ApiFault known => known,
                AttachmentStorageException storage => new(storage.DiskFull ? 507 : 503, storage.DiskFull ? "upload_disk_full" : "attachment_storage_unavailable", storage.Message, true),
                BadHttpRequestException { StatusCode: 413 } => new(413, "body_too_large", "Request exceeds the size limit."),
                BadHttpRequestException or JsonException => ApiFault.InvalidRequest(),
                _ => new ApiFault(500, "internal_error", "The operation failed on the PC.")
            };
            // Exception messages, headers and source bodies can contain credentials.
            // Emit only an owned, finite error code; diagnostics stay out of the wire.
            if (fault.Status == 500) logger.LogError("BFF request failed with {Code}", fault.Code);
            context.Response.Clear();
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.StatusCode = fault.Status;
            var payload = JsonSerializer.SerializeToUtf8Bytes(fault.Body, ApiJson.Wire);
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.ContentLength = payload.Length;
            await context.Response.Body.WriteAsync(payload, context.RequestAborted);
            await context.Response.CompleteAsync();
        }
    }
}
