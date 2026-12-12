using System.Security.Cryptography;
using System.Text.Json;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Codex.Chats;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CodexMobile.Tests;

public sealed partial class NativeCatalogTests
{
    private static SqliteConnection OpenDesktopSettings(string home)
    {
        Directory.CreateDirectory(home);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(home, ".codex-global-state.sqlite"), Pooling = false
        }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=DELETE;
            PRAGMA user_version=1;
            CREATE TABLE settings(scope TEXT NOT NULL, key TEXT NOT NULL, value TEXT NOT NULL,
                PRIMARY KEY(scope, key)) WITHOUT ROWID;
            """;
        command.ExecuteNonQuery();
        return db;
    }

    private static void PutDesktopSetting(SqliteConnection db, string key, object value, string scope = "global")
    {
        using var command = db.CreateCommand();
        command.CommandText = "INSERT OR REPLACE INTO settings(scope, key, value) VALUES ($scope, $key, $value)";
        command.Parameters.AddWithValue("$scope", scope);
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(value));
        command.ExecuteNonQuery();
    }

    [Theory(Timeout = 30000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CurrentDesktopSettingsDriveRecentFoldersAndCreationWhenNativeProjectIsNull(bool staleJson)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        using var db = OpenDesktopSettings(directory.Root);
        var legacyFile = Path.Combine(directory.Root, ".codex-global-state.json");
        const string oldProfile = """
            {"local-projects":{},"thread-project-assignments":{"chat":{"projectKind":"local","projectId":"p2"}}}
            """;
        if (staleJson) await File.WriteAllTextAsync(legacyFile, oldProfile, ct);
        PutDesktopSetting(db, "local-projects", new { legacy = new { }, other = new { } });
        PutDesktopSetting(db, "app-server-project-id-by-legacy-project-id-by-host", new Dictionary<string, object>
        {
            ["local:" + directory.Root] = new { legacy = "p1", other = "p2" },
            ["remote:elsewhere"] = new { legacy = "p2" }
        });
        PutDesktopSetting(db, "thread-project-membership-host-ids", new { chat = "local", standalone = "local", foreign = "remote" });
        PutDesktopSetting(db, "projectless-thread-ids", new[] { "standalone" });
        SetAssignments("legacy");
        var desktop = new DesktopProjectHistory(new Dictionary<string, string>()) { Unavailable = true };
        await using var peer = new CatalogPeer(new ProjectStateReader(directory.Root), projectAssignments: desktop)
        {
            Threads = [Row("chat"), Row("standalone"), Row("foreign")],
            CatalogCallerTurn = _ => "turn"
        };
        peer.Projects = [.. peer.Projects, JsonSerializer.SerializeToElement(new { id = "p2", name = "Other" })];
        var epoch = await peer.Source.IdentityAsync(ct);
        var scope = peer.Native.Context.Capture(epoch);
        var recent = (await peer.Source.ThreadsAsync(epoch, null, new(), ct)).Recent.ToDictionary(row => row.Id);
        Assert.Equal("p1", recent["chat"].ProjectId);
        Assert.Equal("Project Ω🙂", recent["chat"].Project);
        Assert.Null(recent["standalone"].ProjectId);
        Assert.Null(recent["foreign"].ProjectId);
        Assert.Equal("chat", Assert.Single((await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct)).Recent).Id);
        Assert.Empty((await peer.Source.ThreadsAsync(epoch, null, new("p2"), ct)).Recent);
        Assert.Equal("standalone", Assert.Single((await peer.Source.ThreadsAsync(epoch, null, new(null, true), ct)).Recent).Id);

        var project = await peer.Catalog.CreationProjectAsync(epoch, "p1", ct);
        await peer.Catalog.RequireCreationProjectAsync(scope, project, "chat", Row("chat"), ct);
        await peer.Catalog.RequireProjectlessAsync(scope, "standalone", Row("standalone"), ct);
        await Fault("project_changed", () => peer.Catalog.RequireProjectlessAsync(scope, "chat", Row("chat"), ct));
        await Fault("project_changed", () => peer.Catalog.RequireCreationProjectAsync(scope, project, "foreign", Row("foreign"), ct));
        await Fault("project_changed", () => peer.Catalog.RequireProjectlessAsync(scope, "foreign", Row("foreign"), ct));

        // Keep the Desktop writer open. A fresh creation check must see the new commit
        // even while the old browsing snapshot would still be within its cache lifetime.
        SetAssignments("other");
        var previous = await peer.Catalog.CreationProjectAsync(epoch, "p1", ct);
        await Fault("project_changed", () => peer.Catalog.RequireCreationProjectAsync(scope, previous, "chat", Row("chat"), ct));
        var current = await peer.Catalog.CreationProjectAsync(epoch, "p2", ct);
        await peer.Catalog.RequireCreationProjectAsync(scope, current, "chat", Row("chat"), ct);
        Assert.Equal("chat", Assert.Single((await peer.Source.ThreadsAsync(epoch, null, new("p2"), ct)).Recent).Id);
        Assert.Empty(desktop.Callers);
        Assert.Empty(desktop.AssignmentCallers);
        AssertMetadataOnlyCatalog(peer);
        if (staleJson) Assert.Equal(oldProfile, await File.ReadAllTextAsync(legacyFile, ct));
        else Assert.False(File.Exists(legacyFile));

        void SetAssignments(string projectId) => PutDesktopSetting(db, "thread-project-assignments", new
        {
            chat = new { projectKind = "local", projectId },
            foreign = new { projectKind = "local", projectId = "legacy" }
        });
        static JsonElement Row(string id) =>
            JsonSerializer.SerializeToElement(new { id, name = id, updatedAt = 100, source = "appServer", projectId = (string?)null });
    }

    [Fact(Timeout = 10000)]
    public async Task DesktopSettingsReadTheCommittedSnapshotAfterWaitingForAWriter()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        using var db = OpenDesktopSettings(directory.Root);
        PutDesktopSetting(db, "local-projects", new { });
        var reader = new ProjectStateReader(directory.Root);
        using var command = db.CreateCommand();
        command.CommandText = "BEGIN EXCLUSIVE";
        command.ExecuteNonQuery();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = Task.Run(() =>
        {
            started.SetResult();
            return reader.ReadAsync(ct);
        }, ct);
        await started.Task.WaitAsync(ct);
        await Task.Delay(100, ct);
        PutDesktopSetting(db, "local-projects", new { latest = new { } });
        PutDesktopSetting(db, "unrelated", new string('a', 100000));
        command.CommandText = "COMMIT";
        command.ExecuteNonQuery();
        Assert.True((await read).GetProperty("local-projects").TryGetProperty("latest", out _));
    }

    [Fact]
    public async Task DesktopSettingsReadOnlyTheActiveRenderersProjectIdentity()
    {
        using var directory = new TestDirectory();
        using var db = OpenDesktopSettings(directory.Root);
        const string account = "workspace";
        var owner = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { "user", account })));
        var other = new string('b', 64);
        PutDesktopSetting(db, "local-projects", new { p1 = new { } });
        PutDesktopSetting(db, "thread-project-assignments", new { });
        PutDesktopSetting(db, "electron-renderer-content-owner", owner);
        PutDesktopSetting(db, "local-document-identity", new { userId = "user", accountId = account }, "electron-owner-atoms:" + owner);
        PutDesktopSetting(db, "local-document-identity", new { userId = "other", accountId = account }, "electron-owner-atoms:" + other);
        var saved = await new ProjectStateReader(directory.Root).ReadAsync(TestContext.Current.CancellationToken);
        var target = DesktopProjectIdentity.Resolve(saved, directory.Root, "p1", account);
        Assert.Equal("p1", target.DesktopProjectId);
        Assert.Equal(owner, target.DesktopOwner);
        Assert.Null(DesktopProjectIdentity.Resolve(saved, directory.Root, "p1", "another-workspace").DesktopProjectId);
        Assert.False(saved.TryGetProperty("electron-owner-atoms:" + other, out _));
    }

    [Theory]
    [InlineData("corrupt")]
    [InlineData("future-version")]
    [InlineData("malformed-assignment")]
    public async Task BrokenDesktopDatabaseNeverRestoresStaleJsonMembership(string fault)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        using (var db = OpenDesktopSettings(directory.Root))
        {
            PutDesktopSetting(db, "local-projects", new { });
            PutDesktopSetting(db, "thread-project-assignments", new { });
            using var command = db.CreateCommand();
            command.CommandText = fault == "future-version" ? "PRAGMA user_version=2" :
                "UPDATE settings SET value='{' WHERE key='thread-project-assignments'";
            command.ExecuteNonQuery();
        }
        var file = Path.Combine(directory.Root, ".codex-global-state.sqlite");
        if (fault == "corrupt") await File.WriteAllTextAsync(file, "not a database", ct);
        var original = await File.ReadAllBytesAsync(file, ct);
        await File.WriteAllTextAsync(Path.Combine(directory.Root, ".codex-global-state.json"),
            """{"local-projects":{},"thread-project-assignments":{"chat":{"projectKind":"local","projectId":"p1"}}}""", ct);
        await using var peer = new CatalogPeer(new ProjectStateReader(directory.Root)) { Threads = [Thread("chat", null)] };
        var epoch = await peer.Source.IdentityAsync(ct);
        await Fault("projects_unavailable", () => peer.Catalog.CreationProjectAsync(epoch, "p1", ct));
        Assert.Equal(0, peer.Calls("project/read"));
        Assert.Null(Assert.Single((await peer.Source.ThreadsAsync(epoch, null, new(), ct)).Recent).ProjectId);
        Assert.Equal(original, await File.ReadAllBytesAsync(file, ct));
    }
}
