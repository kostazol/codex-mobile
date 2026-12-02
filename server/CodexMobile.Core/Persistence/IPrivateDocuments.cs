namespace CodexMobile.Core.Persistence;

/// <summary>Private documents; a write acknowledges only durable publication.</summary>
public interface IPrivateDocuments
{
    Task<byte[]?> ReadAsync(string relativePath, int maximumBytes, CancellationToken cancellationToken = default);
    Task WriteAsync(string relativePath, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default);
    // Streaming keeps growing metadata in the existing format without imposing a
    // new whole-document quota. Small in-memory adapters retain the same contract.
    async Task<T?> ReadStreamAsync<T>(string relativePath, Func<Stream, CancellationToken, Task<T>> read, CancellationToken cancellationToken = default) where T : class
    {
        var bytes = await ReadAsync(relativePath, int.MaxValue, cancellationToken).ConfigureAwait(false);
        if (bytes is null) return null;
        using var stream = new MemoryStream(bytes, writable: false); return await read(stream, cancellationToken).ConfigureAwait(false);
    }
    async Task WriteStreamAsync(string relativePath, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken = default)
    {
        using var stream = new MemoryStream(); await write(stream, cancellationToken).ConfigureAwait(false);
        await WriteAsync(relativePath, stream.ToArray(), cancellationToken).ConfigureAwait(false);
    }
}
