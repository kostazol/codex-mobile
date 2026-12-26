using System.Text;
using System.Text.Json;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Media;
using Microsoft.Data.Sqlite;

namespace CodexMobile.Infrastructure.Persistence;

public sealed record CachedProject(string Id, string Name, string? Alias, long VerifiedAt);
public sealed record CachedMembership(string ThreadId, string? ProjectId, string Source, long VerifiedAt, long SeenAt);
public sealed record CachedThread(string Id, string? Name, double CreatedAt, double UpdatedAt, string? NativeProjectId,
    bool NativeNone, string Source, string? AutomationName);
public sealed record CachedProjectState(CachedProject[] Projects, CachedMembership[] Assignments)
{
    public CachedThread[] Threads { get; init; } = [];
}

/// <summary>Disposable read evidence. The catalog worker serializes all access under the Bridge state lease.</summary>
public sealed partial class SqliteProjectCache(string stateDirectory)
{
    internal const string FileName = "project-membership-cache.sqlite";
    private static readonly string[] Suffixes = ["", "-journal", "-wal", "-shm"];
    private const long PageSize = 4096, Pages = 2048, ApplicationId = 0x434d5043; // CMPC
    private const int MaxProjects = 400;
    internal const int MaxProfiles = 4, MaxThreads = 10000;
    internal const long Retention = 90L * 86400000;
    private sealed class DamagedCache : Exception { }

    internal static bool IsCacheFile(string name) => Suffixes.Any(suffix => name == FileName + suffix);

