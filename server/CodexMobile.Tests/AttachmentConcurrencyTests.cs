using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Infrastructure.Attachments;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Infrastructure.Codex.History;
using Xunit;

namespace CodexMobile.Tests;

public sealed partial class AttachmentStoreTests
{
    private sealed class PauseFiles(IAttachmentFiles inner) : IAttachmentFiles
    {
        public string? PausedPath; public int Reads;
        public TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task InitializeAsync() => inner.InitializeAsync();
        public string AllocatePath(string id, string safeName) => inner.AllocatePath(id, safeName);
        public string NormalizePath(string path) => inner.NormalizePath(path);
        public void AssertOwnedPath(string path) => inner.AssertOwnedPath(path);
        public Task<bool> IsAllocatedAsync(string path) => inner.IsAllocatedAsync(path);
        public Task CreateEmptyAsync(string path) => inner.CreateEmptyAsync(path);
        public Task RemoveAsync(string path) => inner.RemoveAsync(path);
        public IUploadFile Open(string path, bool writable) => path == PausedPath && !writable ? new Paused(this, inner.Open(path, writable)) : inner.Open(path, writable);
        private sealed class Paused(PauseFiles owner, IUploadFile file) : IUploadFile
        {
            public UploadFileIdentity Identity() => file.Identity();
            public async Task<int> ReadAsync(Memory<byte> bytes, long offset, CancellationToken cancellationToken)
            { var count = await file.ReadAsync(bytes, offset, cancellationToken); if (count == 0) { owner.Reads++; owner.Entered.TrySetResult(); await owner.Release.Task.WaitAsync(cancellationToken); } return count; }
            public Task WriteAsync(ReadOnlyMemory<byte> bytes, long offset, CancellationToken cancellationToken) => file.WriteAsync(bytes, offset, cancellationToken);
            public void Flush() => file.Flush();
            public bool MatchesVisibleObject(UploadFileIdentity expected) => file.MatchesVisibleObject(expected);
            public void Dispose() => file.Dispose();
        }
    }
    private sealed class UploadFixture : IAsyncDisposable
    {
        public readonly TestDirectory Directory = new(); public readonly TestClock Clock = new() { Now = DateTimeOffset.FromUnixTimeMilliseconds(1000) };
        public readonly FaultDocuments Documents; public readonly PauseFiles Files; public AttachmentStore Store;
        private readonly StorageCapacity capacity = new(new Space(), 1024);
        public UploadFixture() { Documents = new(new PrivateDocuments(Directory.Root)); Files = new(new PrivateAttachmentFiles(Directory.Root)); Store = Reopen(); }
        public AttachmentStore Reopen(int budget = 64 * 1024 * 1024) => new(Documents, Files, capacity, Clock, maximumMetadataBytes: budget);
        public async Task<(string Operation, string Path, byte[] Bytes)> PrepareAsync(string name)
        {
            var operation = Guid.NewGuid().ToString(); var bytes = new byte[131089]; Array.Fill(bytes, (byte)37);
            await Store.BeginAsync("epoch:device", new BeginAttachmentTransfer(operation, name, "application/octet-stream", bytes.Length));
            await Store.AppendAsync("epoch:device", operation, 0, Convert.ToBase64String(bytes), token: TestContext.Current.CancellationToken);
            using var state = JsonDocument.Parse((await Documents.ReadAsync("uploads.json", 64 * 1024 * 1024))!);
            var path = state.RootElement.GetProperty("transfers").EnumerateObject().Single(row => row.Value.GetProperty("data").GetProperty("name").GetString() == name).Value.GetProperty("data").GetProperty("path").GetString()!;
            return (operation, path, bytes);
        }
        public Task<UploadedAttachment> Finish((string Operation, string Path, byte[] Bytes) row) => Store.CompleteAsync("epoch:device", row.Operation, row.Bytes.Length, Convert.ToHexStringLower(SHA256.HashData(row.Bytes)), token: TestContext.Current.CancellationToken);
        public async ValueTask DisposeAsync() { Files.Release.TrySetResult(); await Store.DisposeAsync(); Directory.Dispose(); }
    }
    [Fact(Timeout = 15000)]
    public async Task WholeFileVerificationPreservesUnrelatedWorkAndSerializesSameTransferAndShutdown()
    {
        await using var fixture = new UploadFixture(); var slow = await fixture.PrepareAsync("slow.bin"); var cancel = await fixture.PrepareAsync("cancel.bin");
        fixture.Files.PausedPath = slow.Path; var finish = fixture.Finish(slow); await fixture.Files.Entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        var duplicate = fixture.Finish(slow); var append = fixture.Store.AppendAsync("epoch:device", slow.Operation, 0, Convert.ToBase64String(slow.Bytes), token: TestContext.Current.CancellationToken);
        Assert.False(duplicate.IsCompleted); Assert.False(append.IsCompleted);
        var unrelated = await AttachmentStoreFixture.UploadAsync(fixture.Store, "other-device", "other.txt", "text/plain", "independent"u8.ToArray(), TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        await fixture.Store.CancelAsync("epoch:device", cancel.Operation).WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        Assert.Equal(unrelated.Id, Assert.Single(await fixture.Store.ResolveAsync("other-device", [unrelated.Id])).File.Id);
        var disposal = fixture.Store.DisposeAsync().AsTask(); Assert.False(disposal.IsCompleted);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => fixture.Store.ExpireAsync());
        fixture.Files.Release.TrySetResult(); var accepted = await finish; Assert.Equal(accepted.Id, (await duplicate).Id); Assert.Equal(slow.Bytes.Length, (await append).Offset); await disposal;
        Assert.Equal(1, fixture.Files.Reads);
    }
    [Fact(Timeout = 15000)]
    public async Task ChangedBytesAfterHashCannotCommitAndTheFailedVerifierCanResume()
    {
        await using var fixture = new UploadFixture(); var row = await fixture.PrepareAsync("changed.bin"); fixture.Files.PausedPath = row.Path;
        var finish = fixture.Finish(row); await fixture.Files.Entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(row.Path, new byte[row.Bytes.Length], TestContext.Current.CancellationToken); File.SetLastWriteTimeUtc(row.Path, DateTime.UtcNow.AddSeconds(5));
        fixture.Files.Release.TrySetResult(); Assert.Equal("upload_changed", (await Assert.ThrowsAsync<ApiFault>(() => finish)).Code);
        using (var state = JsonDocument.Parse((await fixture.Documents.ReadAsync("uploads.json", 64 * 1024 * 1024, TestContext.Current.CancellationToken))!)) { Assert.Empty(state.RootElement.GetProperty("entries").EnumerateObject()); Assert.Single(state.RootElement.GetProperty("transfers").EnumerateObject()); }
        await File.WriteAllBytesAsync(row.Path, row.Bytes, TestContext.Current.CancellationToken); fixture.Files.PausedPath = null; Assert.Equal(row.Bytes.Length, (await fixture.Finish(row)).Size);
    }
    [Fact(Timeout = 15000)]
    public async Task StaleHistoryProofAndFailedPinWritesNeverReleaseANewerReservation()
    {
        await using var fixture = new UploadFixture(); var row = await fixture.PrepareAsync("pinned.bin"); var file = await fixture.Finish(row);
        var token = await fixture.Store.PinAsync("epoch:device", [file.Id], "chat", "client"); await fixture.Store.ConfirmPinAsync("epoch:device", "chat", "client", token);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var answer = new TaskCompletionSource<AttachmentDeliveryEvidence>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconciliation = fixture.Store.ReconcileConfirmedPinsAsync((_, _, _) => { entered.SetResult(); return answer.Task; }); await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        var current = await fixture.Store.RearmPinsAsync("epoch:device", "chat", "client"); await fixture.Store.ConfirmPinAsync("epoch:device", "chat", "client", current);
        answer.SetResult(AttachmentDeliveryEvidence.Absent); Assert.Equal(0, (await reconciliation).Released);
        fixture.Documents.Failure = "before"; await Assert.ThrowsAsync<AttachmentStorageException>(() => fixture.Store.UnpinAsync("epoch:device", "chat", "client", current)); fixture.Documents.Failure = null;
        await AttachmentStoreFixture.UploadAsync(fixture.Store, "another", "unrelated", "text/plain", "other"u8.ToArray(), TestContext.Current.CancellationToken);
        fixture.Clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(86402000); await fixture.Store.ExpireAsync(); await fixture.Store.DisposeAsync(); fixture.Store = fixture.Reopen(); await fixture.Store.ExpireAsync();
        Assert.Equal(row.Bytes, await File.ReadAllBytesAsync(Assert.Single(await fixture.Store.ResolveAsync("epoch:device", [file.Id])).Path, TestContext.Current.CancellationToken));
    }
    [Fact(Timeout = 15000)]
    public async Task PrivateWritableHardlinksCannotChangeAProtectedFileWhileHistoricalReadsStaySupported()
    {
        using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "upload-hardlink-cases.json"), TestContext.Current.CancellationToken));
        foreach (var row in fixture.RootElement.EnumerateArray())
        {
            var root = row.GetProperty("root").GetString()!; Assert.StartsWith(Path.GetFullPath(Fixtures) + Path.DirectorySeparatorChar, Path.GetFullPath(root));
            var documents = new PrivateDocuments(root); var files = new PrivateAttachmentFiles(root); await using var store = new AttachmentStore(documents, files, new(new Space(), 0), new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(1000) });
            await Assert.ThrowsAsync<IOException>(() => store.AppendAsync("epoch:device", Text(row, "operationId")!, 8, Text(row, "remaining")!, token: TestContext.Current.CancellationToken));
            Assert.Equal(Convert.FromBase64String(Text(row, "sentinelBytes")!), await File.ReadAllBytesAsync(Text(row, "sentinel")!, TestContext.Current.CancellationToken));
            using var state = JsonDocument.Parse((await documents.ReadAsync("uploads.json", 64 * 1024 * 1024, TestContext.Current.CancellationToken))!);
            var path = state.RootElement.GetProperty("transfers").EnumerateObject().Single().Value.GetProperty("data").GetProperty("path").GetString()!;
            var media = new NativeAttachment(new("id", "item", "private.txt", "file", null, true, null), new("file", path));
            Assert.Equal(Convert.FromBase64String(Text(row, "sentinelBytes")!), (await HistoricalMediaReader.ReadAsync(media, new(Path.Combine(root, "uploads")), cancellationToken: TestContext.Current.CancellationToken)).Data);
        }
    }
    [Fact(Timeout = 15000)]
    public async Task MetadataBudgetNeverPublishesAStateThatCannotRestart()
    {
        await using var fixture = new UploadFixture(); await fixture.Store.DisposeAsync(); fixture.Store = fixture.Reopen(2048); var accepted = new List<UploadedAttachment>(); var refused = false;
        for (var index = 0; index < 20; index++)
        {
            try { accepted.Add(await AttachmentStoreFixture.UploadAsync(fixture.Store, "device", "metadata-" + index, "text/plain", "a"u8.ToArray(), TestContext.Current.CancellationToken)); }
            catch (AttachmentStorageException) { refused = true; break; }
        }
        Assert.True(refused); Assert.NotEmpty(accepted); Assert.True(new FileInfo(Path.Combine(fixture.Directory.Root, "uploads.json")).Length <= 2048);
        await fixture.Store.DisposeAsync(); fixture.Store = fixture.Reopen(2048);
        Assert.Equal(accepted.Select(value => value.Id), (await fixture.Store.ResolveAsync("device", accepted.Select(value => value.Id).ToArray())).Select(value => value.File.Id));
        using var state = JsonDocument.Parse((await fixture.Documents.ReadAsync("uploads.json", 2048, TestContext.Current.CancellationToken))!);
        var paths = new[] { "entries", "transfers" }.SelectMany(key => state.RootElement.GetProperty(key).EnumerateObject())
            .Select(row => row.Value.GetProperty("data").GetProperty("path").GetString()!).Order(StringComparer.Ordinal);
        Assert.Equal(paths, System.IO.Directory.GetFiles(Path.Combine(fixture.Directory.Root, "uploads")).Order(StringComparer.Ordinal));
    }
    [Fact(Timeout = 10000)]
    public async Task CapacityMeasuresTheActualLongPrivateDirectoryAndReleasesFailedReservations()
    {
        using var fixture = new TestDirectory(); var root = Path.Combine(fixture.Root, new string('a', 90), new string('b', 90), new string('c', 90)); new PrivateDocuments(root);
        var measured = await new FileSystemSpaceProbe(root).AvailableBytesAsync(TestContext.Current.CancellationToken); Assert.True(measured >= 0);
        var space = new Space(); var capacity = new StorageCapacity(space, 1024);
        await Assert.ThrowsAsync<IOException>(() => capacity.WithWriteAsync(17, () => Task.FromException<int>(new IOException()), TestContext.Current.CancellationToken)); Assert.Equal(0, (await capacity.SnapshotAsync(TestContext.Current.CancellationToken)).ReservedBytes);
        space.Measurable = false; Assert.Equal(5, await capacity.WithWriteAsync(0, () => Task.FromResult(5), TestContext.Current.CancellationToken)); Assert.False((await capacity.SnapshotAsync(TestContext.Current.CancellationToken)).MeasurementAvailable);
        Assert.Equal("storage_capacity_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => capacity.WithWriteAsync(1, () => Task.FromResult(5), TestContext.Current.CancellationToken))).Code);
        space.Measurable = true; space.Available = BigInteger.One << 80; var snapshot = await capacity.SnapshotAsync(TestContext.Current.CancellationToken); Assert.Equal(StorageCapacity.MaximumSafeInteger, snapshot.AvailableBytes); Assert.True(snapshot.PrecisionClamped);
    }
    [Fact(Timeout = 10000)]
    public async Task CapacityReservationSnapshotsAndOperatorConfigurationMatchActualLegacy()
    {
        using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "upload-capacity-cases.json"), TestContext.Current.CancellationToken));
        foreach (var row in fixture.RootElement.GetProperty("reserves").EnumerateArray())
        {
            if (row.TryGetProperty("error", out var error)) Assert.Equal(error.GetString(), Assert.Throws<ArgumentException>(() => StorageCapacity.ParseReserve(Text(row, "input"))).Message);
            else Assert.Equal(row.GetProperty("expected").GetInt64(), StorageCapacity.ParseReserve(Text(row, "input")));
        }
        foreach (var row in fixture.RootElement.GetProperty("capacities").EnumerateArray())
        {
            var value = Text(row, "available"); var space = new Space { Measurable = value is not null, Available = value is null ? 0 : BigInteger.Parse(value) }; var capacity = new StorageCapacity(space, 1024);
            void Same(JsonElement expected, object actual) => Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(expected.GetRawText()), JsonSerializer.SerializeToNode(actual, ApiJson.Wire)));
            Same(row.GetProperty("snapshot"), await capacity.SnapshotAsync(TestContext.Current.CancellationToken));
            try { var snapshot = await capacity.WithWriteAsync(9, () => capacity.SnapshotAsync(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken); Same(row.GetProperty("reserved"), snapshot); }
            catch (ApiFault error) { var expected = row.GetProperty("error"); Assert.Equal(expected.GetProperty("code").GetString(), error.Code); Assert.Equal(expected.GetProperty("status").GetInt32(), error.Status); Assert.Equal(expected.GetProperty("message").GetString(), error.Message); Assert.True(error.Retryable); }
            Assert.True(await capacity.WithWriteAsync(0, () => Task.FromResult(true), TestContext.Current.CancellationToken)); Same(row.GetProperty("after"), await capacity.SnapshotAsync(TestContext.Current.CancellationToken));
        }
    }
}
