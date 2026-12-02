using System.ComponentModel;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Infrastructure.Attachments;

public static class AttachmentIo
{
    public static bool DiskFull(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            if (current is AttachmentStorageException { DiskFull: true }) return true;
            if (current is Win32Exception native && (OperatingSystem.IsWindows() ? native.NativeErrorCode is 39 or 112 : native.NativeErrorCode is 28 or 122)) return true;
            if (current is IOException io && (io.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027) || !OperatingSystem.IsWindows() && io.HResult is unchecked((int)0x8007001c) or unchecked((int)0x8007007a))) return true;
        }
        return false;
    }
    public static ApiFault FullFault() => new(507, "upload_disk_full", "The PC disk has no space for this file. Free disk space and retry the upload. Existing attachments were kept.", true);
}
public sealed class AttachmentDocuments(IPrivateDocuments documents) : IPrivateDocuments
{
    public async Task<byte[]?> ReadAsync(string path, int maximumBytes, CancellationToken token = default)
    { try { return await documents.ReadAsync(path, maximumBytes, token).ConfigureAwait(false); } catch (Exception error) when (AttachmentIo.DiskFull(error)) { throw new AttachmentStorageException(true); } }
    public async Task WriteAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken token = default)
    { try { await documents.WriteAsync(path, bytes, token).ConfigureAwait(false); } catch (Exception error) when (AttachmentIo.DiskFull(error)) { throw new AttachmentStorageException(true); } }
    public async Task<T?> ReadStreamAsync<T>(string path, Func<Stream, CancellationToken, Task<T>> read, CancellationToken token = default) where T : class
    { try { return await documents.ReadStreamAsync(path, read, token).ConfigureAwait(false); } catch (Exception error) when (AttachmentIo.DiskFull(error)) { throw new AttachmentStorageException(true); } }
    public async Task WriteStreamAsync(string path, Func<Stream, CancellationToken, Task> write, CancellationToken token = default)
    { try { await documents.WriteStreamAsync(path, write, token).ConfigureAwait(false); } catch (Exception error) when (AttachmentIo.DiskFull(error)) { throw new AttachmentStorageException(true); } }
}
