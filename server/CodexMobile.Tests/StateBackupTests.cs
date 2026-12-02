using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Diagnostics;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Storage;
using CodexMobile.Core.Queues;
using CodexMobile.Infrastructure.Attachments;
using CodexMobile.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CodexMobile.Tests;

public sealed class StateBackupTests
{
    private sealed class Space : IStorageSpaceProbe
    {
        internal Func<Task>? Before; internal int Calls; internal BigInteger Available = BigInteger.One << 60;
        public async Task<BigInteger> AvailableBytesAsync(CancellationToken ct = default) { Calls++; if (Before is not null) await Before(); return Available; }
    }
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
    private static async Task<JsonDocument> Corpus(CancellationToken ct) => JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "backup-cases.json"), ct));
    private static string Home(JsonElement row)
    {
        var owner = Path.GetFullPath(row.GetProperty("ownedRoot").GetString()!); Assert.StartsWith(Path.Combine(Path.GetTempPath(), "codex-mobile-backup-"), owner);
        Assert.Equal(Path.GetFullPath(Fixtures), File.ReadAllText(Path.Combine(owner, "fixture-owner")));
        var root = Path.GetFullPath(row.GetProperty("home").GetString()!); Assert.StartsWith(owner + Path.DirectorySeparatorChar, root); return root;
    }
    private static async Task<Dictionary<string, string>> Hashes(string root, CancellationToken ct)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in Directory.EnumerateFileSystemEntries(root))
        {
            var name = Path.GetFileName(entry); if (name is ".backups" or ".instance-recovery" or "instance.lock" or "admin.json") continue;
            if (Directory.Exists(entry)) foreach (var item in await Hashes(entry, ct)) result[Path.Combine(name, item.Key)] = item.Value;
            else { await using var stream = File.OpenRead(entry); result[name] = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct)); }
        }
        return result;
    }
    [Theory(Timeout = 60000)]
    [InlineData("complete")]
    [InlineData("schema-one")]
    [InlineData("empty")]
    [InlineData("missing-completed")]
    [InlineData("changed-completed")]
    [InlineData("escaped-completed")]
    [InlineData("bad-digest")]
    [InlineData("invalid-transfers")]
    [InlineData("missing-archive")]
    [InlineData("corrupt-archive")]
    [InlineData("bad-archive-digest")]
    [InlineData("wal-archive")]
    [InlineData("incomplete-and-deleted")]
    [InlineData("duplicate-keys")]
    [InlineData("duplicate-utf16-keys")]
    [InlineData("scientific-allocation")]
    [InlineData("hot-rollback")]
    public async Task OfflineBackupMatchesActualLegacySnapshotsArchivesAttachmentIntegrityAndLastKeySemantics(string name)
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); var row = corpus.RootElement.GetProperty("cases").EnumerateArray().Single(value => value.GetProperty("name").GetString() == name);
        var root = Home(row); var before = await Hashes(root, ct); var backup = new PrivateStateBackup(root, new(new Space(), 0)); var expected = row.GetProperty("expected");
        if (!expected.GetProperty("accepted").GetBoolean()) { await Assert.ThrowsAnyAsync<Exception>(() => backup.CreateAsync(ct)); Assert.Equal(before.OrderBy(item => item.Key), (await Hashes(root, ct)).OrderBy(item => item.Key)); Assert.False(File.Exists(Path.Combine(root, "instance.lock"))); return; }
        var result = await backup.CreateAsync(ct); using var manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(result.BackupPath, "manifest.json"), ct)); var actual = manifest.RootElement; var prior = expected.GetProperty("manifest");
        Assert.Equal(expected.GetProperty("result").GetProperty("files").GetInt32(), result.Files); Assert.Equal(expected.GetProperty("result").GetProperty("archives").GetInt32(), result.Archives);
        Assert.Equal(LegacyJson.Stringify(prior.GetProperty("attachments")), LegacyJson.Stringify(JsonSerializer.SerializeToElement(result.Attachments, ApiJson.Wire)));
        Assert.Equal(LegacyJson.Stringify(prior.GetProperty("archives")), LegacyJson.Stringify(actual.GetProperty("archives"))); Assert.True(actual.GetProperty("complete").GetBoolean()); Assert.Equal("original-path-only", actual.GetProperty("restoreNamespace").GetString()); Assert.Equal(root, actual.GetProperty("sourceDirectory").GetString());
        Assert.Equal(prior.GetProperty("directories").EnumerateArray().Select(value => value.GetString()).Order(StringComparer.Ordinal), actual.GetProperty("directories").EnumerateArray().Select(value => value.GetString()).Order(StringComparer.Ordinal));
        foreach (var file in actual.GetProperty("files").EnumerateArray())
        {
            var relative = file.GetProperty("path").GetString()!; var original = prior.GetProperty("files").EnumerateArray().Single(value => value.GetProperty("path").GetString() == relative);
            if (!relative.EndsWith(".archive.sqlite", StringComparison.Ordinal)) Assert.Equal(original.GetProperty("sha256").GetString(), file.GetProperty("sha256").GetString());
            await using var bytes = File.OpenRead(Path.Combine(result.BackupPath, "data", relative)); Assert.Equal(file.GetProperty("sha256").GetString(), Convert.ToHexStringLower(await SHA256.HashDataAsync(bytes, ct)));
        }
        if (name != "hot-rollback") Assert.Equal(before.OrderBy(item => item.Key), (await Hashes(root, ct)).OrderBy(item => item.Key));
        else Assert.False(File.Exists(Path.Combine(root, "operations.archive.sqlite-journal")));
        Assert.False(File.Exists(Path.Combine(root, "instance.lock")));
    }
    [Fact(Timeout = 120000)]
    public async Task UploadMetadataLargerThanTheFormerBudgetStreamsPublishesAndReopensWithOriginalPinsAndBytes()
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); var row = corpus.RootElement.GetProperty("large"); var root = Home(row); var file = Path.Combine(root, "uploads.json");
        Assert.True(row.GetProperty("size").GetInt64() > 64L * 1024 * 1024); var scope = row.GetProperty("scope").GetString()!; var id = row.GetProperty("uploaded").GetProperty("id").GetString()!;
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(corpus.RootElement.GetProperty("now").GetInt64()) }; var documents = new AttachmentDocuments(new PrivateDocuments(root)); var files = new PrivateAttachmentFiles(root); var capacity = new StorageCapacity(new Space(), 0);
        await using (var store = new AttachmentStore(documents, files, capacity, clock))
        { Assert.Equal(1, (await store.ResolveAsync(scope, [id])).Single().File.Size); await store.PinAsync(scope, [id], row.GetProperty("threadId").GetString()!, row.GetProperty("clientId").GetString()!); }
        Assert.True(new FileInfo(file).Length > 64L * 1024 * 1024);
        await using (var reopened = new AttachmentStore(documents, files, capacity, clock))
        { Assert.Equal(id, (await reopened.ResolveAsync(scope, [id])).Single().File.Id); await reopened.ConfirmPinAsync(scope, row.GetProperty("threadId").GetString()!, row.GetProperty("clientId").GetString()!); }
        await using var input = File.OpenRead(file); using var saved = await JsonDocument.ParseAsync(input, cancellationToken: ct); var entry = saved.RootElement.GetProperty("entries").EnumerateObject().Single().Value;
        Assert.Equal(64 * 1024 * 1024, entry.GetProperty("padding").GetString()!.Length); Assert.True(entry.GetProperty("pins")[0].GetProperty("confirmed").GetBoolean()); Assert.Equal("a", await File.ReadAllTextAsync(entry.GetProperty("data").GetProperty("path").GetString()!, ct));
    }
    [Fact(Timeout = 30000)]
    public async Task StreamingPrivateDocumentFailureOrCancellationCannotReplaceThePreviousReadableState()
    {
        var ct = TestContext.Current.CancellationToken; using var home = new TestDirectory(); var documents = new PrivateDocuments(home.Root); await documents.WriteAsync("uploads.json", "original"u8.ToArray(), ct);
        await Assert.ThrowsAsync<IOException>(() => documents.WriteStreamAsync("uploads.json", async (stream, token) => { await stream.WriteAsync("partial"u8.ToArray(), token); throw new IOException("Synthetic writer failure"); }, ct));
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(home.Root, "uploads.json"), ct));
        using var cancelled = new CancellationTokenSource(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => documents.WriteStreamAsync("uploads.json", async (stream, token) => { await stream.WriteAsync("cancelled"u8.ToArray(), token); cancelled.Cancel(); }, cancelled.Token));
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(home.Root, "uploads.json"), ct)); Assert.Single(Directory.GetFiles(home.Root));
    }
    [Fact(Timeout = 30000)]
    public async Task UploadMetadataUnknownUtf16FieldsSurviveResolvePinAndRestartWithOriginalProofIntact()
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); var row = corpus.RootElement.GetProperty("utf16"); var root = Home(row); var scope = row.GetProperty("scope").GetString()!; var id = row.GetProperty("uploaded").GetProperty("id").GetString()!;
        var documents = new AttachmentDocuments(new PrivateDocuments(root)); var files = new PrivateAttachmentFiles(root); var capacity = new StorageCapacity(new Space(), 0); var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(corpus.RootElement.GetProperty("now").GetInt64()) };
        await using (var store = new AttachmentStore(documents, files, capacity, clock)) { Assert.Equal(id, (await store.ResolveAsync(scope, [id])).Single().File.Id); await store.PinAsync(scope, [id], row.GetProperty("threadId").GetString()!, "second-client"); }
        await using (var store = new AttachmentStore(documents, files, capacity, clock)) { Assert.Equal(id, (await store.ResolveAsync(scope, [id])).Single().File.Id); await store.ConfirmPinAsync(scope, row.GetProperty("threadId").GetString()!, "second-client"); }
        using var saved = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, "uploads.json"), ct)); var entry = saved.RootElement.GetProperty("entries").EnumerateObject().Single().Value;
        Assert.Equal("\ud800", entry.GetProperty("padding").Deserialize<string>(ApiJson.Wire)); Assert.Equal("\ud900", entry.GetProperty("data").GetProperty("extra").Deserialize<string>(ApiJson.Wire));
        var original = entry.GetProperty("pins").EnumerateArray().Single(pin => pin.GetProperty("clientUserMessageId").GetString() == row.GetProperty("clientId").GetString()); Assert.Equal("\udfff", original.GetProperty("privateNote").Deserialize<string>(ApiJson.Wire)); Assert.Equal("\udfff", original.GetProperty("origin").GetProperty("extra").Deserialize<string>(ApiJson.Wire)); Assert.Equal(2, entry.GetProperty("pins").GetArrayLength());
    }
    [Fact(Timeout = 30000)]
    public async Task IncompleteUploadWithUnknownUtf16MetadataCompletesAndReopensLikeTheActualLegacyStore()
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); var row = corpus.RootElement.GetProperty("partial"); var root = Home(row); var scope = row.GetProperty("scope").GetString()!;
        var documents = new AttachmentDocuments(new PrivateDocuments(root)); var files = new PrivateAttachmentFiles(root); var capacity = new StorageCapacity(new Space(), 0); var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(corpus.RootElement.GetProperty("now").GetInt64()) };
        UploadedAttachment complete;
        await using (var store = new AttachmentStore(documents, files, capacity, clock)) complete = await store.CompleteAsync(scope, row.GetProperty("operationId").GetString()!, 1, Convert.ToHexStringLower(SHA256.HashData("a"u8)), token: ct);
        // The API contract has five public fields. Opaque private metadata stays
        // on disk (asserted below), even when the old store's raw object has it.
        Assert.Equal(row.GetProperty("completed").Deserialize<UploadedAttachment>(ApiJson.Wire), complete);
        await using (var reopened = new AttachmentStore(documents, files, capacity, clock)) Assert.Equal(complete.Id, (await reopened.ResolveAsync(scope, [complete.Id])).Single().File.Id);
        using var saved = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, "uploads.json"), ct)); Assert.Equal("\udfff", saved.RootElement.GetProperty("entries").EnumerateObject().Single().Value.GetProperty("data").GetProperty("extra").Deserialize<string>(ApiJson.Wire));
    }
    [Theory(Timeout = 30000)]
    [InlineData("release")]
    [InlineData("token")]
    [InlineData("origin")]
    [InlineData("confirmed")]
    public async Task RefusedPinWithUnknownOriginFieldsUsesTheLegacyImmutableProofAndPreservesConcurrentChanges(string change)
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); var row = corpus.RootElement.GetProperty("refused").EnumerateArray().Single(value => value.GetProperty("change").GetString() == change); var root = Home(row); var scope = row.GetProperty("scope").GetString()!;
        var id = row.GetProperty("uploaded").GetProperty("id").GetString()!; var thread = row.GetProperty("threadId").GetString()!; var client = row.GetProperty("clientId").GetString()!; var origin = row.GetProperty("origin").Deserialize<AttachmentPinOrigin>(ApiJson.Wire)!;
        await using var store = new AttachmentStore(new AttachmentDocuments(new PrivateDocuments(root)), new PrivateAttachmentFiles(root), new(new Space(), 0), new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(corpus.RootElement.GetProperty("now").GetInt64()) });
        var result = await store.ReconcileRefusedPinsAsync(async (_, _) => { if (change == "token") await store.PinAsync(scope, [id], thread, client, origin); else if (change == "origin") await store.PinAsync(scope, [id], thread, client, origin with { PayloadHash = new string('c', 24) }); else if (change == "confirmed") await store.ConfirmPinAsync(scope, thread, client); return true; });
        Assert.Equal(row.GetProperty("expected").GetProperty("examined").GetInt32(), result.Examined); Assert.Equal(row.GetProperty("expected").GetProperty("released").GetInt32(), result.Released);
        using var saved = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, "uploads.json"), ct)); var pins = saved.RootElement.GetProperty("entries").EnumerateObject().Single().Value.GetProperty("pins"); Assert.Equal(change == "release" ? 0 : 1, pins.GetArrayLength());
    }
    [Fact(Timeout = 30000)]
    public async Task SnapshotCancellationAndAnyExistingOwnershipRecordCannotLeaveOrReclaimAPartialLock()
    {
        var ct = TestContext.Current.CancellationToken; using var home = new TestDirectory(); Directory.CreateDirectory(home.Root); using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StateLease.AcquireSnapshotAsync(home.Root, Guid.NewGuid().ToString(), cancelled.Token)); Assert.Empty(Directory.EnumerateFileSystemEntries(home.Root));
        foreach (var value in new[] { "", "not-json", "{\"pid\":99999999,\"port\":17900}", "{\"pid\":1,\"kind\":\"snapshot\"}" })
        { await File.WriteAllTextAsync(Path.Combine(home.Root, "instance.lock"), value, ct); await Assert.ThrowsAsync<SnapshotInUseException>(() => new PrivateStateBackup(home.Root, new(new Space(), 0)).CreateAsync(ct)); Assert.Equal(value, await File.ReadAllTextAsync(Path.Combine(home.Root, "instance.lock"), ct)); Assert.Single(Directory.EnumerateFileSystemEntries(home.Root)); }
    }
    [Fact(Timeout = 30000)]
    public async Task SnapshotHoldsTheSharedLeaseThroughCancelledUncooperativeIoAndAllowsAnExplicitRetry()
    {
        var ct = TestContext.Current.CancellationToken; using var home = new TestDirectory(); Directory.CreateDirectory(home.Root); await File.WriteAllTextAsync(Path.Combine(home.Root, "opaque"), "unchanged", ct);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var space = new Space { Before = async () => { entered.TrySetResult(); await release.Task; } };
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(ct); var pending = new PrivateStateBackup(home.Root, new(space, 0)).CreateAsync(cancelled.Token);
        try
        {
            await entered.Task.WaitAsync(ct); await Assert.ThrowsAsync<IOException>(() => StateLease.AcquireAsync(home.Root, 17900, ct)); await Assert.ThrowsAsync<SnapshotInUseException>(() => new PrivateStateBackup(home.Root, new(new Space(), 0)).CreateAsync(ct));
            cancelled.Cancel(); Assert.False(pending.IsCompleted); Assert.True(File.Exists(Path.Combine(home.Root, "instance.lock"))); release.TrySetResult(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.False(File.Exists(Path.Combine(home.Root, "instance.lock"))); var result = await new PrivateStateBackup(home.Root, new(new Space(), 0)).CreateAsync(ct); Assert.True(File.Exists(Path.Combine(result.BackupPath, "manifest.json"))); Assert.Equal("unchanged", await File.ReadAllTextAsync(Path.Combine(home.Root, "opaque"), ct));
        }
        finally { release.TrySetResult(); try { await pending; } catch (OperationCanceledException) { } }
    }
    [Theory(Timeout = 30000)]
    [InlineData("source")]
    [InlineData("owner")]
    [InlineData("reserve")]
    public async Task SnapshotChangedSourceLostOwnershipAndCapacityFailureCannotPublishOrEraseTheSource(string failure)
    {
        var ct = TestContext.Current.CancellationToken; using var home = new TestDirectory(); Directory.CreateDirectory(home.Root); await File.WriteAllTextAsync(Path.Combine(home.Root, "a"), "before", ct); await File.WriteAllTextAsync(Path.Combine(home.Root, "b"), "untouched", ct);
        var space = new Space(); space.Before = async () => { if (space.Calls != 2) return; if (failure == "source") await File.WriteAllTextAsync(Path.Combine(home.Root, "a"), "after", ct); else if (failure == "owner") await File.WriteAllTextAsync(Path.Combine(home.Root, "instance.lock"), "replacement-owner", ct); else space.Available = 0; };
        await Assert.ThrowsAnyAsync<Exception>(() => new PrivateStateBackup(home.Root, new(space, 0)).CreateAsync(ct));
        Assert.Equal(failure == "source" ? "after" : "before", await File.ReadAllTextAsync(Path.Combine(home.Root, "a"), ct)); Assert.Equal("untouched", await File.ReadAllTextAsync(Path.Combine(home.Root, "b"), ct)); Assert.All(Directory.GetDirectories(Path.Combine(home.Root, ".backups")), path => Assert.EndsWith(".incomplete", path));
        if (failure == "owner") Assert.Equal("replacement-owner", await File.ReadAllTextAsync(Path.Combine(home.Root, "instance.lock"), ct)); else Assert.False(File.Exists(Path.Combine(home.Root, "instance.lock")));
    }
    [Fact(Timeout = 30000)]
    public void SnapshotArchiveCancellationInterruptsTheRealSqliteVmBeforeAReceiptCanBeReturned()
    {
        using var db = new SqliteConnection("Data Source=:memory:"); db.Open(); using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken); bool entered = false;
        db.CreateFunction("cancel_started", () => { entered = true; cancelled.Cancel(); return 1; });
        using (var setup = db.CreateCommand()) { setup.CommandText = "PRAGMA user_version=1; CREATE TABLE metadata(kind TEXT); INSERT INTO metadata VALUES('operations'); CREATE VIEW receipts AS WITH RECURSIVE seq(n) AS (SELECT cancel_started() UNION ALL SELECT n+1 FROM seq WHERE n<100000) SELECT 'aaaaaaaaaaaaaaaaaaaaaaaa' AS key,json_object('sum',sum(n)) AS value,'invalid' AS digest FROM seq;"; setup.ExecuteNonQuery(); }
        // An in-memory database uses memory journal mode. Use the same real
        // connection with a file-backed DELETE database below for the full checker.
        using var home = new TestDirectory(); Directory.CreateDirectory(home.Root); using var file = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(home.Root, "operations.archive.sqlite"), Pooling = false }.ToString()); file.Open();
        db.BackupDatabase(file); file.CreateFunction("cancel_started", () => { entered = true; cancelled.Cancel(); return 1; });
        var failure = Assert.Throws<OperationCanceledException>(() => PrivateStateBackup.ArchiveDigest(file, "operations", cancelled.Token)); Assert.True(entered); Assert.IsType<SqliteException>(failure.InnerException); Assert.Equal(9, ((SqliteException)failure.InnerException!).SqliteErrorCode);
    }
    [Fact(Timeout = 30000)]
    public async Task SnapshotRejectsActualLegacyLinkedRootsBackupsAndArchiveSidecarsWithoutTouchingTargets()
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct);
        foreach (var row in corpus.RootElement.GetProperty("links").EnumerateArray())
        {
            var root = Home(row); var marker = row.GetProperty("marker").GetString()!; Assert.StartsWith(row.GetProperty("ownedRoot").GetString()! + Path.DirectorySeparatorChar, marker);
            await Assert.ThrowsAnyAsync<Exception>(() => new PrivateStateBackup(root, new(new Space(), 0)).CreateAsync(ct)); Assert.Equal("NEVER_CHANGE_LINK_TARGET", await File.ReadAllTextAsync(marker, ct));
        }
    }
    [Fact(Timeout = 30000)]
    public async Task RestoredSnapshotReopensTheOriginalPermanentPhonePinnedUploadAndUnknownReceiptWithoutDispatch()
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); var row = corpus.RootElement.GetProperty("cases").EnumerateArray().Single(value => value.GetProperty("name").GetString() == "restore"); var root = Home(row);
        var snapshot = await new PrivateStateBackup(root, new(new Space(), 0)).CreateAsync(ct); var retired = root + "-retired-" + Guid.NewGuid().ToString("N"); Assert.StartsWith(row.GetProperty("ownedRoot").GetString()! + Path.DirectorySeparatorChar, retired);
        Directory.Move(root, retired); Directory.CreateDirectory(root);
        var data = Path.Combine(retired, ".backups", Path.GetFileName(snapshot.BackupPath), "data");
        foreach (var folder in Directory.GetDirectories(data, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(root, Path.GetRelativePath(data, folder)));
        foreach (var file in Directory.GetFiles(data, "*", SearchOption.AllDirectories)) File.Copy(file, Path.Combine(root, Path.GetRelativePath(data, file)), overwrite: false);
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(corpus.RootElement.GetProperty("now").GetInt64()).AddDays(10) }; var documents = new PrivateDocuments(root); var authorization = new DeviceAuthorization(documents, clock); await authorization.InitializeAsync("different-source", ct);
        var prior = row.GetProperty("session"); Assert.Equal(prior.GetProperty("serverId").GetString(), authorization.Identity.ServerId); Assert.Equal(prior.GetProperty("accountEpoch").GetString(), authorization.Identity.AccountEpoch);
        var refreshed = await authorization.RefreshAsync(new(prior.GetProperty("refreshToken").GetString()!, Guid.NewGuid().ToString()), new(1, authorization.Identity.ServerId, authorization.Identity.AccountEpoch, new()), ct); Assert.Equal(prior.GetProperty("deviceId").GetString(), refreshed.DeviceId); Assert.Equal(DeviceAuthorization.PermanentDeviceExpiry, refreshed.RefreshExpiresAt);
        int dispatches = 0; var scope = row.GetProperty("scope").GetString()!;
        await using (var journal = new CommandJournal(documents, new SqliteReceiptArchive(root, "operations")))
        { var result = await journal.ExecuteAsync(scope, row.GetProperty("operationId").GetString()!, row.GetProperty("payload"), CommandAction.Send, () => { dispatches++; throw new InvalidOperationException("An unknown original cannot dispatch again."); }, cancellationToken: ct); Assert.Equal(CommandState.Uncertain, result.Status); }
        await using (var claims = new QueueClaims(documents, clock)) Assert.Single(await claims.PageAsync(scope, row.GetProperty("threadId").GetString()!, "synthetic-source", ct));
        await using (var uploads = new AttachmentStore(new AttachmentDocuments(documents), new PrivateAttachmentFiles(root), new(new Space(), 0), clock)) Assert.Equal(row.GetProperty("upload").GetProperty("id").GetString(), (await uploads.ResolveAsync(scope, [row.GetProperty("upload").GetProperty("id").GetString()!])).Single().File.Id);
        Assert.Equal(0, dispatches);
        await File.WriteAllBytesAsync(Path.Combine(Fixtures, "backup-restored-csharp.json"), JsonSerializer.SerializeToUtf8Bytes(new { root, scope, operationId = row.GetProperty("operationId"), payload = row.GetProperty("payload"), session = prior, refreshed, threadId = row.GetProperty("threadId"), uploadId = row.GetProperty("upload").GetProperty("id") }, ApiJson.Wire), ct);
    }
    private static string ServerExecutable()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "CodexMobile.slnx"))) return Path.Combine(directory.FullName, "server", "CodexMobile.Server", "bin", "Release", "net10.0", OperatingSystem.IsWindows() ? "CodexMobile.Server.exe" : "CodexMobile.Server");
        throw new InvalidOperationException("The built server executable is required.");
    }
    [Fact(Timeout = 30000)]
    public async Task StandaloneCSharpBackupCommandSelectsOnlyItsPrivateStateAndNeverRendersCorruptCredentials()
    {
        var ct = TestContext.Current.CancellationToken; using var home = new TestDirectory(); Directory.CreateDirectory(home.Root); var file = Path.Combine(home.Root, "devices.json"); await File.WriteAllTextAsync(file, "{\"schema\":7,\"private\":\"NEVER_EXPOSE_BACKUP_CREDENTIAL\"}", ct);
        async Task<(int Exit, string Output, string Error)> Run()
        {
            var start = new ProcessStartInfo(ServerExecutable()) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = home.Root }; start.ArgumentList.Add("--storage-backup"); start.Environment["CODEX_MOBILE_STATE"] = home.Root; start.Environment["CODEX_MOBILE_UPLOAD_RESERVE_BYTES"] = "1048576";
            using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEndAsync(ct); var error = process.StandardError.ReadToEndAsync(ct);
            try { await process.WaitForExitAsync(ct); return (process.ExitCode, await output, await error); }
            finally { if (!process.HasExited) { process.Kill(); await process.WaitForExitAsync(CancellationToken.None); } }
        }
        var refused = await Run(); Assert.Equal(1, refused.Exit); Assert.Empty(refused.Output); Assert.DoesNotContain("NEVER_EXPOSE_BACKUP_CREDENTIAL", refused.Error); Assert.Contains("No successful snapshot", refused.Error); Assert.False(File.Exists(Path.Combine(home.Root, "instance.lock")));
        await File.WriteAllTextAsync(file, "{\"schema\":1}", ct); var accepted = await Run(); Assert.Equal(0, accepted.Exit); Assert.Empty(accepted.Error); using var result = JsonDocument.Parse(accepted.Output); Assert.StartsWith(Path.Combine(home.Root, ".backups") + Path.DirectorySeparatorChar, result.RootElement.GetProperty("backupPath").GetString()); Assert.DoesNotContain("sha256", accepted.Output); Assert.DoesNotContain("NEVER_EXPOSE_BACKUP_CREDENTIAL", accepted.Output);
    }
}
