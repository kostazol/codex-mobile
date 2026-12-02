using CodexMobile.Core.Attachments;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Media;
using CodexMobile.Infrastructure.Persistence;

namespace CodexMobile.Infrastructure.Attachments;

public sealed class PrivateAttachmentFiles(string stateDirectory) : IAttachmentFiles
{
    private readonly string root = Path.Combine(PrivateDirectory.Normalize(stateDirectory), "uploads");
    public Task InitializeAsync() { PrivateDirectory.Secure(root); return Task.CompletedTask; }
    public string AllocatePath(string id, string safeName)
    {
        if (!Guid.TryParseExact(id, "D", out _) || safeName.Length is 0 or > 160 || safeName.Any(value => !char.IsAsciiLetterOrDigit(value) && value is not ('.' or '_' or '-'))) throw new InvalidDataException("Invalid private upload allocation.");
        return Path.Combine(root, id + "-" + safeName);
    }
    public string NormalizePath(string path) { var full = Path.GetFullPath(path); return OperatingSystem.IsWindows() ? LegacyText.Lower(full) : full; }
    public void AssertOwnedPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.GetFullPath(path).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new IOException("Attachment path escaped private storage.");
        PrivateDirectory.RejectLinks(Path.GetDirectoryName(path)!);
    }
    public Task<bool> IsAllocatedAsync(string path)
    {
        AssertOwnedPath(path);
        try { var attributes = File.GetAttributes(path); return Task.FromResult((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0); }
        catch (FileNotFoundException) { return Task.FromResult(false); }
        catch (DirectoryNotFoundException) { return Task.FromResult(false); }
    }
    public Task CreateEmptyAsync(string path)
    {
        try { AssertOwnedPath(path); using var created = StableMediaFile.Open(root, path, writable: true, create: true); created.Flush(); NativeFileSystem.FlushDirectory(root); return Task.CompletedTask; }
        catch (Exception error) when (AttachmentIo.DiskFull(error)) { throw AttachmentIo.FullFault(); }
    }
    public IUploadFile Open(string path, bool writable)
    { try { AssertOwnedPath(path); return new UploadFile(StableMediaFile.Open(root, path, writable)); } catch (Exception error) when (AttachmentIo.DiskFull(error)) { throw AttachmentIo.FullFault(); } }
    public Task RemoveAsync(string path)
    {
        AssertOwnedPath(path);
        StableMediaFile.Remove(root, path); NativeFileSystem.FlushDirectory(Path.GetDirectoryName(path)!); return Task.CompletedTask;
    }
    private sealed class UploadFile(StableMediaFile file) : IUploadFile
    {
        public UploadFileIdentity Identity() => file.UploadIdentity();
        public Task<int> ReadAsync(Memory<byte> bytes, long offset, CancellationToken cancellationToken) => file.ReadAtAsync(bytes, offset, cancellationToken);
        public async Task WriteAsync(ReadOnlyMemory<byte> bytes, long offset, CancellationToken cancellationToken)
        { try { await file.WriteAtAsync(bytes, offset, cancellationToken).ConfigureAwait(false); } catch (Exception error) when (AttachmentIo.DiskFull(error)) { throw AttachmentIo.FullFault(); } }
        public void Flush() { try { file.Flush(); } catch (Exception error) when (AttachmentIo.DiskFull(error)) { throw AttachmentIo.FullFault(); } }
        public bool MatchesVisibleObject(UploadFileIdentity expected) => file.UploadMatchesVisible(expected);
        public void Dispose() => file.Dispose();
    }
}
