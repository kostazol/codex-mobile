using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Catalog;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CodexMobile.Tests;

public sealed class DesktopAutomationStoreTests
{
    private static string Database(string root) => Path.Combine(root, "sqlite", "codex.db");

    internal static SqliteConnection Create(string root, bool wal = false)
    {
        Directory.CreateDirectory(Path.Combine(root, "sqlite"));
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database(root), Pooling = false }.ToString());
        db.Open();
        if (wal) Execute(db, "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0;");
        Execute(db, """
            PRAGMA user_version=34;
            CREATE TABLE automations (
              id TEXT PRIMARY KEY, name TEXT DEFAULT 'Local schedule', kind TEXT DEFAULT 'cron', status TEXT DEFAULT 'PAUSED',
              rrule TEXT DEFAULT 'FREQ=DAILY;BYHOUR=10', prompt TEXT DEFAULT 'private prompt', project_id TEXT, target_thread_id TEXT,
              execution_environment TEXT DEFAULT 'local', local_environment_config_path TEXT, model TEXT, reasoning_effort TEXT,
              next_run_at INTEGER, last_run_at INTEGER, updated_at INTEGER DEFAULT 1797123456789,
              target_type TEXT, cwds TEXT DEFAULT '[]', account_id TEXT, user_id TEXT, installation_id TEXT, remote_host TEXT);
            CREATE TABLE automation_runs (
              thread_id TEXT PRIMARY KEY, automation_id TEXT, status TEXT DEFAULT 'COMPLETED', created_at INTEGER,
              thread_title TEXT, archived_user_message TEXT DEFAULT 'private archive', archived_assistant_message TEXT,
              source_cwd TEXT, inbox_summary TEXT DEFAULT 'private summary');
            """);
        return db;
    }

    internal static void Execute(SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static byte[] ReadWhileOpen(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        return bytes;
    }

    [Fact(Timeout = 30000)]
    public async Task LiveWalReadsTheLatestCommitWithoutPublishingPrivateFieldsOrTouchingTheDatabase()
    {
        var ct = TestContext.Current.CancellationToken;
        using var home = new TestDirectory();
        var root = Path.Combine(home.Root, "local #1 %20");
        using var writer = Create(root, wal: true);
        Execute(writer, """
            INSERT INTO automations(id,project_id,local_environment_config_path,model,reasoning_effort,next_run_at)
              VALUES ('9fb59657-5d04-4acf-b66d-f3e48330db08','project-a','private environment','synthetic','high',1797200000000);
            INSERT INTO automations(id,execution_environment) VALUES ('old-slug',NULL);
            INSERT INTO automation_runs(thread_id,automation_id,created_at) VALUES ('run-a','old-slug',1797000000000);
            BEGIN IMMEDIATE;
            UPDATE automations SET name='uncommitted';
            """);
        var files = new[] { Database(root), Database(root) + "-wal" };
        var original = files.Select(ReadWhileOpen).ToArray();
        var store = new DesktopAutomationStore(root);
        var tasks = await store.ListAsync(ct);
        Assert.Equal(new[] { "9fb59657-5d04-4acf-b66d-f3e48330db08", "old-slug" }, tasks.Select(t => t.Id));
        Assert.All(tasks, task =>
        {
            Assert.Null(task.Prompt);
            Assert.Null(task.EnvironmentConfigPath);
            Assert.Equal("Local schedule", task.Name);
        });
        Assert.Equal(1, tasks[1].RunCount);
        Assert.Empty(tasks[1].Environment);
        var details = await store.FindAsync(tasks[0].Id, ct);
        Assert.Equal(tasks[0] with { Prompt = "private prompt", EnvironmentConfigPath = "private environment" }, details);
        Assert.Equal("project-a", details!.ProjectId);
        Assert.Equal("synthetic", details.Model);
        Assert.Equal("high", details.ReasoningEffort);
        Assert.Equal(1797200000000L, details.NextRunAt);
        for (var i = 0; i < files.Length; i++) Assert.Equal(original[i], ReadWhileOpen(files[i]));
        Execute(writer, "ROLLBACK; UPDATE automations SET name='Latest' WHERE id='old-slug';");
        Assert.Equal("Latest", (await store.FindAsync("old-slug", ct))!.Name);
    }

    [Fact(Timeout = 30000)]
    public async Task MembershipAndRunPagesOnlyIncludeExactLocalRunAssociationsAndUseStableTimeOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        using var home = new TestDirectory();
        using var writer = Create(home.Root);
        Execute(writer, """
            INSERT INTO automations(id,target_thread_id) VALUES ('local','destination');
            INSERT INTO automations(id,account_id) VALUES ('account','someone');
            INSERT INTO automations(id,user_id) VALUES ('user','someone');
            INSERT INTO automations(id,installation_id) VALUES ('installation','elsewhere');
            INSERT INTO automations(id,remote_host) VALUES ('remote','elsewhere');
            INSERT INTO automation_runs(thread_id,automation_id,created_at,thread_title)
              VALUES ('old','local',1000,NULL), ('b','local',2000,'Second'), ('a','local',2000,'First'),
                     ('foreign','account',3000,'private'), ('other','user',3000,NULL), ('machine','installation',3000,NULL),
                     ('away','remote',3000,NULL), ('orphan','missing',4000,NULL), ('case','LOCAL',5000,NULL);
            """);
        var store = new DesktopAutomationStore(home.Root);
        var local = Assert.Single(await store.ListAsync(ct));
        Assert.Equal(3, local.RunCount);
        var membership = await store.MembershipAsync(["a", "a", "destination", "foreign", "other", "machine", "away", "orphan", "case"], ct);
        var match = Assert.Single(membership);
        Assert.Equal(local, match.Value);
        Assert.Equal("a", match.Key);
        Assert.Empty(await store.MembershipAsync([], ct));
        Assert.DoesNotContain("private", JsonSerializer.Serialize(membership), StringComparison.Ordinal);
        Assert.Equal(new[] { "a", "b" }, (await store.RunsAsync("local", 0, 2, ct)).Select(r => r.ThreadId));
        var page = await store.RunsAsync("local", 1, 2, ct);
        Assert.Equal("Second", page[0].Title);
        Assert.Null(page[1].Title);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(page), StringComparison.Ordinal);
        foreach (var id in new[] { "account", "user", "installation", "remote", "missing", "LOCAL" })
        {
            Assert.Null(await store.FindAsync(id, ct));
            Assert.Empty(await store.RunsAsync(id, 0, 1, ct));
        }
    }

    [Fact(Timeout = 30000)]
    public async Task MissingDatabaseAndClosedWalNeverCreateProfileFiles()
    {
        var ct = TestContext.Current.CancellationToken;
        using var home = new TestDirectory();
        var store = new DesktopAutomationStore(home.Root);
        await Unavailable(() => store.ListAsync(ct));
        Assert.False(Directory.Exists(home.Root));
        using (var db = Create(home.Root, wal: true)) Execute(db, "INSERT INTO automations(id) VALUES ('example');");
        var file = Database(home.Root);
        var bytes = File.ReadAllBytes(file);
        await Unavailable(() => store.FindAsync("example", ct));
        Assert.Equal(bytes, File.ReadAllBytes(file));
        Assert.Equal(file, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!)));
    }

    [Fact(Timeout = 30000)]
    public async Task LimitsUseUtf8BytesWithoutFetchingPromptsOnListAndRejectPartialCatalogs()
    {
        var ct = TestContext.Current.CancellationToken;
        using var home = new TestDirectory();
        using var db = Create(home.Root);
        var store = new DesktopAutomationStore(home.Root);
        Assert.Empty(await store.ListAsync(ct));
        Execute(db, """
            WITH RECURSIVE seq(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM seq WHERE n<256)
            INSERT INTO automations(id) SELECT 'slug-' || n FROM seq;
            UPDATE automations SET prompt=replace(hex(zeroblob(16384)),'0','é') WHERE id='slug-1';
            """);
        Assert.Equal(32768, (await store.FindAsync("slug-1", ct))!.Prompt!.Length);
        Execute(db, "UPDATE automations SET prompt=prompt || 'x' WHERE id='slug-1';");
        Assert.Equal(256, (await store.ListAsync(ct)).Length);
        await Unavailable(() => store.FindAsync("slug-1", ct));
        Execute(db, "INSERT INTO automations(id) VALUES ('too-many');");
        await Unavailable(() => store.ListAsync(ct));
        Assert.NotNull(await store.FindAsync("slug-2", ct));
    }

    [Fact(Timeout = 30000)]
    public async Task RefusesUnexpectedSidecarsAndMalformedSourceFieldsWithoutReturningRawValues()
    {
        var ct = TestContext.Current.CancellationToken;
        using var home = new TestDirectory();
        using (var db = Create(home.Root))
            Execute(db, "INSERT INTO automations(id,updated_at) VALUES ('example','private value');");
        var store = new DesktopAutomationStore(home.Root);
        await Unavailable(() => store.ListAsync(ct));
        var unexpected = Database(home.Root) + "-wal";
        await File.WriteAllTextAsync(unexpected, "unrelated", ct);
        await Unavailable(() => store.FindAsync("absent", ct));
        Assert.Equal("unrelated", await File.ReadAllTextAsync(unexpected, ct));
        Assert.False(File.Exists(Database(home.Root) + "-shm"));
    }

    [Fact(Timeout = 30000)]
    public async Task UnsupportedSchemasAndViewsFailClosedAndCancellationPropagates()
    {
        var ct = TestContext.Current.CancellationToken;
        using var home = new TestDirectory();
        using var db = Create(home.Root);
        var store = new DesktopAutomationStore(home.Root);
        Execute(db, "PRAGMA user_version=35;");
        await Unavailable(() => store.ListAsync(ct));
        Execute(db, "PRAGMA user_version=34; ALTER TABLE automation_runs RENAME TO originals; CREATE VIEW automation_runs AS SELECT * FROM originals;");
        await Unavailable(() => store.RunsAsync("example", 0, 10, ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.ListAsync(new CancellationToken(true)));
    }

    private static async Task Unavailable(Func<Task> read)
    {
        var error = await Assert.ThrowsAsync<ApiFault>(read);
        Assert.Equal(503, error.Status);
        Assert.Equal("automations_unavailable", error.Code);
        Assert.DoesNotContain("private value", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Null(error.InnerException);
    }
}
