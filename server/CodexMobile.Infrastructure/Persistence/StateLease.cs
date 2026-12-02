using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;

namespace CodexMobile.Infrastructure.Persistence;

/// <summary>Shares the legacy exclusive lease and recovery guard; never steals a live owner.</summary>
public sealed class StateLease : IAsyncDisposable
{
    private readonly string root;
    private readonly byte[] record;
    private bool released;
    private StateLease(string root, byte[] record) { this.root = root; this.record = record; }
    public static async Task<StateLease> AcquireSnapshotAsync(string directory, string id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var root = PrivateDirectory.Normalize(directory);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException();
        var guard = Path.Combine(root, ".instance-recovery"); NativeFileSystem.CreateExclusiveDirectory(guard);
        try
        {
            var file = Path.Combine(root, "instance.lock");
            if (Path.Exists(file) || new FileInfo(file).LinkTarget is not null) throw new CodexMobile.Core.Storage.SnapshotInUseException();
            var record = JsonSerializer.SerializeToUtf8Bytes(new { pid = Environment.ProcessId, kind = "snapshot", snapshotId = id }, ApiJson.Wire);
            await PublishAsync(root, record, ct).ConfigureAwait(false); return new(root, record);
        }
        finally { Directory.Delete(guard); }
    }
    public async Task<bool> OwnsAsync(CancellationToken ct = default)
    {
        var current = await ReadRecordAsync(root, ct).ConfigureAwait(false);
        return current is not null && current.AsSpan().SequenceEqual(record);
    }
    public static async Task<StateLease> AcquireAsync(string directory, int port, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var root = PrivateDirectory.Secure(directory);
        var guard = Path.Combine(root, ".instance-recovery"); NativeFileSystem.CreateExclusiveDirectory(guard);
        try
        {
            var file = Path.Combine(root, "instance.lock");
            var old = await ReadRecordAsync(root, cancellationToken).ConfigureAwait(false);
            if (old is not null)
            {
                using var json = JsonDocument.Parse(old); var node = json.RootElement;
                if (node.ValueKind != JsonValueKind.Object || node.TryGetProperty("kind", out _) || !node.TryGetProperty("pid", out var pid) || !pid.TryGetInt32(out var id) || id <= 0
                    || !node.TryGetProperty("port", out var socket) || !socket.TryGetInt32(out var priorPort) || priorPort is < 1024 or > 65535 || IsAlive(id))
                    throw new IOException("A BFF or snapshot owns this state, or its ownership record needs inspection.");
                File.Delete(file);
            }
            var record = JsonSerializer.SerializeToUtf8Bytes(new { pid = Environment.ProcessId, port, leaseId = Guid.NewGuid().ToString() }, ApiJson.Wire);
            await PublishAsync(root, record, cancellationToken).ConfigureAwait(false);
            return new(root, record);
        }
        finally { Directory.Delete(guard); }
    }
    private static bool IsAlive(int id)
    {
        try { using var process = Process.GetProcessById(id); return !process.HasExited; }
        catch (ArgumentException) { return false; }
        catch { return true; }
    }
    private static async Task<byte[]?> ReadRecordAsync(string root, CancellationToken ct = default)
    {
        PrivateDirectory.RejectLinks(root); var file = Path.Combine(root, "instance.lock");
        try
        {
            if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked ownership records are not allowed.");
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1024, FileOptions.Asynchronous);
            var bytes = new byte[1025]; int length = 0, count;
            while (length < bytes.Length && (count = await stream.ReadAsync(bytes.AsMemory(length), ct).ConfigureAwait(false)) != 0) length += count;
            if (length > 1024) throw new IOException("Invalid state ownership record."); return bytes[..length];
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    private static async Task PublishAsync(string root, byte[] record, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); var file = Path.Combine(root, "instance.lock"); var temporary = Path.Combine(root, ".instance-" + Guid.NewGuid().ToString("N") + ".tmp"); bool published = false;
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous | FileOptions.WriteThrough };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            await using (var output = new FileStream(temporary, options)) { await output.WriteAsync(record, ct).ConfigureAwait(false); await output.FlushAsync(ct).ConfigureAwait(false); output.Flush(true); }
            ct.ThrowIfCancellationRequested(); File.Move(temporary, file, overwrite: false); published = true; NativeFileSystem.FlushDirectory(root);
        }
        catch
        {
            if (published)
            {
                var current = await ReadRecordAsync(root).ConfigureAwait(false);
                if (current is not null && current.AsSpan().SequenceEqual(record)) { File.Delete(file); NativeFileSystem.FlushDirectory(root); }
            }
            throw;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public async ValueTask DisposeAsync()
    {
        if (released) return; released = true;
        var current = await ReadRecordAsync(root).ConfigureAwait(false);
        if (current is not null && current.AsSpan().SequenceEqual(record)) { File.Delete(Path.Combine(root, "instance.lock")); NativeFileSystem.FlushDirectory(root); }
    }
}
