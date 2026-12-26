using System.Diagnostics;
using CodexMobile.Infrastructure.Attachments;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CodexMobile.Tests;

public sealed class SqliteProjectCacheTests
{
    private static readonly string First = new('a', 64), Second = new('b', 64);
    private const long Now = 1800000000000, Day = 86400000;
    private static readonly CachedProject Folder = new("project", "Проект 🌍", "legacy", Now);
    private static readonly CachedMembership Linked = new("chat", Folder.Id, "desktop", Now, Now);
    private static readonly CachedMembership None = new("none", null, "profile", Now, Now);
    private static string PathFor(TestDirectory home) => Path.Combine(home.Root, SqliteProjectCache.FileName);
    private static ProjectCacheWriter Writer(SqliteProjectCache storage, Action failure) => new(
        new(storage, () => new(1, "test", "epoch"), "shared", () => { }, failure),
        new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(Now) });
    private static SqliteConnection Open(TestDirectory home)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = PathFor(home), Pooling = false }.ToString());
        db.Open();
        return db;
    }

    [Fact]
    public void RestartKeepsAssignmentsAndExplicitNoneSeparateAcrossProfilesAndCatalogChanges()
    {
        using var home = new TestDirectory();
        var cache = new SqliteProjectCache(home.Root);
        Assert.Empty(cache.Load(First, Now).Assignments);
        Assert.False(File.Exists(PathFor(home)));
        cache.Apply(First, [Folder], [Linked, None], [], Now);
        var other = Linked with { Source = "native", ProjectId = null };
        cache.Apply(Second, null, [other], [], Now);

        var restarted = new SqliteProjectCache(home.Root);
        var state = restarted.Load(First, Now);
        Assert.Equal(Folder, Assert.Single(state.Projects));
        Assert.Equal([Linked, None], state.Assignments.OrderBy(row => row.ThreadId, StringComparer.Ordinal).ToArray());
        Assert.Equal(other, Assert.Single(restarted.Load(Second, Now).Assignments));

        var renamed = Folder with { Name = "Renamed", VerifiedAt = Now + 1 };
        restarted.Apply(First, [renamed], [], [], Now + 1);
        Assert.Equal(renamed, Assert.Single(restarted.Load(First, Now + 1).Projects));
        Assert.Contains(Linked, restarted.Load(First, Now + 1).Assignments);
        restarted.Apply(First, [], [Linked], [], Now + 2);
        Assert.Equal(None, Assert.Single(restarted.Load(First, Now + 2).Assignments));
        restarted.Apply(First, null, [None], [None.ThreadId], Now + 3);
        Assert.Empty(restarted.Load(First, Now + 3).Assignments);
        Assert.Equal(other, Assert.Single(restarted.Load(Second, Now + 3).Assignments));
    }

    [Fact]
    public void ReassignmentAndClearReplaceOneRowAndArchivedOrRemovedIdsDisappear()
    {
        using var home = new TestDirectory();
        var cache = new SqliteProjectCache(home.Root);
        var next = Folder with { Id = "next", Alias = null };
        cache.Apply(First, [Folder, next], [Linked], [], Now);
        var moved = Linked with { ProjectId = next.Id, Source = "native", VerifiedAt = Now + 1 };
        cache.Apply(First, null, [moved], [], Now + 1);
        Assert.Equal(moved, Assert.Single(cache.Load(First, Now + 1).Assignments));
        var cleared = moved with { ProjectId = null, Source = "desktop", VerifiedAt = Now + 2 };
        cache.Apply(First, [], [cleared], [], Now + 2);
        Assert.Equal(cleared, Assert.Single(cache.Load(First, Now + 2).Assignments));
        cache.Apply(First, null, [], [Linked.ThreadId], Now + 3);
        Assert.Empty(new SqliteProjectCache(home.Root).Load(First, Now + 3).Assignments);
    }

    [Fact]
    public void SweepUsesLastNativeSightingEvenWhenMembershipHasNotChanged()
    {
        using var home = new TestDirectory();
        var cache = new SqliteProjectCache(home.Root);
        cache.Apply(First, [Folder], [Linked, None], [], Now);
        var observed = Linked with { SeenAt = Now + Day };
        cache.Apply(First, null, [observed], [], Now + Day);
        cache.Apply(Second, null, [], [], Now + 90 * Day);
        Assert.Equal(observed, Assert.Single(cache.Load(First, Now + 90 * Day).Assignments));
        var expired = cache.Load(First, Now + 91 * Day);
        Assert.Empty(expired.Assignments);
        Assert.Empty(expired.Projects);
    }

    [Fact]
    public void LeastRecentlyUpdatedProfilesAreEvictedTogetherWithAllDependentRows()
    {
        using var home = new TestDirectory();
        var cache = new SqliteProjectCache(home.Root);
        foreach (var id in "abcd") cache.Apply(new string(id, 64), [Folder], [Linked, None], [], Now + id);
        cache.Apply(First, null, [Linked], [], Now + 200);
        cache.Apply(new string('e', 64), [Folder], [Linked], [], Now + 201);
        var evicted = cache.Load(Second, Now + 202);
        Assert.Empty(evicted.Projects);
        Assert.Empty(evicted.Assignments);
        Assert.Equal(2, cache.Load(First, Now + 202).Assignments.Length);
    }

    [Fact]
    public void GlobalRowLimitEvictsOldestAndAutoVacuumReturnsSpaceAfterLargePurge()
    {
        using var home = new TestDirectory();
        var cache = new SqliteProjectCache(home.Root);
        var rows = Enumerable.Range(0, 10000).Select(i => Linked with
        {
            ThreadId = i.ToString().PadLeft(128, '0'), SeenAt = Now - 10000 + i
        }).ToArray();
        cache.Apply(First, [Folder], rows, [], Now);
        cache.Apply(Second, [Folder], [Linked, None], [], Now);
        var fullSize = new FileInfo(PathFor(home)).Length;
        Assert.InRange(fullSize, 1, 8 * 1024 * 1024);
        var first = cache.Load(First, Now).Assignments;
        Assert.Equal(9998, first.Length);
        Assert.DoesNotContain(rows[0], first);
        Assert.DoesNotContain(rows[1], first);
        Assert.Contains(rows[2], first);
        Assert.Equal(2, cache.Load(Second, Now).Assignments.Length);
        cache.Apply(First, null, [], [], Now + 90 * Day - 1);
        Assert.Empty(cache.Load(First, Now + 90 * Day - 1).Assignments);
        Assert.Equal(2, cache.Load(Second, Now + 90 * Day - 1).Assignments.Length);
        Assert.True(new FileInfo(PathFor(home)).Length < fullSize / 4);
        using var db = Open(home);
        using var check = db.CreateCommand();
        check.CommandText = "PRAGMA auto_vacuum"; Assert.Equal(1L, check.ExecuteScalar());
        check.CommandText = "PRAGMA journal_mode"; Assert.Equal("delete", check.ExecuteScalar());
        check.CommandText = "PRAGMA quick_check"; Assert.Equal("ok", check.ExecuteScalar());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CorruptCacheIsDiscardedWithoutTouchingOtherPrivateFiles(bool damagedHeader)
    {
        using var home = new TestDirectory();
        var cache = new SqliteProjectCache(home.Root);
        cache.Apply(First, [Folder], [Linked], [], Now);
        var retained = Path.Combine(home.Root, "retained.bin");
        File.WriteAllText(retained, "preserved");
        if (damagedHeader) File.WriteAllText(PathFor(home), "damaged cache header");
        else
        {
            using var db = Open(home);
            using var command = db.CreateCommand();
            command.CommandText = "ALTER TABLE memberships RENAME COLUMN thread TO damaged";
            command.ExecuteNonQuery();
        }
        Assert.Empty(cache.Load(First, Now).Assignments);
        cache.Apply(First, null, [None], [], Now);
        Assert.Equal(None, Assert.Single(cache.Load(First, Now).Assignments));
        Assert.Equal("preserved", File.ReadAllText(retained));
    }

    [Fact]
    public async Task IncrementalWriteRestoresCatalogAfterDatabaseCorruption()
    {
        using var home = new TestDirectory();
        var storage = new SqliteProjectCache(home.Root);
        var failures = 0;
        var writer = Writer(storage, () => failures++);
        writer.Queue(First, [Folder], Linked);
        await writer.FlushAsync();
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(PathFor(home), "damaged header", token);
        var newRow = Linked with { ThreadId = "another" };
        writer.Queue(First, row: newRow);
        await writer.FlushAsync();
        var recovered = storage.Load(First, Now);
        Assert.Equal(0, failures);
        Assert.Equal(Folder, Assert.Single(recovered.Projects));
        Assert.Equal(newRow, Assert.Single(recovered.Assignments));
    }

    [Fact]
    public async Task TransientFailureRetriesCatalogAndCoalescedMovesCannotResurrectRetiredProjects()
    {
        using var home = new TestDirectory();
        var storage = new SqliteProjectCache(home.Root);
        var failures = 0;
        var blocked = Directory.CreateDirectory(PathFor(home) + "-journal");
        var writer = Writer(storage, () =>
        {
            if (++failures == 1) blocked.Delete();
        });
        var retiring = Folder with { Id = "retired", Alias = null };
        writer.Queue(First, [Folder, retiring], Linked);
        await writer.FlushAsync();
        Assert.Equal(1, failures);
        Assert.Equal(Linked, Assert.Single(storage.Load(First, Now).Assignments));
        writer.Queue(First, row: Linked with { ProjectId = retiring.Id });
        writer.Queue(First, [Folder]);
        Assert.Empty(writer.Load(First).Assignments);
        await writer.FlushAsync();
        var saved = storage.Load(First, Now);
        Assert.Equal(Folder, Assert.Single(saved.Projects));
        Assert.Empty(saved.Assignments);
    }

    [Fact]
    public async Task PersistentFailureBoundsFlushAndPreservesRemovalUntilNextWrite()
    {
        using var home = new TestDirectory();
        var storage = new SqliteProjectCache(home.Root);
        storage.Apply(First, [Folder], [Linked], [], Now);
        var failures = 0;
        var writer = Writer(storage, () => failures++);
        Assert.Equal(Linked, Assert.Single(writer.Load(First).Assignments));
        var blocked = Directory.CreateDirectory(PathFor(home) + "-journal");
        writer.Queue(First, remove: Linked.ThreadId);
        await writer.FlushAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(3, failures);
        blocked.Delete();
        Assert.Equal(Linked, Assert.Single(storage.Load(First, Now).Assignments));
        Assert.Empty(writer.Load(First).Assignments);
        writer.Queue(First, row: None);
        await writer.FlushAsync();
        Assert.Equal(None, Assert.Single(storage.Load(First, Now).Assignments));
    }

    [Fact]
    public void FailedCommitPreservesBothPreviousProjectAndAssignment()
    {
        using var home = new TestDirectory();
        var cache = new SqliteProjectCache(home.Root);
        cache.Apply(First, [Folder], [Linked], [], Now);
        using (var db = Open(home))
        using (var read = db.BeginTransaction(deferred: true))
        using (var command = db.CreateCommand())
        {
            command.Transaction = read;
            command.CommandText = "SELECT COUNT(*) FROM memberships";
            Assert.Equal(1L, command.ExecuteScalar());
            var failure = Assert.Throws<SqliteException>(() => cache.Apply(First, [], [None], [], Now + 1));
            Assert.Equal(5, failure.SqliteErrorCode);
        }
        var saved = cache.Load(First, Now + 2);
        Assert.Equal(Folder, Assert.Single(saved.Projects));
        Assert.Equal(Linked, Assert.Single(saved.Assignments));
        cache.Apply(First, [], [None], [], Now + 3);
        Assert.Equal(None, Assert.Single(cache.Load(First, Now + 3).Assignments));
    }

    [Theory]
    [InlineData("")]
    [InlineData("-journal")]
    [InlineData("-shm")]
    [InlineData("-wal")]
    public async Task DatabaseAndSidecarHardLinksAreNeverOpenedOrDiscarded(string suffix)
    {
        using var home = new TestDirectory();
        var cache = new SqliteProjectCache(home.Root);
        var retained = Path.Combine(PrivateDirectory.Secure(home.Root), "unrelated.bin");
        var token = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(retained, "preserved", token);
        var link = PathFor(home) + suffix;
        var windows = OperatingSystem.IsWindows();
        var start = new ProcessStartInfo(windows ? "cmd.exe" : "ln")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in windows ? new[] { "/d", "/c", "mklink", "/H", link, retained } : new[] { retained, link })
            start.ArgumentList.Add(argument);
        using var creation = Process.Start(start)!;
        await creation.WaitForExitAsync(token);
        Assert.Equal(0, creation.ExitCode);
        Assert.Throws<IOException>(() => cache.Load(First, Now));
        Assert.Throws<IOException>(() => cache.Apply(First, [Folder], [Linked], [], Now));
        Assert.True(File.Exists(link));
        Assert.Equal("preserved", await File.ReadAllTextAsync(retained, token));
    }

    [Fact]
    public async Task OfflineSnapshotExcludesOnlyTheTopLevelCacheAndItsSidecars()
    {
        using var home = new TestDirectory();
        var cache = new SqliteProjectCache(home.Root);
        cache.Apply(First, [Folder], [Linked], [], Now);
        var token = TestContext.Current.CancellationToken;
        foreach (var suffix in new[] { "-journal", "-wal", "-shm" })
            await File.WriteAllTextAsync(PathFor(home) + suffix, "sidecar", token);
        var nested = Directory.CreateDirectory(Path.Combine(home.Root, "nested"));
        await File.WriteAllTextAsync(Path.Combine(nested.FullName, SqliteProjectCache.FileName), "opaque", token);
        await File.WriteAllTextAsync(PathFor(home) + ".old", "retained", token);
        var snapshot = await new PrivateStateBackup(home.Root, new(new FileSystemSpaceProbe(home.Root), 0)).CreateAsync(token);
        Assert.Equal(2, snapshot.Files);
        var data = Path.Combine(snapshot.BackupPath, "data");
        Assert.Equal("opaque", await File.ReadAllTextAsync(Path.Combine(data, "nested", SqliteProjectCache.FileName), token));
        Assert.Equal("retained", await File.ReadAllTextAsync(Path.Combine(data, SqliteProjectCache.FileName + ".old"), token));
        Assert.True(File.Exists(PathFor(home)));
    }
}
