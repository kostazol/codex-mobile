using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Storage;
using Microsoft.Data.Sqlite;

namespace CodexMobile.Infrastructure.Persistence;

/// <summary>One coalesced read-only metadata worker. No store migration or native RPC.</summary>
public sealed class StorageIndexReader(IPrivateDocuments documents, string directory, TimeProvider? time = null) : IStorageIndexesReader
{
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly object gate = new();
    private Task<StorageIndexes>? active;
    private bool closed;
    public Task<StorageIndexes> ReadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); Task<StorageIndexes> task;
        lock (gate)
        {
            if (closed) throw new ApiFault(503, "server_closing", "Storage diagnostics are stopping.", true);
            if (active is not null) task = active;
            else
            {
                task = active = Task.Run(ReadCore);
                _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) if (ReferenceEquals(active, done)) active = null; }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        return task.WaitAsync(cancellationToken);
    }
    public ValueTask DisposeAsync() { lock (gate) { closed = true; return new(active ?? Task.CompletedTask); } }
    private static StorageIndexReport Unknown(string reason = "unreadable_metadata") => new(false, null, null, null, Reason: reason);
    private static bool Object(JsonElement value) => value.ValueKind == JsonValueKind.Object;
    private static JsonElement Field(JsonElement value, string name) => Object(value) && value.TryGetProperty(name, out var found) ? found : default;
    private static bool Is(JsonElement value, string text) => value.ValueKind == JsonValueKind.String && value.Deserialize<string>(ApiJson.Wire) == text;
    private static bool Number(JsonElement value, long expected) => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && number == expected;
    private static bool Nonnegative(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number) && number >= 0 && number <= StorageCapacity.MaximumSafeInteger && Math.Truncate(number) == number;
    private static long Integer(JsonElement value) => checked((long)value.GetDouble());
    private static bool Truthy(JsonElement value) => value.ValueKind switch { JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.False => false, JsonValueKind.Number => value.GetDouble() != 0, JsonValueKind.String => value.Deserialize<string>(ApiJson.Wire)!.Length != 0, _ => true };
    internal static IEnumerable<JsonElement> Values(JsonElement value)
    {
        // JSON.parse keeps the final value of duplicate keys. Decode only the
        // key, preserving lone UTF-16 without projecting private payload bodies.
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            var raw = property.ToString(); var end = 1;
            for (; end < raw.Length; end++) { if (raw[end] == '\\') end++; else if (raw[end] == '"') break; }
            fields[JsonSerializer.Deserialize<string>(raw[..(end + 1)], ApiJson.Wire)!] = property.Value;
        }
        return fields.Values;
    }
    private static long Clamp(BigInteger value) => value > StorageCapacity.MaximumSafeInteger ? StorageCapacity.MaximumSafeInteger : (long)value;
    private async Task<(JsonDocument Document, int Bytes)?> Json(string name)
    {
        var bytes = await documents.ReadAsync(name, 32 * 1024 * 1024).ConfigureAwait(false); if (bytes is null) return null;
        var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 128 }); if (!Object(doc.RootElement)) { doc.Dispose(); throw new InvalidDataException(); }
        return (doc, bytes.Length);
    }
    private async Task<StorageIndexes> ReadCore()
    {
        try
        {
            var operations = await Journal("operations").ConfigureAwait(false); var branches = await Journal("branches").ConfigureAwait(false); var uploads = await Uploads().ConfigureAwait(false); var claims = await Claims().ConfigureAwait(false);
            return new(clock.GetUtcNow().ToUnixTimeMilliseconds(), new(operations, branches), uploads, claims);
        }
        catch { var missing = Unknown("diagnostics_unavailable"); return new(clock.GetUtcNow().ToUnixTimeMilliseconds(), new(missing, missing), missing, missing); }
    }
    private async Task<StorageIndexReport> Journal(string kind)
    {
        try
        {
            var loaded = await Json(kind + ".json").ConfigureAwait(false); using var document = loaded?.Document; var data = document?.RootElement ?? default;
            if (document is not null && !Number(Field(data, "schema"), 1) && !(Number(Field(data, "schema"), 2) && Number(Field(data, "archive"), 1))) return Unknown();
            long count = 0, unknown = 0;
            if (document is not null)
            {
                var rows = Field(data, "rows"); if (!Object(rows)) return Unknown();
                foreach (var row in Values(rows))
                {
                    var result = Field(row, "result"); var status = Field(result, "status");
                    if (!Object(row) || !Object(result) || !Is(status, "accepted") && !Is(status, "uncertain")) return Unknown();
                    count++; if (!Truthy(Field(row, "failure")) && Is(status, "uncertain")) unknown++;
                }
            }
            var report = new StorageIndexReport(true, loaded?.Bytes ?? 0, new() { ["hotRecords"] = count, ["hotUnknownRecords"] = unknown }, null);
            var referenced = Number(Field(data, "schema"), 2); var file = Path.Combine(directory, kind + ".archive.sqlite");
            PrivateDirectory.RejectLinks(directory); var info = new FileInfo(file);
            if (!info.Exists && info.LinkTarget is null && !Directory.Exists(file) && !referenced) return report;
            var archive = new StorageArchiveReport(false, referenced, null, info.Exists && (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0 ? Clamp(info.Length) : null);
            try { archive = archive with { Records = ArchiveCount(file, kind), Available = true }; }
            catch { return report with { Available = false, Reason = "archive_unavailable", Archive = archive }; }
            return report with { Archive = archive };
        }
        catch { return Unknown(); }
    }
    private static long ArchiveCount(string file, string kind)
    {
        PrivateDirectory.RejectLinks(Path.GetDirectoryName(file)!);
        foreach (var suffix in new[] { "", "-journal", "-wal", "-shm" })
        {
            var info = new FileInfo(file + suffix);
            if (info.LinkTarget is not null || Directory.Exists(info.FullName) || info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked archive metadata.");
        }
        if (!File.Exists(file)) throw new IOException("Missing required archive.");
        // Even a read-only SQLite connection may create WAL/SHM sidecars.
        // Only the existing DELETE-format archives are supported; reject WAL
        // before opening SQLite rather than letting diagnostics alter its files.
        using (var header = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            Span<byte> bytes = stackalloc byte[20]; header.ReadExactly(bytes);
            if (!bytes[..16].SequenceEqual("SQLite format 3\0"u8) || bytes[18] != 1 || bytes[19] != 1) throw new InvalidDataException("Unsupported archive journal mode.");
        }
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadOnly, Pooling = false, Cache = SqliteCacheMode.Private, DefaultTimeout = 1 }.ToString());
        connection.Open(); connection.EnableExtensions(false); var started = Stopwatch.GetTimestamp();
        // The pinned provider's Cancel() is a no-op. Bound VM execution rather
        // than merely timing out an await while a SQLite scan keeps running.
        SQLitePCL.raw.sqlite3_progress_handler(connection.Handle!, 1000, _ => Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(5) ? 1 : 0, null);
        try
        {
            using var setup = connection.CreateCommand(); setup.CommandText = "PRAGMA busy_timeout=1000; PRAGMA query_only=ON; PRAGMA trusted_schema=OFF"; setup.ExecuteNonQuery();
            object? Scalar(string sql) { using var command = connection.CreateCommand(); command.CommandText = sql; return command.ExecuteScalar(); }
            if (Convert.ToInt64(Scalar("PRAGMA user_version")) != 1 || !Equals(Scalar("PRAGMA journal_mode"), "delete")) throw new InvalidDataException();
            using (var identity = connection.CreateCommand()) { identity.CommandText = "SELECT kind FROM metadata"; using var rows = identity.ExecuteReader(); if (!rows.Read() || rows.GetString(0) != kind || rows.Read()) throw new InvalidDataException(); }
            var count = Convert.ToInt64(Scalar("SELECT count(*) FROM receipts")); if (count is < 0 or > StorageCapacity.MaximumSafeInteger) throw new InvalidDataException(); return count;
        }
        finally { SQLitePCL.raw.sqlite3_progress_handler(connection.Handle!, 0, null, null); }
    }
    private async Task<StorageIndexReport> Uploads()
    {
        try
        {
            var loaded = await Json("uploads.json").ConfigureAwait(false); using var doc = loaded?.Document; var data = doc?.RootElement ?? default;
            if (doc is not null && !Number(Field(data, "schema"), 1) && !(Number(Field(data, "schema"), 2) && Number(Field(data, "maintenanceVersion"), 1))) return Unknown();
            long entries = 0, transfers = 0, plans = 0, retained = 0, pinned = 0, unknown = 0; BigInteger verified = 0, declared = 0;
            if (doc is not null)
            {
                var files = Field(data, "entries"); if (!Object(files)) return Unknown();
                foreach (var row in Values(files)) { var size = Field(Field(row, "data"), "size"); var pins = Field(row, "pins"); if (!Object(row) || !Object(Field(row, "data")) || !Nonnegative(size) || pins.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Array)) return Unknown(); entries++; verified += Integer(size); if (Truthy(Field(row, "retained"))) retained++; if (pins.ValueKind == JsonValueKind.Array && pins.GetArrayLength() > 0) pinned++; }
                var pending = Field(data, "transfers"); if (pending.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object)) return Unknown();
                if (Object(pending)) foreach (var row in Values(pending)) { var size = Field(row, "expectedSize"); if (!Object(row) || size.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) && !Nonnegative(size)) return Unknown(); transfers++; if (size.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) unknown++; else declared += Integer(size); }
                var garbage = Field(data, "garbage"); if (garbage.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object)) return Unknown(); if (Object(garbage)) plans = Values(garbage).Count();
            }
            return new(true, loaded?.Bytes ?? 0, new() { ["completedFiles"] = entries, ["incompleteTransfers"] = transfers, ["deletionPlans"] = plans, ["retainedFiles"] = retained, ["pinnedFiles"] = pinned, ["verifiedBytes"] = Clamp(verified), ["declaredPendingBytes"] = Clamp(declared), ["unknownTransferSizes"] = unknown }, null, verified > StorageCapacity.MaximumSafeInteger || declared > StorageCapacity.MaximumSafeInteger);
        }
        catch { return Unknown(); }
    }
    private async Task<StorageIndexReport> Claims()
    {
        try
        {
            var loaded = await Json("queue-claims.json").ConfigureAwait(false); using var doc = loaded?.Document; var data = doc?.RootElement ?? default; long count = 0, uncertain = 0, receipts = 0;
            if (doc is not null)
            {
                var rows = Field(data, "rows"); var saved = Field(data, "receipts"); if (!Number(Field(data, "schema"), 1) || !Object(rows) || saved.ValueKind != JsonValueKind.Array) return Unknown(); receipts = saved.GetArrayLength();
                foreach (var row in Values(rows)) { var stage = Field(row, "stage"); if (!Object(row) || !Is(stage, "reserved") && !Is(stage, "claimed") && !Is(stage, "recoverable") && !Is(stage, "uncertain")) return Unknown(); count++; if (Is(stage, "uncertain")) uncertain++; }
            }
            return new(true, loaded?.Bytes ?? 0, new() { ["originals"] = count, ["uncertain"] = uncertain, ["receipts"] = receipts }, null);
        }
        catch { return Unknown(); }
    }
}
