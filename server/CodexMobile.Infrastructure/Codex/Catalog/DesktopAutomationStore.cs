using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Media;
using Microsoft.Data.Sqlite;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public sealed record DesktopAutomation(
    string Id, string Name, string Kind, string Status, string Rrule, string? ProjectId, string? TargetThreadId,
    string Environment, string? Model, string? ReasoningEffort, long? NextRunAt, long? LastRunAt, long UpdatedAt,
    int RunCount, string? Prompt = null, string? EnvironmentConfigPath = null, bool SupportedTarget = true)
{
    public override string ToString() => nameof(DesktopAutomation);
}

public sealed record DesktopAutomationRun(string ThreadId, string Status, long CreatedAt, string? Title)
{
    public override string ToString() => nameof(DesktopAutomationRun);
}

/// <summary>Reads profile-local schedules and their recorded runs in a single Desktop SQLite snapshot per request.</summary>
public sealed class DesktopAutomationStore(string profileHome)
{
    // An account, user or installation binding requires independent owner evidence.
    // The local profile alone can authorize only unbound rows on this PC.
    private const string Local = """
        a.account_id IS NULL AND a.user_id IS NULL AND a.installation_id IS NULL AND a.remote_host IS NULL
        """;
    private const string Summary = """
        a.id, a.name, a.kind, a.status, a.rrule, a.project_id, a.target_thread_id,
        a.execution_environment, a.model, a.reasoning_effort, a.next_run_at, a.last_run_at, a.updated_at,
        (SELECT count(*) FROM automation_runs AS r WHERE r.automation_id = a.id COLLATE BINARY),
        CASE WHEN a.kind = 'heartbeat' THEN a.target_thread_id IS NOT NULL
             WHEN a.target_thread_id IS NOT NULL THEN 0
             WHEN a.target_type = 'project' THEN a.project_id IS NOT NULL
             WHEN a.target_type = 'projectless' OR a.target_type IS NULL
             THEN a.project_id IS NULL AND a.cwds = '[]'
             ELSE 0 END
        """;
    private static ApiFault Unavailable() => new(503, "automations_unavailable",
        "Desktop scheduled tasks are unavailable. Check the desktop app and refresh.", true);

    public Task<DesktopAutomation[]> ListAsync(CancellationToken ct) => ReadAsync(command =>
    {
        command.CommandText = $"""
            SELECT {Summary} FROM automations AS a WHERE {Local}
            ORDER BY a.updated_at DESC, a.id COLLATE BINARY LIMIT 257
            """;
        using var rows = command.ExecuteReader();
        var result = new List<DesktopAutomation>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (rows.Read())
        {
            if (result.Count == 256) throw Unavailable();
            var task = Definition(rows);
            if (!seen.Add(task.Id)) throw Unavailable();
            result.Add(task);
        }
        return result.ToArray();
    }, ct);

    public Task<DesktopAutomation?> FindAsync(string id, CancellationToken ct) => ReadAsync<DesktopAutomation?>(command =>
    {
        command.CommandText = $"""
            SELECT {Summary}, a.prompt, a.local_environment_config_path
            FROM automations AS a WHERE {Local} AND a.id = $id COLLATE BINARY LIMIT 2
            """;
        command.Parameters.AddWithValue("$id", id);
        using var rows = command.ExecuteReader();
        if (!rows.Read()) return null;
        var result = Definition(rows) with
        {
            Prompt = Text(rows, 15, 65536) ?? throw Unavailable(),
            EnvironmentConfigPath = Text(rows, 16, 4096)
        };
        return rows.Read() ? throw Unavailable() : result;
    }, ct);

    public Task<DesktopAutomationRun[]> RunsAsync(string id, int offset, int limit, CancellationToken ct)
    {
        if (offset < 0 || limit is < 1 or > 256) throw ApiFault.InvalidRequest();
        return ReadAsync(command =>
        {
            command.CommandText = $"""
                SELECT r.thread_id, r.status, r.created_at, r.thread_title FROM automation_runs AS r
                JOIN automations AS a ON a.id = r.automation_id COLLATE BINARY
                WHERE {Local} AND a.id = $id COLLATE BINARY
                ORDER BY r.created_at DESC, r.thread_id COLLATE BINARY LIMIT $limit OFFSET $offset
                """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$limit", limit);
            command.Parameters.AddWithValue("$offset", offset);
            using var rows = command.ExecuteReader();
            var runs = new List<DesktopAutomationRun>();
            while (rows.Read())
                runs.Add(new(Identifier(rows, 0), Required(rows, 1, 128), Timestamp(rows, 2) ?? throw Unavailable(), Text(rows, 3, 4096)));
            return runs.ToArray();
        }, ct);
    }

