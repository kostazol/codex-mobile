using System.Text.Json.Serialization;

namespace CodexMobile.Core.History;

public sealed record AttachmentContent([property: JsonIgnore] byte[] Data, string Name, string MimeType)
{ public override string ToString() => nameof(AttachmentContent); }
public sealed record AttachmentDownloadMetadata(string Name, long SizeBytes);
public sealed record AttachmentDownload(AttachmentDownloadMetadata Metadata, [property: JsonIgnore] Func<Stream, Task> CopyToAsync)
{ public override string ToString() => nameof(AttachmentDownload); }
public interface IHistoricalAttachmentSource
{
    Task<AttachmentContent> ReadAttachmentAsync(string id, string turnId, string itemId, string attachmentId, string epoch, Func<Task> verify, CancellationToken cancellationToken);
    Task UseDownloadAsync(string id, string turnId, string itemId, string attachmentId, string epoch, Func<Task> verify, Func<CancellationToken, Task> verifyTransfer,
        Func<AttachmentDownload, CancellationToken, Task> use, CancellationToken ct)
        => Task.FromException(new ApiFault(501, "not_supported", "Update the PC backend to download message attachments."));
}
public sealed class HistoricalAttachmentQuery(IHistoricalAttachmentSource source)
{
    public const int MaximumBytes = 8 * 1024 * 1024;
    private readonly SemaphoreSlim slots = new(2, 2);
    private readonly SemaphoreSlim downloadSlots = new(2, 2);
    private readonly SemaphoreSlim ticketInspectionSlots = new(2, 2);
    public static void Validate(string id, string turn, string item, string attachment)
    {
        ActivityDetailQuery.Validate(id, turn, item);
        if (attachment.Length != 64 || attachment.Any(value => !char.IsAsciiHexDigitLower(value))) throw ApiFault.InvalidRequest();
    }
    public async Task<AttachmentContent> ReadAsync(string id, string turn, string item, string attachment, string epoch, Func<Task> verify, CancellationToken ct)
    {
        Validate(id, turn, item, attachment);
        if (!slots.Wait(0)) throw new ApiFault(429, "attachment_busy", "Two attachments are already loading. Try again shortly.", true);
        try
        {
            await verify().ConfigureAwait(false);
            var content = await source.ReadAttachmentAsync(id, turn, item, attachment, epoch, verify, ct).ConfigureAwait(false);
            if (content.Data.Length > MaximumBytes) throw new ApiFault(413, "attachment_too_large", "This attachment exceeds the 8 MiB viewing limit.");
            await verify().ConfigureAwait(false); return content;
        }
        finally { slots.Release(); }
    }
    public Task UseDownloadAsync(string id, string turn, string item, string attachment, string epoch, Func<Task> verify, Func<CancellationToken, Task> verifyTransfer,
        Func<AttachmentDownload, CancellationToken, Task> use, CancellationToken ct)
        => UseDownloadSlotAsync(downloadSlots, id, turn, item, attachment, epoch, verify, verifyTransfer, use, ct);

    // Ticket issuance inspects metadata even when both transfer slots are occupied.
    // Its separate bounded lane never exposes the body-copy callback.
    public Task InspectDownloadAsync(string id, string turn, string item, string attachment, string epoch, Func<Task> verify, Func<CancellationToken, Task> verifyTransfer,
        Func<AttachmentDownloadMetadata, CancellationToken, Task> use, CancellationToken ct)
        => UseDownloadSlotAsync(ticketInspectionSlots, id, turn, item, attachment, epoch, verify, verifyTransfer, (download, token) => use(download.Metadata, token), ct);

    private async Task UseDownloadSlotAsync(SemaphoreSlim lane, string id, string turn, string item, string attachment, string epoch, Func<Task> verify, Func<CancellationToken, Task> verifyTransfer,
        Func<AttachmentDownload, CancellationToken, Task> use, CancellationToken ct)
    {
        Validate(id, turn, item, attachment);
        if (!lane.Wait(0)) throw new ApiFault(429, "attachment_busy", "Two attachments are already loading. Try again shortly.", true);
        try
        {
            await verify().ConfigureAwait(false);
            await source.UseDownloadAsync(id, turn, item, attachment, epoch, verify, verifyTransfer, use, ct).ConfigureAwait(false);
        }
        finally { lane.Release(); }
    }
}
