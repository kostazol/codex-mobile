using CodexMobile.Core.Persistence;

namespace CodexMobile.Infrastructure.Persistence;

public sealed class PrivateDocuments : IPrivateDocuments
{
    public string Root { get; }
    public PrivateDocuments(string root) => Root = PrivateDirectory.Secure(root);
    private string Resolve(string relative)
    {
        if (Path.IsPathRooted(relative) || relative.Split('/', '\\').Any(part => part.Length == 0 || part is "." or ".." || part.Any(c => char.IsControl(c) || c is ':' or '*' or '?')))
            throw new InvalidDataException("Invalid private document path.");
        var file = Path.GetFullPath(Path.Combine(Root, relative));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!file.StartsWith(Root + Path.DirectorySeparatorChar, comparison)) throw new InvalidDataException("Private document escaped its root.");
        PrivateDirectory.RejectLinks(Path.GetDirectoryName(file)!);
        if (File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked private documents are not allowed.");
        return file;
    }
    public async Task<byte[]?> ReadAsync(string relativePath, int maximumBytes, CancellationToken cancellationToken = default)
    {
        var file = Resolve(relativePath);
        try
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 16384, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > maximumBytes) throw new InvalidDataException("Private document exceeds its read budget; preserve it for recovery.");
            using var bytes = new MemoryStream(); var buffer = new byte[16384]; int count;
            while ((count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (bytes.Length + count > maximumBytes) throw new InvalidDataException("Private document grew beyond its read budget.");
                bytes.Write(buffer, 0, count);
            }
            return bytes.ToArray();
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    public async Task<T?> ReadStreamAsync<T>(string relativePath, Func<Stream, CancellationToken, Task<T>> read, CancellationToken cancellationToken = default) where T : class
    {
        var file = Resolve(relativePath);
        try
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 16384, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return await read(stream, cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    public Task WriteAsync(string relativePath, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
        => WriteStreamAsync(relativePath, (stream, ct) => stream.WriteAsync(bytes, ct).AsTask(), cancellationToken);
    public async Task WriteStreamAsync(string relativePath, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken = default)
    {
        var file = Resolve(relativePath); var directory = Path.GetDirectoryName(file)!;
        Directory.CreateDirectory(directory);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous | FileOptions.WriteThrough };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            await using (var stream = new FileStream(temporary, options))
            {
                await write(stream, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false); stream.Flush(true);
            }
            await NativeFileSystem.PublishAsync(temporary, file, cancellationToken).ConfigureAwait(false);
            NativeFileSystem.FlushDirectory(directory);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