    public Task<IReadOnlyDictionary<string, DesktopAutomation>> MembershipAsync(string[] threadIds, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var requested = threadIds.Distinct(StringComparer.Ordinal).Take(513).ToArray();
        if (requested.Length > 512 || requested.Any(id => !CatalogCodec.Identifier(id))) throw ApiFault.InvalidRequest();
        if (requested.Length == 0) return Task.FromResult<IReadOnlyDictionary<string, DesktopAutomation>>(new Dictionary<string, DesktopAutomation>());
        return ReadAsync<IReadOnlyDictionary<string, DesktopAutomation>>(command =>
        {
            // A target thread alone does not establish that Desktop recorded a run.
            command.CommandText = $"""
                SELECT {Summary}, m.thread_id FROM automation_runs AS m
                JOIN automations AS a ON a.id = m.automation_id COLLATE BINARY
                WHERE {Local} AND m.thread_id COLLATE BINARY IN (SELECT value FROM json_each($ids))
                """;
            command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(requested));
            using var rows = command.ExecuteReader();
            var matches = new Dictionary<string, DesktopAutomation>(StringComparer.Ordinal);
            while (rows.Read())
                if (!matches.TryAdd(Identifier(rows, 15), Definition(rows))) throw Unavailable();
            return matches;
        }, ct);
    }

    private static DesktopAutomation Definition(SqliteDataReader row) => new(
        Identifier(row, 0), Required(row, 1, 1024), Required(row, 2, 128), Required(row, 3, 128),
        Required(row, 4, 4096), Text(row, 5, 256), Text(row, 6, 128), Text(row, 7, 128) ?? "",
        Text(row, 8, 256), Text(row, 9, 128), Timestamp(row, 10), Timestamp(row, 11),
        Timestamp(row, 12) ?? throw Unavailable(), checked((int)row.GetInt64(13)), SupportedTarget: !row.IsDBNull(14) && row.GetInt64(14) == 1);

    private static string Identifier(SqliteDataReader row, int field)
    {
        var id = Required(row, field, 128);
        return CatalogCodec.Identifier(id) ? id : throw Unavailable();
    }

    private static string Required(SqliteDataReader row, int field, int maximum) =>
        Text(row, field, maximum) is { Length: > 0 } value ? value : throw Unavailable();

    private static string? Text(SqliteDataReader row, int field, int maximum)
    {
        if (row.IsDBNull(field)) return null;
        if (row.GetValue(field) is not string value || value.Contains('\0') || Encoding.UTF8.GetByteCount(value) > maximum)
            throw Unavailable();
        return value;
    }

    private static long? Timestamp(SqliteDataReader row, int field) => row.IsDBNull(field) ? null :
        row.GetValue(field) is long value and >= 0 and <= 253402300799999L ? value : throw Unavailable();

    private async Task<T> ReadAsync<T>(Func<SqliteCommand, T> read, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (!Path.IsPathFullyQualified(profileHome)) throw Unavailable();
            var root = Path.GetFullPath(profileHome);
            var path = Path.Combine(root, "sqlite", "codex.db");
            using var file = StableMediaFile.Open(root, path);
            var header = new byte[20];
            if (await file.ReadAtAsync(header, 0, ct).ConfigureAwait(false) != header.Length ||
                !header.AsSpan(0, 16).SequenceEqual("SQLite format 3\0"u8) || header[18] != header[19] || header[18] is not (1 or 2))
                throw Unavailable();

            // Even a read-only open can create missing WAL files. Require the existing pair
            // and keep both identities pinned. An immutable connection would miss live commits.
            var live = header[18] == 2;
            RejectSidecar(path + "-journal");
            if (!live) { RejectSidecar(path + "-wal"); RejectSidecar(path + "-shm"); }
            using var wal = live ? StableMediaFile.Open(root, path + "-wal") : null;
            using var shm = live ? StableMediaFile.Open(root, path + "-shm") : null;
            var uri = new Uri(path).AbsoluteUri + "?mode=ro&readonly_shm=1";
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = uri, Mode = SqliteOpenMode.ReadOnly, Pooling = false, Cache = SqliteCacheMode.Private, DefaultTimeout = 1
            }.ToString());
            db.Open();
            db.EnableExtensions(false);
            // Bound SQLite's allocations before a malformed value can reach the managed reader.
            SQLitePCL.raw.sqlite3_limit(db.Handle!, SQLitePCL.raw.SQLITE_LIMIT_LENGTH, 1024 * 1024);
            var start = Stopwatch.GetTimestamp();
            SQLitePCL.raw.sqlite3_progress_handler(db.Handle!, 1000, _ =>
                ct.IsCancellationRequested || Stopwatch.GetElapsedTime(start) > TimeSpan.FromSeconds(1) ? 1 : 0, null);
            try
            {
                using var command = db.CreateCommand();
                command.CommandText = "PRAGMA query_only=ON; PRAGMA trusted_schema=OFF; PRAGMA temp_store=MEMORY;";
                command.ExecuteNonQuery();
                using var transaction = db.BeginTransaction(deferred: true);
                command.Transaction = transaction;
                command.CommandText = "PRAGMA user_version";
                if (command.ExecuteScalar() is not 34L) throw Unavailable();
                command.CommandText = """
                    SELECT count(*) FROM pragma_table_list() WHERE schema='main' AND type='table'
                    AND name IN ('automations', 'automation_runs')
                    """;
                if (command.ExecuteScalar() is not 2L) throw Unavailable();
                var result = read(command);
                ct.ThrowIfCancellationRequested();
                file.RequireSameObject();
                wal?.RequireSameObject();
                shm?.RequireSameObject();
                transaction.Commit();
                return result;
            }
            finally { SQLitePCL.raw.sqlite3_progress_handler(db.Handle!, 0, null, null); }
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or
                                      NotSupportedException or ArgumentException or FormatException or OverflowException)
        {
            ct.ThrowIfCancellationRequested();
            throw Unavailable();
        }
    }

    private static void RejectSidecar(string path)
    {
        if (Path.Exists(path) || new FileInfo(path).LinkTarget is not null) throw Unavailable();
    }
}
