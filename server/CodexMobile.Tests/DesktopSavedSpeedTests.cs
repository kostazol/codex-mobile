using System.Security.Cryptography;
using System.Text.Json;
using CodexMobile.Infrastructure.Codex;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CodexMobile.Tests;

public sealed class DesktopSavedSpeedTests
{
    private const string Slot = """["workspace","user","user","chatgpt","local",null,"model-a"]""";
    private static readonly string Owner = Convert.ToHexStringLower(SHA256.HashData("""["user","workspace"]"""u8));
    private static readonly string Section = "electron-owner-atoms:" + Owner;
    private const string Speed = "composer-speed-by-model-v1";

    private static SqliteConnection Open(string home, string name, string schema)
    {
        Directory.CreateDirectory(home);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(home, name), Pooling = false
        }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = schema;
        command.ExecuteNonQuery();
        return db;
    }

    private static SqliteConnection Threads(string home) => Open(home, "state_5.sqlite", """
        PRAGMA journal_mode=WAL;
        CREATE TABLE threads(id TEXT, creator_account_id TEXT, creator_user_id TEXT);
        CREATE INDEX thread_id ON threads(id);
        INSERT INTO threads VALUES ('chat','workspace','user'), ('other','workspace','another');
        """);

    private static SqliteConnection Settings(string home)
    {
        var db = Open(home, ".codex-global-state.sqlite", """
            CREATE TABLE settings(scope TEXT, key TEXT, value TEXT);
            CREATE INDEX scoped ON settings(scope,key);
            """);
        Put(db, "global", "electron-renderer-content-owner", JsonSerializer.Serialize(Owner));
        Put(db, Section, "local-document-identity", """{"userId":"user","accountId":"workspace"}""");
        return db;
    }

    private static void Put(SqliteConnection db, string scope, string key, string json)
    {
        using var command = db.CreateCommand();
        command.CommandText = "INSERT INTO settings(scope,key,value) VALUES ($scope,$key,$json)";
        command.Parameters.AddWithValue("$scope", scope);
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$json", json);
        command.ExecuteNonQuery();
    }

    [Theory(Timeout = 30000)]
    [InlineData("default", "default")]
    [InlineData("priority", "priority")]
    [InlineData("fast", "priority")]
    [InlineData("ultrafast", "ultrafast")]
    [InlineData("flex", "flex")]
    [InlineData("unsupported", null)]
    [InlineData(null, null)]
    public async Task OnlyAnExplicitTierForTheExactCreatorAndModelIsReturned(string? tier, string? expected)
    {
        var ct = TestContext.Current.CancellationToken;
        using var home = new TestDirectory();
        using var threads = Threads(home.Root);
        using var db = Settings(home.Root);
        var map = JsonSerializer.Serialize(new Dictionary<string, string?>
        {
            [Slot] = tier,
            [Slot.Replace("model-a", "model-b")] = "ultrafast",
            [Slot.Replace("local", "remote")] = "priority",
            [Slot.Replace("user", "another")] = "priority"
        });
        Put(db, Section, Speed, map);
        var saved = new DesktopSavedSpeed(home.Root);
        Assert.Equal(expected, await saved.ReadAsync("chat", "model-a", ct, "workspace"));
        Assert.Equal("ultrafast", await saved.ReadAsync("chat", "model-b", ct));
        Assert.Null(await saved.ReadAsync("chat", "MODEL-A", ct));
        Assert.Null(await saved.ReadAsync("chat", "model-a", ct, "other-account"));
        Assert.Null(await saved.ReadAsync("other", "model-a", ct));
        Assert.Null(await saved.ReadAsync("absent", "model-a", ct));
    }

    [Theory(Timeout = 30000)]
    [InlineData("owner")]
    [InlineData("identity")]
    [InlineData("duplicate-thread")]
    [InlineData("duplicate-setting")]
    [InlineData("duplicate-slot")]
    [InlineData("wrong-scope")]
    [InlineData("malformed")]
    [InlineData("oversized")]
    public async Task AmbiguousOrForeignDesktopPreferencesRemainUnknown(string cause)
    {
        var ct = TestContext.Current.CancellationToken;
        using var home = new TestDirectory();
        using var threads = Threads(home.Root);
        using var db = Settings(home.Root);
        var key = JsonSerializer.Serialize(Slot);
        var json = "{" + key + ":\"priority\"}";
        Put(db, cause == "wrong-scope" ? "global" : Section, Speed, cause switch
        {
            "duplicate-slot" => "{" + key + ":\"default\"," + key + ":\"priority\"}",
            "malformed" => "{",
            "oversized" => json + new string(' ', 128 * 1024),
            _ => json
        });
        if (cause == "duplicate-setting") Put(db, Section, Speed, json);
        if (cause is "owner" or "identity" or "duplicate-thread")
        {
            using var command = (cause == "duplicate-thread" ? threads : db).CreateCommand();
            command.CommandText = cause switch
            {
                "owner" => """UPDATE settings SET value='"signed-out"' WHERE key='electron-renderer-content-owner'""",
                "identity" => """UPDATE settings SET value='{"userId":"other","accountId":"workspace"}' WHERE key='local-document-identity'""",
                _ => "INSERT INTO threads VALUES ('chat','workspace','user')"
            };
            command.ExecuteNonQuery();
        }
        Assert.Null(await new DesktopSavedSpeed(home.Root).ReadAsync("chat", "model-a", ct));
    }

    [Fact(Timeout = 30000)]
    public async Task MissingProfileDataIsNeverCreatedAndCancellationPropagates()
    {
        using var home = new TestDirectory();
        Directory.CreateDirectory(home.Root);
        var saved = new DesktopSavedSpeed(home.Root);
        Assert.Null(await saved.ReadAsync("chat", "model-a", TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFileSystemEntries(home.Root));
        using var threads = Threads(home.Root);
        Assert.Null(await saved.ReadAsync("chat", "model-a", TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(home.Root, ".codex-global-state.sqlite")));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => saved.ReadAsync("chat", "model-a", cancelled.Token));
    }
}
