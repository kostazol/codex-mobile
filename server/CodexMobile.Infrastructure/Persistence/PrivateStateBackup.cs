using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodexMobile.Contracts;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Storage;
using Microsoft.Data.Sqlite;
using CodexMobile.Infrastructure.Media;

namespace CodexMobile.Infrastructure.Persistence;

/// <summary>Offline snapshot of this BFF's owned namespace; never opens a native Codex database.</summary>
public sealed class PrivateStateBackup(string directory, StorageCapacity capacity) : IStateBackup
{
    private sealed record FileEntry(string Path, long Size, string Sha256);
    private sealed record Inventory(FileEntry[] Files, string[] Directories);
    internal sealed record ArchiveEntry(string Kind, long Count, string Digest);
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly string root = PrivateDirectory.Normalize(directory);
    private static string Inside(string directory, string path)
    {
        var target = Path.GetFullPath(path); var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        if (!target.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new InvalidDataException("Snapshot path escaped its private boundary.");
        return target;
    }
    private static FileAttributes Attributes(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Snapshots cannot follow private-state links.");
        return attributes;
    }
    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        return await ReadFileAsync(path, null, ct).ConfigureAwait(false);
    }
    private static async Task<string> ReadFileAsync(string path, Stream? target, CancellationToken ct)
    {
        using var file = StableMediaFile.Open(Path.GetDirectoryName(path)!, path); var identity = file.UploadIdentity();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); var buffer = new byte[65536]; long offset = 0; int count;
        while ((count = await file.ReadAtAsync(buffer, offset, ct).ConfigureAwait(false)) != 0)
        { hash.AppendData(buffer, 0, count); if (target is not null) await target.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false); offset += count; }
        if (offset != file.Length || !file.UploadMatchesVisible(identity)) throw new IOException("Snapshot source changed while reading.");
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
    private static async Task<Inventory> InventoryAsync(string directory, bool hash, CancellationToken ct)
    {
        var files = new List<FileEntry>(); var folders = new List<string>();
        async Task Visit(string relative)
        {
            ct.ThrowIfCancellationRequested(); var folder = relative.Length == 0 ? directory : Inside(directory, Path.Combine(directory, relative)); Attributes(folder);
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                ct.ThrowIfCancellationRequested(); var name = Path.GetFileName(path);
                if (relative.Length == 0 && name is "instance.lock" or "admin.json" or ".backups" or ".instance-recovery") continue;
                var local = relative.Length == 0 ? name : Path.Combine(relative, name); var full = Inside(directory, Path.Combine(directory, local)); var attributes = Attributes(full);
                if (relative.Length == 0 && (attributes & FileAttributes.Directory) == 0 && SqliteProjectCache.IsCacheFile(name)) continue;
                if ((attributes & FileAttributes.Directory) != 0) { folders.Add(local); await Visit(local).ConfigureAwait(false); }
                else
                {
                    var size = new FileInfo(full).Length; if (size > StorageCapacity.MaximumSafeInteger) throw new InvalidDataException("Snapshot size cannot be represented exactly.");
                    using (var regular = StableMediaFile.Open(directory, full)) if (regular.Length != size) throw new IOException("Snapshot file changed.");
                    files.Add(new(local, size, hash ? await HashAsync(full, ct).ConfigureAwait(false) : ""));
                }
            }
        }
        await Visit("").ConfigureAwait(false);
        return new(files.OrderBy(value => value.Path, StringComparer.Ordinal).ToArray(), folders.Order(StringComparer.Ordinal).ToArray());
    }
    private async Task<JsonDocument?> JsonAsync(string name, CancellationToken ct)
    {
        var path = Inside(root, Path.Combine(root, name));
        try
        {
            if ((Attributes(path) & FileAttributes.Directory) != 0) throw new InvalidDataException();
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16384, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var json = await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { MaxDepth = int.MaxValue }, ct).ConfigureAwait(false);
            if (json.RootElement.ValueKind != JsonValueKind.Object) { json.Dispose(); throw new InvalidDataException("Invalid private-state index."); }
            return json;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    private static JsonElement Field(JsonElement obj, string name) => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : default;
    private static bool Number(JsonElement value, long number) => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var actual) && actual == number;
    private static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.Deserialize<string>(ApiJson.Wire) : null;
    private static void Header(string file)
    {
        Attributes(file); using var input = File.OpenRead(file); Span<byte> bytes = stackalloc byte[20]; input.ReadExactly(bytes);
        if (!bytes[..16].SequenceEqual("SQLite format 3\0"u8) || bytes[18] != 1 || bytes[19] != 1) throw new InvalidDataException("Unsupported snapshot archive mode.");
    }
    private static SqliteConnection OpenArchive(string file, bool readOnly)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite, Cache = SqliteCacheMode.Private, Pooling = false, DefaultTimeout = 1 }.ToString());
        try { connection.Open(); connection.EnableExtensions(false); using var pragma = connection.CreateCommand(); pragma.CommandText = "PRAGMA busy_timeout=1000; PRAGMA trusted_schema=OFF"; pragma.ExecuteNonQuery(); return connection; }
        catch { connection.Dispose(); throw; }
    }
    internal static ArchiveEntry ArchiveDigest(SqliteConnection db, string kind, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); SQLitePCL.raw.sqlite3_progress_handler(db.Handle!, 1000, _ => ct.IsCancellationRequested ? 1 : 0, null);
        try { return ReadArchive(db, kind, ct); }
        catch (SqliteException failure) when (ct.IsCancellationRequested) { throw new OperationCanceledException("Snapshot archive reading was cancelled.", failure, ct); }
        finally { SQLitePCL.raw.sqlite3_progress_handler(db.Handle!, 0, null, null); }
    }
    private static ArchiveEntry ReadArchive(SqliteConnection db, string kind, CancellationToken ct)
    {
        object? Scalar(string sql) { using var command = db.CreateCommand(); command.CommandText = sql; return command.ExecuteScalar(); }
        if (Convert.ToInt64(Scalar("PRAGMA user_version"), CultureInfo.InvariantCulture) != 1 || !Equals(Scalar("PRAGMA journal_mode"), "delete") || !Equals(Scalar("PRAGMA quick_check"), "ok")) throw new InvalidDataException("Unsupported snapshot archive.");
        using (var metadata = db.CreateCommand()) { metadata.CommandText = "SELECT kind FROM metadata"; using var reader = metadata.ExecuteReader(); if (!reader.Read() || reader.GetFieldType(0) != typeof(string) || reader.GetString(0) != kind || reader.Read()) throw new InvalidDataException("Wrong snapshot archive kind."); }
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); long count = 0;
        using var rows = db.CreateCommand(); rows.CommandText = "SELECT key,value,digest FROM receipts ORDER BY key"; using var values = rows.ExecuteReader();
        while (values.Read())
        {
            ct.ThrowIfCancellationRequested(); if (Enumerable.Range(0, 3).Any(index => values.GetFieldType(index) != typeof(string))) throw new InvalidDataException("Invalid archive receipt.");
            var key = values.GetString(0); var value = values.GetString(1); var hash = values.GetString(2);
            if (!Regex.IsMatch(key, "\\A[a-f0-9]{24}\\z", RegexOptions.CultureInvariant) || hash != Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key + "\0" + value)))) throw new InvalidDataException("Unverified archive receipt.");
            using var json = JsonDocument.Parse(value, new JsonDocumentOptions { MaxDepth = int.MaxValue }); if (json.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid archive receipt.");
            digest.AppendData(Encoding.UTF8.GetBytes(key + "\0" + value + "\0" + hash)); count++;
        }
        return new(kind, count, Convert.ToHexStringLower(digest.GetHashAndReset()));
    }
    private async Task<Dictionary<string, ArchiveEntry>> RecoverArchivesAsync(CancellationToken ct)
    {
        var result = new Dictionary<string, ArchiveEntry>(StringComparer.Ordinal);
        foreach (var kind in new[] { "operations", "branches" })
        {
            using var metadata = await JsonAsync(kind + ".json", ct).ConfigureAwait(false); var value = metadata?.RootElement ?? default;
            if (metadata is not null && (!Number(Field(value, "schema"), 1) && !(Number(Field(value, "schema"), 2) && Number(Field(value, "archive"), 1)) || Field(value, "rows").ValueKind != JsonValueKind.Object)) throw new InvalidDataException("Unsupported source journal.");
            var name = kind + ".archive.sqlite"; var path = Path.Combine(root, name);
            if (!File.Exists(path)) { if (metadata is not null && Number(Field(value, "schema"), 2)) throw new InvalidDataException("A required archive is missing."); continue; }
            Header(path); using (var db = OpenArchive(path, false)) result[name] = ArchiveDigest(db, kind, ct);
            foreach (var suffix in new[] { "-journal", "-wal", "-shm" }) if (Path.Exists(path + suffix)) throw new InvalidDataException("Unresolved snapshot archive sidecar.");
        }
        return result;
    }
    private async Task<BackupAttachments> ValidateIndexesAsync(FileEntry[] files, CancellationToken ct)
    {
        foreach (var name in new[] { "devices.json", "queue-claims.json", "mobile-queue.json" })
        { using var index = await JsonAsync(name, ct).ConfigureAwait(false); if (index is not null && !Number(Field(index.RootElement, "schema"), 1)) throw new InvalidDataException("Unsupported private-state schema."); }
        using var uploads = await JsonAsync("uploads.json", ct).ConfigureAwait(false); if (uploads is null) return new(0, 0, 0, 0);
        var value = uploads.RootElement; var entries = Field(value, "entries"); var transfers = Field(value, "transfers"); var garbage = Field(value, "garbage");
        if ((!Number(Field(value, "schema"), 1) && !(Number(Field(value, "schema"), 2) && Number(Field(value, "maintenanceVersion"), 1))) || entries.ValueKind != JsonValueKind.Object || transfers.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object) || garbage.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object)) throw new InvalidDataException("Unsupported attachment index.");
        var byPath = files.ToDictionary(file => Path.GetFullPath(Path.Combine(root, file.Path)), Paths);
        string UploadPath(JsonElement path) { var text = Text(path); if (text is null || !Path.IsPathFullyQualified(text)) throw new InvalidDataException("Invalid upload reference."); return Inside(Path.Combine(root, "uploads"), text); }
        int completed = 0, incomplete = 0, missing = 0, deletions = 0;
        foreach (var row in StorageIndexReader.Values(entries))
        {
            var data = Field(row, "data"); if (row.ValueKind != JsonValueKind.Object || data.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
            if (!byPath.TryGetValue(UploadPath(Field(data, "path")), out var file) || !Number(Field(data, "size"), file.Size) || Field(row, "digest").ValueKind != JsonValueKind.Undefined && Text(Field(row, "digest")) != file.Sha256) throw new InvalidDataException("Completed attachment bytes changed."); completed++;
        }
        if (transfers.ValueKind == JsonValueKind.Object) foreach (var row in StorageIndexReader.Values(transfers))
        {
            var data = Field(row, "data"); if (row.ValueKind != JsonValueKind.Object || data.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
            if (!byPath.TryGetValue(UploadPath(Field(data, "path")), out var file)) missing++;
            else { var size = Field(row, "expectedSize"); if (size.ValueKind != JsonValueKind.Null && (size.ValueKind != JsonValueKind.Number || !size.TryGetDouble(out var number) || !double.IsFinite(number) || Math.Truncate(number) != number || number > StorageCapacity.MaximumSafeInteger || number < file.Size)) throw new InvalidDataException("Incomplete attachment exceeds its allocation."); } incomplete++;
        }
        if (garbage.ValueKind == JsonValueKind.Object) foreach (var row in StorageIndexReader.Values(garbage)) { if (row.ValueKind != JsonValueKind.Object) throw new InvalidDataException(); _ = UploadPath(Field(row, "path")); deletions++; }
        return new(completed, incomplete, missing, deletions);
    }
    public async Task<BackupResult> CreateAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(root) || (Attributes(root) & FileAttributes.Directory) == 0) throw new InvalidDataException("Existing private state is required.");
        var id = Guid.NewGuid().ToString(); await using var lease = await StateLease.AcquireSnapshotAsync(root, id, ct).ConfigureAwait(false);
        _ = await InventoryAsync(root, false, ct).ConfigureAwait(false);
        var archives = await RecoverArchivesAsync(ct).ConfigureAwait(false); var source = await InventoryAsync(root, true, ct).ConfigureAwait(false); var attachments = await ValidateIndexesAsync(source.Files, ct).ConfigureAwait(false);
        var backups = PrivateDirectory.Secure(Inside(root, Path.Combine(root, ".backups"))); var stage = Inside(backups, Path.Combine(backups, id + ".incomplete")); NativeFileSystem.CreateExclusiveDirectory(stage); PrivateDirectory.Secure(stage); var data = PrivateDirectory.Secure(Path.Combine(stage, "data"));
        foreach (var folder in source.Directories) PrivateDirectory.Secure(Inside(data, Path.Combine(data, folder)));
        var copied = new List<FileEntry>();
        foreach (var item in source.Files)
        {
            ct.ThrowIfCancellationRequested(); var from = Inside(root, Path.Combine(root, item.Path)); var to = Inside(data, Path.Combine(data, item.Path));
            await capacity.WithWriteAsync(item.Size, async () =>
            {
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous | FileOptions.WriteThrough };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                await using (var target = new FileStream(to, options))
                {
                    if (!archives.ContainsKey(item.Path)) _ = await ReadFileAsync(from, target, ct).ConfigureAwait(false);
                    await target.FlushAsync(ct).ConfigureAwait(false); target.Flush(true);
                }
                if (archives.TryGetValue(item.Path, out var archive))
                {
                    using (var origin = OpenArchive(from, true)) using (var destination = OpenArchive(to, false)) origin.BackupDatabase(destination);
                    using (var verify = OpenArchive(to, true)) if (ArchiveDigest(verify, archive.Kind, ct) != archive) throw new InvalidDataException("Snapshot changed an indexed receipt.");
                    using var flushed = new FileStream(to, FileMode.Open, FileAccess.ReadWrite, FileShare.None); flushed.Flush(true);
                }
                return true;
            }, ct).ConfigureAwait(false);
            var file = new FileEntry(item.Path, new FileInfo(to).Length, await HashAsync(to, ct).ConfigureAwait(false));
            if (!archives.ContainsKey(item.Path) && file != item) throw new InvalidDataException("Snapshot bytes differ from source."); copied.Add(file);
        }
        var after = await InventoryAsync(root, true, ct).ConfigureAwait(false);
        if (!source.Files.SequenceEqual(after.Files) || !source.Directories.SequenceEqual(after.Directories) || !await lease.OwnsAsync(ct).ConfigureAwait(false)) throw new InvalidDataException("Source changed during snapshot.");
        foreach (var folder in source.Directories.OrderByDescending(value => value.Length)) NativeFileSystem.FlushDirectory(Inside(data, Path.Combine(data, folder)));
        var manifest = new { schema = 1, complete = true, sourceDirectory = root, restoreNamespace = "original-path-only", files = copied, directories = source.Directories, archives, attachments };
        var manifestOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous | FileOptions.WriteThrough };
        if (!OperatingSystem.IsWindows()) manifestOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        await using (var output = new FileStream(Path.Combine(stage, "manifest.json"), manifestOptions)) { await JsonSerializer.SerializeAsync(output, manifest, ApiJson.Wire, ct).ConfigureAwait(false); await output.FlushAsync(ct).ConfigureAwait(false); output.Flush(true); }
        NativeFileSystem.FlushDirectory(data); NativeFileSystem.FlushDirectory(stage);
        ct.ThrowIfCancellationRequested(); if (!await lease.OwnsAsync(ct).ConfigureAwait(false)) throw new InvalidDataException("Snapshot lost its owner before publication.");
        var targetDirectory = Inside(backups, Path.Combine(backups, id)); Directory.Move(stage, targetDirectory); NativeFileSystem.FlushDirectory(backups);
        return new(targetDirectory, copied.Count, archives.Count, copied.Aggregate(BigInteger.Zero, (sum, file) => sum + file.Size).ToString(CultureInfo.InvariantCulture), attachments);
    }
}
