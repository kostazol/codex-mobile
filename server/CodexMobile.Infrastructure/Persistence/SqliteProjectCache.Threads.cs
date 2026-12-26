using System.Text;
using System.Text.Json;
using CodexMobile.Infrastructure.Codex;
using Microsoft.Data.Sqlite;

namespace CodexMobile.Infrastructure.Persistence;

public sealed partial class SqliteProjectCache
{
    private const long Day = 86400000;
    // The full scan sees every row together. Keep its age once per profile so a repeat
    // scan does not rewrite every title or expire old but still active chats.
    private const string ThreadSchema = """
        CREATE TABLE thread_catalogs (
            profile INTEGER PRIMARY KEY REFERENCES profiles ON DELETE CASCADE, seen INTEGER NOT NULL
        ) STRICT;
        CREATE TABLE threads (
            profile INTEGER NOT NULL REFERENCES thread_catalogs ON DELETE CASCADE,
            id TEXT NOT NULL, name TEXT, created REAL NOT NULL, updated REAL NOT NULL,
            native_project TEXT, native_none INTEGER NOT NULL CHECK(native_none IN (0,1)),
            source TEXT NOT NULL CHECK(source IN ('cli','vscode','appServer')), automation TEXT,
            UNIQUE(profile,id)
        ) STRICT;
        CREATE INDEX thread_updated ON threads(profile,updated DESC,id);
        """;

    internal static IEnumerable<CachedThread> Newest(CachedThread[] threads) => threads.Length <= MaxThreads
        ? threads : threads.OrderByDescending(row => row.UpdatedAt).ThenBy(row => row.Id, StringComparer.Ordinal).Take(MaxThreads);

    private static bool Valid(CachedThread row) => NativeReadJson.Identifier(row.Id) &&
        double.IsFinite(row.CreatedAt) && double.IsFinite(row.UpdatedAt) &&
        (row.NativeProjectId is null || !row.NativeNone && NativeReadJson.Identifier(row.NativeProjectId)) &&
        row.Source is "cli" or "vscode" or "appServer";

    private static CachedThread[] PrepareThreads(CachedThread[] threads, string[] deleted)
    {
        var excluded = deleted.ToHashSet(StringComparer.Ordinal);
        var rows = Newest(threads).Where(row => !excluded.Contains(row.Id)).ToArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        long bytes = 0;
        foreach (var row in rows)
        {
            // Metadata is optional. Reject a bad or oversized snapshot without blocking
            // valid project updates, and never truncate the names used for search.
            if (!Valid(row) || !ids.Add(row.Id)) return [];
            bytes += Encoding.UTF8.GetByteCount(row.Name ?? "") + Encoding.UTF8.GetByteCount(row.AutomationName ?? "");
            if (bytes > Pages * PageSize) return [];
        }
        return rows;
    }

    private static void DeleteThreads(SqliteCommand command, long profile, IEnumerable<string> ids) =>
        Execute(command, "DELETE FROM threads WHERE profile=$0 AND id IN (SELECT value FROM json_each($1))",
            profile, JsonSerializer.Serialize(ids));

    private static void ReplaceThreads(SqliteCommand command, long profile, CachedThread[] threads, long now)
    {
        if (threads.Length == 0)
        {
            Execute(command, "DELETE FROM thread_catalogs WHERE profile=$0", profile);
            return;
        }
        var previous = ReadThreads(command, profile).ToDictionary(row => row.Id, StringComparer.Ordinal);
        var changes = new List<CachedThread>();
        foreach (var row in threads)
            if (!previous.Remove(row.Id, out var saved) || saved != row) changes.Add(row);

        var changed = changes.Count > 0 || previous.Count > 0;
        Execute(command, """
            INSERT INTO thread_catalogs(profile,seen) VALUES($0,$1)
            ON CONFLICT(profile) DO UPDATE SET seen=excluded.seen WHERE seen <= $2
            """, profile, now, changed ? now : now - Day);
        if (!changed) return;
        Execute(command, "UPDATE profiles SET touched=$1 WHERE profile=$0 AND touched<$1", profile, now);
        if (previous.Count > 0) DeleteThreads(command, profile, previous.Keys);
        if (changes.Count == 0) return;

        // Make room for this profile before inserting. The remaining profiles share
        // the residual budget and keep their most recently updated rows.
        Execute(command, """
            DELETE FROM threads WHERE rowid IN (
                SELECT rowid FROM threads WHERE profile<>$0 ORDER BY updated DESC,rowid DESC LIMIT -1 OFFSET $1
            )
            """, profile, MaxThreads - threads.Length);
        foreach (var row in changes)
            Execute(command, """
                INSERT INTO threads(profile,id,name,created,updated,native_project,native_none,source,automation)
                VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8)
                ON CONFLICT(profile,id) DO UPDATE SET name=excluded.name,created=excluded.created,updated=excluded.updated,
                    native_project=excluded.native_project,native_none=excluded.native_none,source=excluded.source,
                    automation=excluded.automation
                """, profile, row.Id, row.Name, row.CreatedAt, row.UpdatedAt, row.NativeProjectId, row.NativeNone,
                row.Source, row.AutomationName);
    }

    private static CachedThread[] ReadThreads(SqliteCommand command, long profile)
    {
        Bind(command, """
            SELECT id,name,created,updated,native_project,native_none,source,automation
            FROM threads WHERE profile=$0 ORDER BY updated DESC,id
            """, profile);
        var rows = new List<CachedThread>();
        using (var reader = command.ExecuteReader())
        {
            while (true)
            {
                if (!reader.Read()) return rows.ToArray();
                var row = new CachedThread(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.GetDouble(2), reader.GetDouble(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetBoolean(5), reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7));
                if (!Valid(row) || rows.Count >= MaxThreads) break;
                rows.Add(row);
            }
        }
        // A bad title record does not invalidate independent membership evidence.
        Execute(command, "DELETE FROM thread_catalogs WHERE profile=$0", profile);
        return [];
    }
}
