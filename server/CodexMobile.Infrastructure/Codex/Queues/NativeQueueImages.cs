using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;

namespace CodexMobile.Infrastructure.Codex.Queues;

public interface INativeQueueImages
{
    Task<long> MeasureAsync(ResolvedUpload upload, CancellationToken ct);
    Task<JsonObject> ReadAsync(ResolvedUpload upload, CancellationToken ct);
}

/// <summary>The original coordinator needs both private display bytes and a local model path. Neither goes in a queue page.</summary>
public sealed class NativeQueueImages(IAttachmentFiles files) : INativeQueueImages
{
    private static ApiFault Changed() => new(409, "attachment_unavailable", "The uploaded image changed. Attach it again.");
    private static void Mime(ResolvedUpload upload)
    { if (upload.File.MimeType is not ("image/png" or "image/jpeg" or "image/webp" or "image/gif")) throw new ApiFault(400, "invalid_attachment", "Unsupported image type."); }
    private static long Size(ResolvedUpload upload, UploadFileIdentity identity)
    {
        var size = identity.Size; if (size != upload.File.Size || size <= 0) throw Changed();
        if (size > NativeQueueProjection.ContextBytes || (size + 2) / 3 * 4 + 4096 > NativeQueueProjection.ContextBytes)
            throw new ApiFault(413, "queue_context_too_large", "This image cannot fit in the current Desktop queue transport. The uploaded file and your draft have been kept.");
        return size;
    }
    public Task<long> MeasureAsync(ResolvedUpload upload, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); Mime(upload);
        try
        {
            using var file = files.Open(upload.Path, false); var identity = file.Identity(); var size = Size(upload, identity);
            if (!file.MatchesVisibleObject(identity)) throw Changed(); return Task.FromResult(size);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or AttachmentStorageException) { throw Changed(); }
    }
    public async Task<JsonObject> ReadAsync(ResolvedUpload upload, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Mime(upload);
        try
        {
            using var handle = files.Open(upload.Path, false); var original = handle.Identity(); var size = Size(upload, original);
            // Check before allocation or multiplication; even a forged long-sized
            // descriptor cannot wrap the transport bound or create a giant buffer.
            var bytes = new byte[(int)size + 1]; var offset = 0;
            while (offset < bytes.Length)
            {
                var count = await handle.ReadAsync(bytes.AsMemory(offset, Math.Min(bytes.Length - offset, 65536)), offset, ct).ConfigureAwait(false);
                if (count == 0) break; if (count < 0 || count > bytes.Length - offset) throw Changed(); offset += count;
            }
            ct.ThrowIfCancellationRequested();
            if (offset != size || handle.Identity() != original || !handle.MatchesVisibleObject(original)) throw Changed();
            return new() { ["id"] = upload.File.Id, ["filename"] = upload.File.Name, ["src"] = "data:" + upload.File.MimeType + ";base64," + Convert.ToBase64String(bytes, 0, offset), ["localPath"] = upload.Path };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or AttachmentStorageException) { throw Changed(); }
    }
}
