using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodexMobile.Contracts;

namespace CodexMobile.Core.Attachments;

public interface IStorageSpaceProbe { Task<BigInteger> AvailableBytesAsync(CancellationToken cancellationToken = default); }
public interface IObservedAttachmentRetention { Task RetainObservedAsync(string epoch, string[] paths); }
public sealed record UploadFileIdentity(ulong Volume, ulong Low, ulong High, long Size, long Modified, uint ModifiedFraction, long Changed, uint ChangedFraction);
public interface IUploadFile : IDisposable
{
    UploadFileIdentity Identity();
    Task<int> ReadAsync(Memory<byte> bytes, long offset, CancellationToken cancellationToken);
    Task WriteAsync(ReadOnlyMemory<byte> bytes, long offset, CancellationToken cancellationToken);
    void Flush();
    bool MatchesVisibleObject(UploadFileIdentity expected);
}
/// <summary>Private owned storage only. No client-provided filename is opened directly.</summary>
public interface IAttachmentFiles
{
    Task InitializeAsync();
    string AllocatePath(string id, string safeName);
    string NormalizePath(string path);
    void AssertOwnedPath(string path);
    Task<bool> IsAllocatedAsync(string path);
    Task CreateEmptyAsync(string path);
    IUploadFile Open(string path, bool writable);
    Task RemoveAsync(string path);
}
public sealed record ResolvedUpload(UploadedAttachment File, [property: JsonIgnore] string Path)
{ public override string ToString() => nameof(ResolvedUpload); }
public sealed record AttachmentPinOrigin(string OperationId, string PayloadHash)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Additional { get; init; }
}
public sealed record AttachmentQueuePresence(string[] ClientUserMessageIds, bool SafeToRelease);
public enum AttachmentDeliveryEvidence { Unknown, Queued, Delivered, Absent }
public sealed record RefusedPinResult(int Examined, int Released);
public sealed record ConfirmedPinResult(int Examined, int Released, int Retained);
public sealed class AttachmentStorageException(bool diskFull = false) : Exception("The PC could not update attachment storage. Check disk space and permissions, then retry.")
{ public bool DiskFull { get; } = diskFull; }
