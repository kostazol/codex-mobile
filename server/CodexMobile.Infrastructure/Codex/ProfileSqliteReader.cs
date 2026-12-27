using System.Diagnostics;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Media;
using Microsoft.Data.Sqlite;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>One read-only transaction in an existing database under the active profile.</summary>
internal static class ProfileSqliteReader
{
    internal static async Task<T> ReadAsync<T>(string root, string path, Func<SqliteCommand, T> read,
        CancellationToken ct, int budgetMs = 1000, int? instructionLimit = null)
    {
        ct.ThrowIfCancellationRequested();
        root = Path.TrimEndingDirectorySeparator(root);
        if (!Path.IsPathFullyQualified(root) || !Path.IsPathFullyQualified(path) ||
            !HistoricalMediaReader.SafeLocalPath(path) || !HistoricalMediaReader.Inside(root, path))
            throw new IOException("Invalid profile database path.");
        using var file = StableMediaFile.Open(root, path, requireSingleLink: true);
        var header = new byte[20];
        if (await file.ReadAtAsync(header, 0, ct).ConfigureAwait(false) != header.Length ||
            !header.AsSpan(0, 16).SequenceEqual("SQLite format 3\0"u8) || header[18] != header[19] || header[18] is not (1 or 2))
            throw new IOException("Unsupported profile database format.");

        // Even a read-only open can create missing WAL files. Require the existing pair
        // and keep both identities pinned. An immutable connection would miss live commits.
        var live = header[18] == 2;
        RejectSidecar(path + "-journal");
        if (!live) { RejectSidecar(path + "-wal"); RejectSidecar(path + "-shm"); }
        using var wal = live ? StableMediaFile.Open(root, path + "-wal", requireSingleLink: true) : null;
        using var shm = live ? StableMediaFile.Open(root, path + "-shm", requireSingleLink: true) : null;
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = new Uri(path).AbsoluteUri + "?mode=ro&readonly_shm=1",
            Mode = SqliteOpenMode.ReadOnly, Pooling = false, Cache = SqliteCacheMode.Private, DefaultTimeout = 1
        }.ToString());
        db.Open();
        db.EnableExtensions(false);
        SQLitePCL.raw.sqlite3_limit(db.Handle!, SQLitePCL.raw.SQLITE_LIMIT_LENGTH, 1024 * 1024);
        var start = Stopwatch.GetTimestamp();
        var remaining = instructionLimit.GetValueOrDefault();
        SQLitePCL.raw.sqlite3_progress_handler(db.Handle!, 1000, _ =>
            ct.IsCancellationRequested || Stopwatch.GetElapsedTime(start).TotalMilliseconds > budgetMs ||
            instructionLimit.HasValue && (remaining -= 1000) <= 0 ? 1 : 0, null);
        try
        {
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA query_only=ON; PRAGMA trusted_schema=OFF; PRAGMA temp_store=MEMORY;";
            command.ExecuteNonQuery();
            using var transaction = db.BeginTransaction(deferred: true);
            command.Transaction = transaction;
            var result = read(command);
            ct.ThrowIfCancellationRequested();
            file.RequireSameObject();
            wal?.RequireSameObject();
            shm?.RequireSameObject();
            transaction.Commit();
            return result;
        }
        catch (SqliteException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        finally { SQLitePCL.raw.sqlite3_progress_handler(db.Handle!, 0, null, null); }
    }

    private static void RejectSidecar(string path)
    {
        if (Path.Exists(path) || new FileInfo(path).LinkTarget is not null) throw new IOException("Unexpected database sidecar.");
    }
}
