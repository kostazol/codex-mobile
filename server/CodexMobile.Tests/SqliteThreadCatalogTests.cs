using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CodexMobile.Tests;

public sealed class SqliteThreadCatalogTests
{
    private static readonly string First = new('a', 64), Second = new('b', 64);
    private const long Now = 1800000000000, Day = 86400000;
    private static readonly CachedProject Folder = new("project", "One", null, Now);
    private static readonly CachedMembership Linked = new("chat", Folder.Id, "desktop", Now, Now);
    private static readonly CachedThread Chat = new(Linked.ThreadId, new string('я', 180) + " 🌍", Now - 101 * Day,
        Now - 100 * Day + 0.125, Folder.Id, false, "appServer", "Weekly report");
    private static readonly CachedThread Other = new("other", null, 0, Now, null, false, "cli", null);
    private static string PathFor(TestDirectory home) => Path.Combine(home.Root, SqliteProjectCache.FileName);
    private static SqliteConnection Open(TestDirectory home)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = PathFor(home), Pooling = false }.ToString());
        db.Open();
        return db;
    }

    [Fact]
    public void MigrationPreservesVersionOneProjectsAndMembershipsAcrossProfiles()
    {
        using var home = new TestDirectory();
        var original = new SqliteProjectCache(home.Root);
        original.Apply(First, [Folder], [Linked], [], Now);
        original.Apply(Second, [Folder], [Linked], [], Now);
        using (var db = Open(home))
        using (var command = db.CreateCommand())
        {
            command.CommandText = "DROP TABLE threads; DROP TABLE thread_catalogs; PRAGMA user_version=1";
            command.ExecuteNonQuery();
        }
        var cache = new SqliteProjectCache(home.Root);
        var migrated = cache.Load(First, Now);
        Assert.Equal(Folder, Assert.Single(migrated.Projects));
        Assert.Equal(Linked, Assert.Single(migrated.Assignments));
        Assert.Empty(migrated.Threads);
        cache.Apply(First, null, [], [], Now, threads: [Chat, Other]);
        var explicitNone = Other with { NativeNone = true, Source = "vscode" };
        cache.Apply(Second, null, [], [], Now, threads: [explicitNone]);
        var restarted = new SqliteProjectCache(home.Root);
        Assert.Equal([Other, Chat], restarted.Load(First, Now).Threads);
        Assert.Equal(explicitNone, Assert.Single(restarted.Load(Second, Now).Threads));
        Assert.Equal(Linked, Assert.Single(restarted.Load(Second, Now).Assignments));
        using var read = Open(home);
        using var check = read.CreateCommand();
        check.CommandText = "PRAGMA user_version";
        Assert.Equal(2L, check.ExecuteScalar());
        check.CommandText = "SELECT t.id FROM memberships m JOIN threads t ON t.profile=m.profile AND t.id=m.thread WHERE m.project IS NOT NULL";
        Assert.Equal(Chat.Id, check.ExecuteScalar());
    }

    [Fact]
    public void ReorderedSnapshotWritesNothingAndReplacementOnlyRetiresChatMetadata()
    {
        using var home = new TestDirectory();
        var cache = new SqliteProjectCache(home.Root);
        cache.Apply(First, [Folder], [Linked], [], Now, threads: [Chat, Other]);
        using var read = Open(home);
        using var command = read.CreateCommand();
        command.CommandText = "PRAGMA data_version";
        var version = command.ExecuteScalar();
        cache.Apply(First, null, [], [], Now + 1, threads: [Other, Chat]);
        Assert.Equal(version, command.ExecuteScalar());
        var renamed = Chat with { Name = "Renamed", AutomationName = null, UpdatedAt = Now + 2 };
        cache.Apply(First, null, [], [], Now + 2, threads: [renamed]);
        Assert.NotEqual(version, command.ExecuteScalar());
        Assert.Equal(renamed, Assert.Single(cache.Load(First, Now + 2).Threads));
        cache.Apply(First, null, [], [], Now + 3, threads: []);
        var cleared = cache.Load(First, Now + 3);
        Assert.Empty(cleared.Threads);
        Assert.Equal(Linked, Assert.Single(cleared.Assignments));
    }

    [Fact]
    public async Task ArchiveDuringRetryWinsOverOlderSnapshotAndAConfirmedReturnCanRestoreTheChat()
    {
        using var home = new TestDirectory();
        var cache = new SqliteProjectCache(home.Root);
        cache.Apply(First, [Folder], [Linked], [], Now, threads: [Chat]);
        var blocked = Directory.CreateDirectory(PathFor(home) + "-journal");
        ProjectCacheWriter? writer = null;
        var failures = 0;
        writer = new(new(cache, () => new(1, "test", "epoch"), "shared", () => { }, () =>
        {
            if (++failures != 1) return;
            blocked.Delete();
            writer!.RemoveThread(First, Chat.Id);
        }) { EnableCatalog = true }, new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(Now) });
        writer.ReplaceThreads(First, [Chat, Other]);
        await writer.FlushAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(1, failures);
        var state = cache.Load(First, Now);
        Assert.Equal(Other, Assert.Single(state.Threads));
        Assert.Empty(state.Assignments);
        writer.RemoveThread(First, Other.Id);
        writer.ReplaceThreads(First, [Chat, Other]);
        writer.Queue(First, row: Linked);
        Assert.Equal([Other, Chat], writer.Load(First).Threads.OrderByDescending(row => row.UpdatedAt).ToArray());
        await writer.FlushAsync();
        writer.Queue(First, remove: Chat.Id);
        await writer.FlushAsync();
        Assert.Empty(cache.Load(First, Now).Assignments);
        Assert.Equal([Other, Chat], cache.Load(First, Now).Threads);
    }

    [Fact]
    public void CatalogAgeTracksTheLastVerifiedScanIndependentlyOfProjectUpdates()
    {
        using var home = new TestDirectory();
        var cache = new SqliteProjectCache(home.Root);
        cache.Apply(First, [Folder], [], [], Now, threads: [Chat]);
        cache.Apply(First, null, [], [], Now + Day, threads: [Chat]);
        var fresh = Linked with { SeenAt = Now + 89 * Day };
        cache.Apply(First, null, [fresh], [], Now + 89 * Day);
        Assert.Equal(Chat, Assert.Single(cache.Load(First, Now + 90 * Day).Threads));
        var expired = cache.Load(First, Now + 91 * Day);
        Assert.Empty(expired.Threads);
        Assert.Equal(fresh, Assert.Single(expired.Assignments));
    }

    [Fact]
    public void GlobalThreadAndProfileLimitsKeepTheNewestHintsWithinTheFileBudget()
    {
        using var home = new TestDirectory();
        var cache = new SqliteProjectCache(home.Root);
        var rows = Enumerable.Range(0, 10001).Select(i => Other with { Id = "row-" + i, UpdatedAt = i }).ToArray();
        cache.Apply(First, null, [], [], Now, threads: rows);
        var initial = cache.Load(First, Now).Threads;
        Assert.Equal(10000, initial.Length);
        Assert.Equal(rows[1], initial[^1]);
        cache.Apply(Second, null, [], [], Now + 1, threads: [Other]);
        var retained = cache.Load(First, Now + 1).Threads;
        Assert.Equal(9999, retained.Length);
        Assert.Equal(rows[2], retained[^1]);
        var size = new FileInfo(PathFor(home)).Length;
        Assert.InRange(size, 1, 8 * 1024 * 1024);
        foreach (var id in "cde") cache.Apply(new string(id, 64), null, [], [], Now + id, threads: [Other]);
        Assert.Empty(cache.Load(First, Now + 200).Threads);
        Assert.Equal(Other, Assert.Single(cache.Load(Second, Now + 200).Threads));
        Assert.True(new FileInfo(PathFor(home)).Length < size / 2);
    }

    [Fact]
    public void PageLimitRejectsOversizedCatalogAndStillCommitsProjectChanges()
    {
        using var home = new TestDirectory();
        var cache = new SqliteProjectCache(home.Root);
        cache.Apply(First, [Folder], [Linked], [], Now, threads: [Chat]);
        cache.Apply(Second, [Folder], [Linked], [], Now, threads: [Other]);
        // The text alone fits. The primary table and indexes together exceed max_page_count.
        var name = new string('a', 4000);
        var large = Enumerable.Range(0, 2000).Select(i => Other with { Id = i.ToString().PadLeft(128, '0'), Name = name }).ToArray();
        var none = Linked with { ProjectId = null, Source = "native" };
        cache.Apply(First, null, [none], [], Now + 1, threads: large);
        var state = cache.Load(First, Now + 1);
        Assert.Empty(state.Threads);
        Assert.Equal(none, Assert.Single(state.Assignments));
        Assert.Equal(Other, Assert.Single(cache.Load(Second, Now + 1).Threads));
        Assert.Equal(Linked, Assert.Single(cache.Load(Second, Now + 1).Assignments));
        Assert.InRange(new FileInfo(PathFor(home)).Length, 1, 8 * 1024 * 1024);
        cache.Apply(First, null, [], [], Now + 2, threads: [Other]);
        Assert.Equal(Other, Assert.Single(cache.Load(First, Now + 2).Threads));
    }

    [Fact]
    public void MalformedSourceHintsNeverBecomeMembershipEvidence()
    {
        using var home = new TestDirectory();
        var cache = new SqliteProjectCache(home.Root);
        cache.Apply(First, [Folder], [Linked], [], Now, threads: [Chat]);
        using (var db = Open(home))
        using (var command = db.CreateCommand())
        {
            command.CommandText = "UPDATE threads SET id='bad/id'";
            command.ExecuteNonQuery();
        }
        var damaged = cache.Load(First, Now);
        Assert.Empty(damaged.Threads);
        Assert.Equal(Linked, Assert.Single(damaged.Assignments));
        foreach (var invalid in new[] { Chat with { NativeNone = true }, Chat with { Source = "exec" },
            Chat with { UpdatedAt = double.NaN }, Chat with { Id = "bad/id" } })
        {
            cache.Apply(First, null, [], [], Now, threads: [invalid]);
            Assert.Empty(cache.Load(First, Now).Threads);
            Assert.Equal(Linked, Assert.Single(cache.Load(First, Now).Assignments));
        }
    }
}
