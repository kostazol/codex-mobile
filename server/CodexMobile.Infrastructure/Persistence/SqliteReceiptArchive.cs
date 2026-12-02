using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;
using Microsoft.Data.Sqlite;

namespace CodexMobile.Infrastructure.Persistence;

/// <summary>Legacy schema-one SQLite archive. Connections close before acknowledging each request.</summary>
public sealed class SqliteReceiptArchive : IReceiptArchive
{
    private readonly string file, kind;
    private readonly SemaphoreSlim serial = new(1, 1), admission = new(64, 64);
    private bool closed;
    public SqliteReceiptArchive(string directory, string kind)
    {
        if (kind is not ("operations" or "branches")) throw new ArgumentException("Invalid receipt archive kind.", nameof(kind));
        this.kind = kind; file = Path.Combine(PrivateDirectory.Secure(directory), kind + ".archive.sqlite");
    }
    private void ValidateFiles()
    {
        PrivateDirectory.RejectLinks(Path.GetDirectoryName(file)!);
        foreach (var suffix in new[] { "", "-journal", "-wal", "-shm" })
        {
            var item = new FileInfo(file + suffix);
            if (item.LinkTarget is not null || item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0 || Directory.Exists(item.FullName))
                throw new IOException("Linked or invalid receipt archive files are not allowed.");
        }
    }
    private async Task<T> ExecuteAsync<T>(bool required, Func<SqliteConnection, T> action, CancellationToken cancellationToken)
    {
        if (!await admission.WaitAsync(0, cancellationToken).ConfigureAwait(false)) throw new IOException("The receipt archive is busy.");
        try
        {
            await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (closed) throw new ObjectDisposedException(nameof(SqliteReceiptArchive));
                return await Task.Run(() =>
                {
                    cancellationToken.ThrowIfCancellationRequested(); ValidateFiles();
                    var exists = File.Exists(file);
                    if (required && !exists) throw new IOException("A required receipt archive is missing.");
                    if (!exists)
                    {
                        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
                        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                        using var created = new FileStream(file, options); created.Flush(true);
                    }
                    using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                    {
                        DataSource = file, Mode = SqliteOpenMode.ReadWrite, Cache = SqliteCacheMode.Private, Pooling = false, DefaultTimeout = 5
                    }.ToString());
                    connection.Open(); connection.EnableExtensions(false);
                    using (var setup = connection.CreateCommand()) { setup.CommandText = "PRAGMA busy_timeout=5000; PRAGMA synchronous=FULL; PRAGMA trusted_schema=OFF"; setup.ExecuteNonQuery(); }
                    var version = Scalar(connection, "PRAGMA user_version");
                    if (Convert.ToInt64(version) == 0 && !required)
                    {
                        if (!Equals(Scalar(connection, "PRAGMA journal_mode=DELETE"), "delete")) throw new IOException("Unsafe receipt journal mode.");
                        using var transaction = connection.BeginTransaction();
                        using var initialize = connection.CreateCommand(); initialize.Transaction = transaction;
                        initialize.CommandText = "CREATE TABLE metadata(kind TEXT NOT NULL) STRICT; CREATE TABLE receipts(key TEXT PRIMARY KEY, value TEXT NOT NULL, digest TEXT NOT NULL) STRICT, WITHOUT ROWID; INSERT INTO metadata(kind) VALUES ($kind); PRAGMA user_version=1";
                        initialize.Parameters.AddWithValue("$kind", kind); initialize.ExecuteNonQuery(); transaction.Commit();
                        NativeFileSystem.FlushDirectory(Path.GetDirectoryName(file)!);
                    }
                    else if (Convert.ToInt64(version) != 1) throw new IOException("Unsupported receipt archive schema.");
                    if (!Equals(Scalar(connection, "PRAGMA journal_mode"), "delete") || Convert.ToInt64(Scalar(connection, "PRAGMA synchronous")) != 2)
                        throw new IOException("Unsafe receipt archive durability settings.");
                    using (var identity = connection.CreateCommand())
                    {
                        identity.CommandText = "SELECT kind FROM metadata";
                        using var reader = identity.ExecuteReader();
                        if (!reader.Read() || reader.GetString(0) != kind || reader.Read()) throw new IOException("Receipt archive belongs to another journal.");
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    return action(connection);
                }, cancellationToken).ConfigureAwait(false);
            }
            finally { serial.Release(); }
        }
        finally { admission.Release(); }
    }
    private static object? Scalar(SqliteConnection connection, string query)
    { using var command = connection.CreateCommand(); command.CommandText = query; return command.ExecuteScalar(); }
    private static string Checksum(string key, string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key + '\0' + value)));
    private static void Key(string value)
    { if (value.Length != 24 || value.Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f'))) throw new InvalidDataException("Invalid receipt archive key."); }

    public async Task VerifyAsync(CancellationToken cancellationToken = default) =>
        await ExecuteAsync(true, _ => true, cancellationToken).ConfigureAwait(false);
    public Task<JsonElement?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        Key(key);
        return ExecuteAsync<JsonElement?>(true, connection =>
        {
            using var command = connection.CreateCommand(); command.CommandText = "SELECT value,digest,length(CAST(value AS BLOB)) FROM receipts WHERE key=$key";
            command.Parameters.AddWithValue("$key", key); using var reader = command.ExecuteReader();
            if (!reader.Read()) return null;
            if (reader.GetInt64(2) > 1024 * 1024) throw new InvalidDataException("Receipt exceeds its read budget.");
            var value = reader.GetString(0); var digest = reader.GetString(1);
            var actual = Checksum(key, value);
            if (digest.Length != 64 || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(actual), Encoding.ASCII.GetBytes(digest)))
                throw new IOException("Receipt archive checksum mismatch.");
            using var document = JsonDocument.Parse(value); return document.RootElement.Clone();
        }, cancellationToken);
    }
    public async Task PutAsync(IReadOnlyDictionary<string, JsonElement> rows, bool required, CancellationToken cancellationToken = default)
    {
        if (rows.Count > 16384) throw new InvalidDataException("Receipt batch exceeds its bounded archive budget.");
        var totalBytes = 0L;
        var values = rows.Select(row =>
        {
            Key(row.Key);
            if (row.Value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid receipt archive row.");
            var value = LegacyJson.Stringify(row.Value);
            var bytes = Encoding.UTF8.GetByteCount(value); totalBytes += bytes;
            if (bytes > 1024 * 1024 || totalBytes > 16 * 1024 * 1024) throw new InvalidDataException("Receipt batch exceeds its archive budget.");
            return (row.Key, Value: value, Digest: Checksum(row.Key, value));
        }).ToArray();
        await ExecuteAsync(required, connection =>
        {
            using var transaction = connection.BeginTransaction();
            using var insert = connection.CreateCommand(); insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO receipts(key,value,digest) VALUES ($key,$value,$digest) ON CONFLICT(key) DO UPDATE SET value=excluded.value,digest=excluded.digest";
            var key = insert.Parameters.Add("$key", SqliteType.Text); var value = insert.Parameters.Add("$value", SqliteType.Text); var digest = insert.Parameters.Add("$digest", SqliteType.Text);
            foreach (var row in values) { cancellationToken.ThrowIfCancellationRequested(); key.Value = row.Key; value.Value = row.Value; digest.Value = row.Digest; insert.ExecuteNonQuery(); }
            transaction.Commit(); return true;
        }, cancellationToken).ConfigureAwait(false);
    }
    public async ValueTask DisposeAsync()
    {
        await serial.WaitAsync().ConfigureAwait(false);
        try { closed = true; } finally { serial.Release(); }
    }
}
