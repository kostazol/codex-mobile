using System.Diagnostics;
using System.Text.Json;
using CodexMobile.Infrastructure.Media;
using Microsoft.Data.Sqlite;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Reads one consistent slice of the current local Desktop profile without starting Desktop.</summary>
internal static class DesktopProfileState
{
    internal const string LegacyFile = ".codex-global-state.json";
    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 128 };
    private static readonly string[] ProjectKeys =
    [
        "local-projects", "thread-project-assignments", "thread-project-membership-host-ids",
        "projectless-thread-ids", "app-server-project-id-by-legacy-project-id-by-host",
        "electron-renderer-content-owner", "electron-account-renderer-state-v1"
    ];

    internal static async Task<JsonElement> ReadAsync(string file, bool queue, int maximumBytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var root = Path.GetDirectoryName(file)!;
        var database = Path.ChangeExtension(file, ".sqlite");
        // A migration leaves the old JSON in place. Never mix generations or use it
        // to recover from a database error, particularly when checking an empty queue.
        if (HasDatabase(database))
            return await ReadDatabaseAsync(root, database, queue, maximumBytes, ct).ConfigureAwait(false);

        using var handle = StableMediaFile.Open(root, file);
        var bytes = await handle.ReadAsync(maximumBytes, ct).ConfigureAwait(false);
        if (HasDatabase(database)) return await ReadDatabaseAsync(root, database, queue, maximumBytes, ct).ConfigureAwait(false);
        using var document = JsonDocument.Parse(bytes, Options);
        return queue ? Queue(document.RootElement) : document.RootElement.Clone();
    }

    private static JsonElement Queue(JsonElement profile)
    {
        if (profile.ValueKind == JsonValueKind.Null) throw new InvalidDataException("Invalid Desktop queue state.");
        var value = NativeReadJson.Field(profile, "queued-follow-ups");
        return value.ValueKind == JsonValueKind.Undefined ? default : value.Clone();
    }

    private static bool HasDatabase(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
    }

    private static async Task<JsonElement> ReadDatabaseAsync(string root, string path, bool queue, int maximumBytes, CancellationToken ct)
    {
        using var file = StableMediaFile.Open(root, path);
        // A read-only SQLite connection can create WAL sidecars. Check the actual
        // rollback-journal format before letting SQLite open the file.
        var header = new byte[20];
        if (await file.ReadAtAsync(header, 0, ct).ConfigureAwait(false) != header.Length ||
            !header.AsSpan(0, 16).SequenceEqual("SQLite format 3\0"u8) || header[18] != 1 || header[19] != 1)
            throw new InvalidDataException("Unsupported Desktop database format.");
        foreach (var suffix in new[] { "-journal", "-wal", "-shm" })
            if (new FileInfo(path + suffix).LinkTarget is not null) throw new InvalidDataException("Linked Desktop journal.");

        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, Cache = SqliteCacheMode.Private, DefaultTimeout = 1
        }.ToString());
        try
        {
            db.Open();
            db.EnableExtensions(false);
            var start = Stopwatch.GetTimestamp();
            SQLitePCL.raw.sqlite3_progress_handler(db.Handle!, 1000, _ =>
                ct.IsCancellationRequested || Stopwatch.GetElapsedTime(start) > TimeSpan.FromSeconds(1) ? 1 : 0, null);
            using var setup = db.CreateCommand();
            setup.CommandText = "PRAGMA query_only=ON; PRAGMA trusted_schema=OFF;";
            setup.ExecuteNonQuery();
            using var transaction = db.BeginTransaction(deferred: true);
            setup.Transaction = transaction;
            setup.CommandText = "PRAGMA user_version";
            if (setup.ExecuteScalar() is not 1L) throw new InvalidDataException("Unsupported Desktop settings version.");
            setup.CommandText = "SELECT type FROM sqlite_schema WHERE name='settings'";
            if (setup.ExecuteScalar() is not "table") throw new InvalidDataException("Missing Desktop settings table.");
            var snapshot = ReadSettings(db, transaction, queue, maximumBytes, ct);
            // SQLite may have waited for a writer between header inspection and
            // the first SELECT. Check the file identity inside the locked snapshot.
            file.RequireSameObject();
            transaction.Commit();
            return snapshot;
        }
        catch (SqliteException error)
        {
            ct.ThrowIfCancellationRequested();
            throw new IOException("Desktop settings could not be read.", error);
        }
        finally { if (db.Handle is not null) SQLitePCL.raw.sqlite3_progress_handler(db.Handle, 0, null, null); }
    }

    private static JsonElement ReadSettings(SqliteConnection db, SqliteTransaction transaction, bool queue, int remaining, CancellationToken ct)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT typeof(value), length(CAST(value AS BLOB)), value FROM settings
            WHERE scope=$scope AND key=$key LIMIT 2
            """;
        var scope = command.Parameters.Add("$scope", SqliteType.Text);
        var key = command.Parameters.Add("$key", SqliteType.Text);
        if (queue)
        {
            return Read("global", "queued-follow-ups") is { ValueKind: JsonValueKind.Object } pending
                ? pending : throw new InvalidDataException("Desktop queue state is unavailable.");
        }
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var name in ProjectKeys)
            if (Read("global", name) is { } value) fields.Add(name, value);
        if (fields.TryGetValue("electron-renderer-content-owner", out var marker))
        {
            if (marker.ValueKind != JsonValueKind.String || marker.GetString() is not { Length: > 0 and <= 128 } owner)
                throw new InvalidDataException("Invalid Desktop owner.");
            var name = "electron-owner-atoms:" + owner;
            fields[name] = Identity(name);
        }
        if (fields.ContainsKey("electron-account-renderer-state-v1")) fields["electron-persisted-atom-state"] = Identity("atom");
        return JsonSerializer.SerializeToElement(fields);

        JsonElement Identity(string name) => Read(name, "local-document-identity") is { } value
            ? JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement> { ["local-document-identity"] = value })
            : JsonSerializer.SerializeToElement(new { });

        JsonElement? Read(string section, string name)
        {
            ct.ThrowIfCancellationRequested();
            scope.Value = section;
            key.Value = name;
            using var row = command.ExecuteReader();
            if (!row.Read()) return null;
            if (row.GetString(0) != "text" || row.GetInt64(1) > remaining)
                throw new InvalidDataException("Invalid or oversized Desktop setting.");
            remaining -= row.GetInt32(1);
            using var document = JsonDocument.Parse(row.GetString(2), Options);
            if (row.Read()) throw new InvalidDataException("Duplicate Desktop setting.");
            return document.RootElement.Clone();
        }
    }
}
