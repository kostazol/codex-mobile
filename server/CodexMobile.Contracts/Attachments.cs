namespace CodexMobile.Contracts;

public sealed record UploadedAttachment(string Id, string Name, string MimeType, long Size, long ExpiresAt);
public sealed record BeginAttachmentTransfer(string OperationId, string Name, string MimeType, long? Size);
public sealed record AttachmentTransferStarted(long Offset, int ChunkBytes);
public sealed record AttachmentChunkAccepted(long Offset);
public sealed record AttachmentTransferCancelled(bool Cancelled);
public sealed record StorageCapacitySnapshot(long? AvailableBytes, long ReservedBytes, long ReserveBytes, bool MeasurementAvailable, bool PrecisionClamped);