    private const string Schema = """
        CREATE TABLE profiles (
            profile INTEGER PRIMARY KEY, digest TEXT NOT NULL UNIQUE, touched INTEGER NOT NULL
        ) STRICT;
        CREATE TABLE projects (
            project INTEGER PRIMARY KEY, profile INTEGER NOT NULL REFERENCES profiles ON DELETE CASCADE,
            id TEXT NOT NULL, name TEXT NOT NULL, alias TEXT, verified INTEGER NOT NULL, UNIQUE(profile,id)
        ) STRICT;
        CREATE TABLE memberships (
            profile INTEGER NOT NULL REFERENCES profiles ON DELETE CASCADE, thread TEXT NOT NULL,
            project INTEGER REFERENCES projects ON DELETE CASCADE,
            source TEXT NOT NULL CHECK(source IN ('profile','desktop','native')),
            verified INTEGER NOT NULL, seen INTEGER NOT NULL, UNIQUE(profile,thread)
        ) STRICT;
        CREATE INDEX membership_project ON memberships(project);
        CREATE INDEX membership_age ON memberships(seen);
        """;
    private static readonly string[] LegacyDefinitions = SplitSchema(Schema);
    private static readonly string[] Definitions = [.. LegacyDefinitions, .. SplitSchema(ThreadSchema)];
    private static string[] SplitSchema(string sql) => sql.ReplaceLineEndings("\n").Split(';',
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public CachedProjectState Load(string scope, long now) => Access(scope, now, create: false, read: true, null, [], []);

    /// <summary>A null catalog leaves projects untouched. A complete replacement cascades retired IDs.</summary>
    public void Apply(string scope, CachedProject[]? projects, CachedMembership[] upserts, string[] removed, long now,
        CachedProject[]? fallbackProjects = null, CachedThread[]? threads = null, string[]? deleted = null)
    {
        deleted ??= [];
        if ((projects ?? fallbackProjects) is { } catalog && (catalog.Length > MaxProjects || !catalog.All(Valid) ||
            catalog.DistinctBy(p => p.Id).Count() != catalog.Length) ||
            !upserts.All(Valid) || !removed.All(NativeReadJson.Identifier) || !deleted.All(NativeReadJson.Identifier))
            throw new InvalidDataException("Invalid project cache batch.");
        if (threads is not null) threads = PrepareThreads(threads, deleted);
        _ = Access(scope, now, projects is { Length: > 0 } || upserts.Length != 0 || threads is { Length: > 0 },
            false, projects, upserts, removed, fallbackProjects, threads, deleted);
    }

    private static bool Valid(CachedProject p) => NativeReadJson.Identifier(p.Id) && p.VerifiedAt >= 0 &&
        (p.Alias is null || NativeReadJson.Identifier(p.Alias)) && Encoding.UTF8.GetByteCount(p.Name) is > 0 and <= 160;
    private static bool Valid(CachedMembership m) => NativeReadJson.Identifier(m.ThreadId) && m.VerifiedAt >= 0 && m.SeenAt >= 0 &&
        (m.ProjectId is null || NativeReadJson.Identifier(m.ProjectId)) && m.Source is "profile" or "desktop" or "native";

    private static void CheckFiles(string root, string file)
    {
        PrivateDirectory.RejectLinks(root);
        foreach (var suffix in Suffixes)
        {
            var entry = new FileInfo(file + suffix);
            if (entry.LinkTarget is not null || Directory.Exists(entry.FullName))
                throw new IOException("Linked or invalid project cache file.");
            if (entry.Exists) { using var regular = StableMediaFile.Open(root, entry.FullName, requireSingleLink: true); }
        }
    }

    private CachedProjectState Access(string scope, long now, bool create, bool read, CachedProject[]? projects,
        CachedMembership[] upserts, string[] removed, CachedProject[]? fallbackProjects = null,
        CachedThread[]? threads = null, string[]? deleted = null)
    {
        if (scope.Length != 64 || !scope.All(char.IsAsciiHexDigitLower) || now < 0)
            throw new InvalidDataException("Invalid project cache scope or time.");
        var root = PrivateDirectory.Normalize(stateDirectory);
        var file = Path.Combine(root, FileName);
        var recovered = false;
        var discardCatalogs = false;
        while (true)
        {
            CheckFiles(root, file);
            if (!File.Exists(file) && !create) return new([], []);
            if (!Directory.Exists(root)) PrivateDirectory.Secure(root);
            try
            {
                using var handle = StableMediaFile.Open(root, file, create: create, requireSingleLink: true);
                if (handle.Length > Pages * PageSize) throw new DamagedCache();
                using var db = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = file, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
                    Cache = SqliteCacheMode.Private, DefaultTimeout = 1
                }.ToString());
                db.Open();
                db.EnableExtensions(false);
                using var command = db.CreateCommand();
                Initialize(command, read);
                using var transaction = db.BeginTransaction();
                command.Transaction = transaction;
                var cutoff = now - Retention;
                Execute(command, "DELETE FROM memberships WHERE seen <= $0; DELETE FROM profiles WHERE touched <= $0", cutoff);
                if (discardCatalogs) Execute(command, "DELETE FROM thread_catalogs");
                else Execute(command, "DELETE FROM thread_catalogs WHERE seen <= $0", cutoff);
                if (create)
                    Execute(command, """
                        INSERT INTO profiles(digest,touched) VALUES($0,$1)
                        ON CONFLICT(digest) DO UPDATE SET touched=excluded.touched WHERE touched <= $3;
                        DELETE FROM profiles WHERE profile IN (
                            SELECT profile FROM profiles WHERE digest<>$0 ORDER BY touched DESC, profile DESC LIMIT -1 OFFSET $2
                        )
                        """, scope, now, MaxProfiles - 1, projects is not null || upserts.Length > 0 ? now : now - Day);
                var result = new CachedProjectState([], []);
                if (Scalar(command, "SELECT profile FROM profiles WHERE digest=$0", scope) is long profile)
                {
                    // A point update can be the first write after eviction or recovery from a damaged database.
                    if (projects is null && fallbackProjects is { Length: > 0 } &&
                        Scalar(command, "SELECT 1 FROM projects WHERE profile=$0 LIMIT 1", profile) is null)
                        projects = fallbackProjects;
                    if (projects is not null) ReplaceProjects(command, profile, projects);
                    if (upserts.Length > 0) UpdateMemberships(command, profile, upserts, cutoff);
                    if (removed.Length > 0)
                        Execute(command, "DELETE FROM memberships WHERE profile=$0 AND thread IN (SELECT value FROM json_each($1))",
                            profile, JsonSerializer.Serialize(removed));
                    if (threads is not null) ReplaceThreads(command, profile, threads, now);
                    else if (deleted is { Length: > 0 }) DeleteThreads(command, profile, deleted);
                    if (read) result = Read(command, profile);
                }
                handle.RequireSameObject();
                // Every access has a private, unpooled connection. A scan that changed
                // no rows can release its lock without committing an empty write.
                if (Scalar(command, "SELECT total_changes()") is 0L) transaction.Rollback();
                else transaction.Commit();
                return result;
            }
            catch (SqliteException error) when (error.SqliteErrorCode == 13 && !read && !discardCatalogs)
            {
                // SQLITE_FULL rolls back the transaction. Retry membership changes without optional
                // title hints, first in the affected profile only, then across profiles if necessary.
                if (threads is { Length: > 0 }) threads = [];
                else discardCatalogs = true;
            }
            catch (Exception error) when (!recovered && error is DamagedCache or SqliteException { SqliteErrorCode: 11 or 26 })
            {
                recovered = true;
                // Only confirmed corruption / NOTADB. Busy, disk-full, permissions and path errors preserve the last commit.
                CheckFiles(root, file);
                foreach (var suffix in Suffixes)
                    if (File.Exists(file + suffix)) StableMediaFile.Remove(root, file + suffix);
            }
        }
    }

    private static void Initialize(SqliteCommand command, bool read)
    {
        Execute(command, """
            PRAGMA trusted_schema=OFF; PRAGMA temp_store=MEMORY; PRAGMA busy_timeout=1000;
            PRAGMA foreign_keys=ON; PRAGMA synchronous=FULL; PRAGMA secure_delete=ON
            """);
        if (Scalar(command, "PRAGMA application_id") is 0L && Scalar(command, "SELECT count(*) FROM sqlite_schema") is 0L)
        {
            Execute(command, $"PRAGMA page_size={PageSize}; PRAGMA auto_vacuum=FULL; PRAGMA journal_mode=DELETE");
            Execute(command, $"BEGIN; {Schema} {ThreadSchema} PRAGMA application_id={ApplicationId}; PRAGMA user_version=2; COMMIT");
        }
        if (Scalar(command, "PRAGMA application_id") is not ApplicationId)
            throw new IOException("Unrecognized database in the project cache location.");
        var version = Scalar(command, "PRAGMA user_version");
        if (version is not (1L or 2L) || Scalar(command, "PRAGMA page_size") is not PageSize ||
            Scalar(command, "PRAGMA auto_vacuum") is not 1L || Scalar(command, "PRAGMA journal_mode") is not "delete" ||
            Scalar(command, $"PRAGMA max_page_count={Pages}") is not Pages ||
            !SchemaMatches(command, version is 1L) ||
            (read || version is 1L) && (Scalar(command, "PRAGMA quick_check(1)") is not "ok" || Scalar(command, "PRAGMA foreign_key_check") is not null))
            throw new DamagedCache();
        if (version is 1L) Execute(command, $"BEGIN; {ThreadSchema} PRAGMA user_version=2; COMMIT");
    }

    private static bool SchemaMatches(SqliteCommand command, bool legacy)
    {
        // Check the owned definitions before queries rely on constraints, joins and cascades.
        Bind(command, "SELECT sql FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*' AND sql IS NOT NULL ORDER BY rowid");
        using var reader = command.ExecuteReader();
        foreach (var definition in legacy ? LegacyDefinitions : Definitions)
            if (!reader.Read() || reader.GetString(0).ReplaceLineEndings("\n") != definition) return false;
        return !reader.Read();
    }

    private static void ReplaceProjects(SqliteCommand command, long profile, CachedProject[] projects)
    {
        Execute(command, "DELETE FROM projects WHERE profile=$0 AND id NOT IN (SELECT value FROM json_each($1))",
            profile, JsonSerializer.Serialize(projects.Select(row => row.Id)));
        foreach (var row in projects)
            Execute(command, """
                INSERT INTO projects(profile,id,name,alias,verified) VALUES($0,$1,$2,$3,$4)
                ON CONFLICT(profile,id) DO UPDATE SET name=excluded.name,alias=excluded.alias,verified=excluded.verified
                """, profile, row.Id, row.Name, row.Alias, row.VerifiedAt);
    }

    private static void UpdateMemberships(SqliteCommand command, long profile, CachedMembership[] upserts, long cutoff)
    {
        // Keep SQLite's transient page demand bounded even for a whole replacement of the oldest 10,000 rows.
        foreach (var batch in upserts.Chunk(128))
        {
            foreach (var row in batch)
            {
                if (row.SeenAt <= cutoff) continue;
                var changed = Execute(command, """
                    INSERT INTO memberships(profile,thread,project,source,verified,seen)
                    SELECT $0,$1,p.project,$3,$4,$5 FROM (SELECT 1)
                    LEFT JOIN projects p ON p.profile=$0 AND p.id=$2 WHERE $2 IS NULL OR p.project IS NOT NULL
                    ON CONFLICT(profile,thread) DO UPDATE SET project=excluded.project,source=excluded.source,
                        verified=excluded.verified,seen=excluded.seen
                    """, profile, row.ThreadId, row.ProjectId, row.Source, row.VerifiedAt, row.SeenAt);
                // A move to a project retired in this same batch invalidates the previous link.
                if (changed == 0) Execute(command, "DELETE FROM memberships WHERE profile=$0 AND thread=$1", profile, row.ThreadId);
            }
            Execute(command, """
                DELETE FROM memberships WHERE rowid IN (
                    SELECT rowid FROM memberships ORDER BY seen, rowid LIMIT max((SELECT count(*) FROM memberships)-$0,0)
                )
                """, MaxThreads);
        }
    }

    private static CachedProjectState Read(SqliteCommand command, long profile)
    {
        var projects = new List<CachedProject>();
        var rows = new List<CachedMembership>();
        Bind(command, "SELECT id,name,alias,verified FROM projects WHERE profile=$0", profile);
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                var project = new CachedProject(reader.GetString(0), reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetInt64(3));
                if (!Valid(project) || projects.Count >= MaxProjects) throw new DamagedCache();
                projects.Add(project);
            }
        Bind(command, """
            SELECT m.thread,p.id,m.source,m.verified,m.seen,m.project FROM memberships m
            LEFT JOIN projects p ON p.project=m.project AND p.profile=m.profile WHERE m.profile=$0
            """, profile);
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                var row = new CachedMembership(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.GetString(2), reader.GetInt64(3), reader.GetInt64(4));
                if (!Valid(row) || reader.IsDBNull(1) != reader.IsDBNull(5) || rows.Count >= MaxThreads) throw new DamagedCache();
                rows.Add(row);
            }
        return new(projects.ToArray(), rows.ToArray()) { Threads = ReadThreads(command, profile) };
    }

    private static void Bind(SqliteCommand command, string sql, params object?[] values)
    {
        if (command.CommandText == sql)
        {
            for (var i = 0; i < values.Length; i++) command.Parameters[i].Value = values[i] ?? DBNull.Value;
            return;
        }
        command.Parameters.Clear();
        command.CommandText = sql;
        for (var i = 0; i < values.Length; i++) command.Parameters.AddWithValue("$" + i, values[i] ?? DBNull.Value);
    }

    private static int Execute(SqliteCommand command, string sql, params object?[] values)
    { Bind(command, sql, values); return command.ExecuteNonQuery(); }

    private static object? Scalar(SqliteCommand command, string sql, params object?[] values)
    { Bind(command, sql, values); return command.ExecuteScalar(); }
}
