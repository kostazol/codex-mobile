using CodexMobile.Core.Push;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Infrastructure.Media;
using Microsoft.Data.Sqlite;

namespace CodexMobile.Infrastructure.Push;

/// <summary>The existing D1 logical schema in a private portable SQLite file.</summary>
public sealed class SqliteRelayStore : IRelayStore, IAsyncDisposable
{
    private readonly string directory, file;
    private readonly SemaphoreSlim serial = new(1, 1);
    private bool closed;
    public SqliteRelayStore(string directory)
    { this.directory = PrivateDirectory.Secure(directory); file = Path.Combine(this.directory, "push-relay.sqlite"); }
    private Task<T> Query<T>(string sql, Func<SqliteDataReader, T> read, CancellationToken ct, params object[] values) => QueryCore(sql, read, ct, false, values);
    private async Task<T> QueryCore<T>(string sql, Func<SqliteDataReader, T> read, CancellationToken ct, bool atomic, object[] values)
    {
        await serial.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(closed, this);
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested(); PrivateDirectory.RejectLinks(directory);
                foreach (var suffix in new[] { "", "-journal", "-wal", "-shm" })
                {
                    var item = new FileInfo(file + suffix);
                    if (item.LinkTarget is not null || item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0 || Directory.Exists(item.FullName)) throw new RelayStorageFailure();
                    // Reject FIFOs/devices before SQLite can block on them.
                    if (item.Exists) { using var regular = StableMediaFile.Open(directory, item.FullName); }
                }
                var created = !File.Exists(file);
                if (created)
                {
                    var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
                    if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    using var stream = new FileStream(file, options); stream.Flush(true);
                }
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadWrite, Pooling = false, Cache = SqliteCacheMode.Private, DefaultTimeout = 5 }.ToString());
                connection.Open(); connection.EnableExtensions(false);
                using (var setup = connection.CreateCommand())
                {
                    setup.CommandText = "PRAGMA busy_timeout=5000; PRAGMA synchronous=FULL; PRAGMA trusted_schema=OFF"; setup.ExecuteNonQuery();
                    setup.CommandText = "SELECT COUNT(*) FROM sqlite_schema WHERE name NOT GLOB 'sqlite_*'";
                    // A crash before the schema transaction may leave an empty
                    // file. Recover that case without changing existing user
                    // tables, views or indexes (the underscore is literal).
                    if (Convert.ToInt64(setup.ExecuteScalar()) == 0)
                    {
                        setup.CommandText = Schema; setup.ExecuteNonQuery(); NativeFileSystem.FlushDirectory(directory);
                    }
                    setup.CommandText = "PRAGMA journal_mode";
                    if (!Equals(setup.ExecuteScalar(), "delete")) throw new RelayStorageFailure();
                }
                ct.ThrowIfCancellationRequested();
                using var transaction = atomic ? connection.BeginTransaction() : null;
                using var command = connection.CreateCommand(); command.CommandText = sql; command.Transaction = transaction;
                for (var i = 0; i < values.Length; i++) command.Parameters.AddWithValue("$" + i, values[i]);
                T result; using (var reader = command.ExecuteReader()) result = read(reader);
                transaction?.Commit(); return result;
            }, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException) { throw new RelayStorageFailure(); }
        finally { serial.Release(); }
    }
    private static bool Drain(SqliteDataReader reader) { do { while (reader.Read()) { } } while (reader.NextResult()); return true; }
    private Task Run(string sql, CancellationToken ct, params object[] values) => Query(sql, Drain, ct, values);
    public Task<long> IncrementRateAsync(string id, long expires, CancellationToken ct) => Query("INSERT INTO limits(id,count,expires) VALUES ($0,1,$1) ON CONFLICT(id) DO UPDATE SET count=count+1 RETURNING count", reader => reader.Read() ? reader.GetInt64(0) : long.MaxValue, ct, id, expires);
    public Task<bool> ReserveRequestAsync(string id, long expires, CancellationToken ct) => Query("INSERT INTO requests(id,expires) VALUES ($0,$1) ON CONFLICT(id) DO NOTHING RETURNING id", reader => reader.Read(), ct, id, expires);
    public Task<RelayBinding?> BindingAsync(string id, string host, long cutoff, CancellationToken ct) => Query<RelayBinding?>("SELECT id,host,token,updated FROM bindings WHERE id=$0 AND host=$1 AND updated>$2", reader => reader.Read() ? new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3)) : null, ct, id, host, cutoff);
    public Task<long> BindingCountAsync(string host, CancellationToken ct) => Query("SELECT COUNT(*) FROM bindings WHERE host=$0", reader => reader.Read() ? reader.GetInt64(0) : 0, ct, host);
    public Task SetChallengeAsync(string id, string host, string token, string proof, long expires, CancellationToken ct) => Run("INSERT INTO challenges(id,host,token,proof,expires) VALUES ($0,$1,$2,$3,$4) ON CONFLICT(id) DO UPDATE SET token=excluded.token,proof=excluded.proof,expires=excluded.expires", ct, id, host, token, proof, expires);
    public Task<RelayChallenge?> ChallengeAsync(string id, string host, long now, CancellationToken ct) => Query<RelayChallenge?>("SELECT token,proof FROM challenges WHERE id=$0 AND host=$1 AND expires>$2", reader => reader.Read() ? new(reader.GetString(0), reader.GetString(1)) : null, ct, id, host, now);
    public Task<bool> ConfirmAsync(string id, string host, string proof, long now, CancellationToken ct) => Query("INSERT INTO bindings(id,host,token,updated) SELECT id,host,token,$0 FROM challenges WHERE id=$1 AND host=$2 AND proof=$3 AND expires>$0 AND (EXISTS(SELECT 1 FROM bindings WHERE id=$1) OR (SELECT COUNT(*) FROM bindings WHERE host=$2)<32) ON CONFLICT(id) DO UPDATE SET token=excluded.token,updated=excluded.updated RETURNING id", reader => reader.Read(), ct, now, id, host, proof);
    public Task RemoveChallengeAsync(string id, string proof, CancellationToken ct) => Run("DELETE FROM challenges WHERE id=$0 AND proof=$1", ct, id, proof);
    public Task RevokeAsync(string id, string host, CancellationToken ct) => QueryCore("DELETE FROM bindings WHERE id=$0 AND host=$1; DELETE FROM challenges WHERE id=$0 AND host=$1", Drain, ct, true, [id, host]);
    public Task<RelayDelivery?> DeliveryAsync(string id, CancellationToken ct) => Query<RelayDelivery?>("SELECT digest,state FROM deliveries WHERE id=$0", reader => reader.Read() ? new(reader.GetString(0), reader.GetString(1)) : null, ct, id);
    public Task<bool> ReserveDeliveryAsync(string id, string digest, long expires, CancellationToken ct) => Query("INSERT INTO deliveries(id,digest,state,expires) VALUES ($0,$1,'uncertain',$2) ON CONFLICT(id) DO NOTHING RETURNING id", reader => reader.Read(), ct, id, digest, expires);
    public Task RemoveBindingTokenAsync(string id, string token, CancellationToken ct) => Run("DELETE FROM bindings WHERE id=$0 AND token=$1", ct, id, token);
    public Task RemoveDeliveryAsync(string id, CancellationToken ct) => Run("DELETE FROM deliveries WHERE id=$0", ct, id);
    public Task AcceptDeliveryAsync(string id, CancellationToken ct) => Run("UPDATE deliveries SET state='accepted' WHERE id=$0", ct, id);
    public Task TouchBindingAsync(string id, string token, long now, CancellationToken ct) => Run("UPDATE bindings SET updated=$0 WHERE id=$1 AND token=$2", ct, now, id, token);
    public async Task SweepAsync(long now, CancellationToken ct)
    {
        foreach (var table in new[] { "challenges", "requests", "deliveries", "limits" }) await Run($"DELETE FROM {table} WHERE expires<=$0", ct, now).ConfigureAwait(false);
        await Run("DELETE FROM bindings WHERE updated<=$0", ct, now - 90L * 86400000).ConfigureAwait(false);
    }
    public async ValueTask DisposeAsync()
    { await serial.WaitAsync().ConfigureAwait(false); try { closed = true; } finally { serial.Release(); } }
    private const string Schema = """
        BEGIN IMMEDIATE;
        CREATE TABLE bindings (id TEXT PRIMARY KEY, host TEXT NOT NULL, token TEXT NOT NULL, updated INTEGER NOT NULL);
        CREATE INDEX bindings_host ON bindings(host);
        CREATE INDEX bindings_updated ON bindings(updated);
        CREATE TABLE challenges (id TEXT PRIMARY KEY, host TEXT NOT NULL, token TEXT NOT NULL, proof TEXT NOT NULL, expires INTEGER NOT NULL);
        CREATE INDEX challenges_expires ON challenges(expires);
        CREATE TABLE requests (id TEXT PRIMARY KEY, expires INTEGER NOT NULL);
        CREATE INDEX requests_expires ON requests(expires);
        CREATE TABLE deliveries (id TEXT PRIMARY KEY, digest TEXT NOT NULL, state TEXT NOT NULL, expires INTEGER NOT NULL);
        CREATE INDEX deliveries_expires ON deliveries(expires);
        CREATE TABLE limits (id TEXT PRIMARY KEY, count INTEGER NOT NULL, expires INTEGER NOT NULL);
        CREATE INDEX limits_expires ON limits(expires);
        COMMIT;
        """;
}
