using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Infrastructure.Attachments;
using CodexMobile.Infrastructure.Codex.Queues;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeQueueImageTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
    [Fact(Timeout = 60000)]
    public async Task DesktopQueueImageDisplayBytesModelPathsAndTransportBoundsMatchActualLegacyWithoutChangingUploads()
    {
        var ct = TestContext.Current.CancellationToken; using var cases = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "queue-image-cases.json"), ct)); Assert.Equal(8, cases.RootElement.GetArrayLength());
        using var directory = new TestDirectory(); var files = new PrivateAttachmentFiles(directory.Root); await files.InitializeAsync(); var images = new NativeQueueImages(files);
        foreach (var row in cases.RootElement.EnumerateArray())
        {
            var source = row.GetProperty("file"); var owned = files.AllocatePath(Guid.NewGuid().ToString(), "image.bin"); await files.CreateEmptyAsync(owned);
            var bytes = await File.ReadAllBytesAsync(source.GetProperty("path").GetString()!, ct); await File.WriteAllBytesAsync(owned, bytes, ct);
            var upload = new ResolvedUpload(source.Deserialize<UploadedAttachment>(ApiJson.Wire)!, owned);
            if (row.TryGetProperty("error", out var error))
            {
                var fault = await Assert.ThrowsAsync<ApiFault>(() => images.ReadAsync(upload, ct)); Assert.Equal(error.GetProperty("status").GetInt32(), fault.Status); Assert.Equal(error.GetProperty("code").GetString(), fault.Code);
                var measured = await Assert.ThrowsAsync<ApiFault>(() => images.MeasureAsync(upload, ct)); Assert.Equal(fault.Status, measured.Status); Assert.Equal(fault.Code, measured.Code);
            }
            else
            {
                var expected = NativeQueueCommandPeer.Node(row.GetProperty("result"))!.AsObject(); expected["localPath"] = owned;
                Assert.Equal(upload.File.Size, await images.MeasureAsync(upload, ct));
                NativeQueueCommandTests.Same(NativeQueueCommandPeer.Element(expected), await images.ReadAsync(upload, ct), row.GetProperty("name").GetString()!);
            }
            Assert.Equal(bytes, await File.ReadAllBytesAsync(owned, ct));
        }
    }
    private sealed class ChangingFiles(IAttachmentFiles inner, Action<string> change) : IAttachmentFiles
    {
        public Task InitializeAsync() => inner.InitializeAsync(); public string AllocatePath(string id, string name) => inner.AllocatePath(id, name);
        public string NormalizePath(string path) => inner.NormalizePath(path); public void AssertOwnedPath(string path) => inner.AssertOwnedPath(path);
        public Task<bool> IsAllocatedAsync(string path) => inner.IsAllocatedAsync(path); public Task CreateEmptyAsync(string path) => inner.CreateEmptyAsync(path); public Task RemoveAsync(string path) => inner.RemoveAsync(path);
        public IUploadFile Open(string path, bool writable) => new Changed(inner.Open(path, writable), path, change);
        private sealed class Changed(IUploadFile file, string path, Action<string> change) : IUploadFile
        {
            private bool changed;
            public UploadFileIdentity Identity() => file.Identity(); public bool MatchesVisibleObject(UploadFileIdentity expected) => file.MatchesVisibleObject(expected);
            public async Task<int> ReadAsync(Memory<byte> bytes, long offset, CancellationToken ct)
            { var count = await file.ReadAsync(bytes, offset, ct); if (!changed) { changed = true; change(path); } return count; }
            public Task WriteAsync(ReadOnlyMemory<byte> bytes, long offset, CancellationToken ct) => file.WriteAsync(bytes, offset, ct); public void Flush() => file.Flush(); public void Dispose() => file.Dispose();
        }
    }
    [Fact(Timeout = 30000)]
    public async Task QueueImagesRejectSameSizeContentChangesVisibleReplacementAndPreCanceledReads()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); var files = new PrivateAttachmentFiles(directory.Root); await files.InitializeAsync();
        foreach (var replace in new[] { false, true })
        {
            var path = files.AllocatePath(Guid.NewGuid().ToString(), "image.bin"); await files.CreateEmptyAsync(path); await File.WriteAllBytesAsync(path, new byte[] { 1, 2, 3 }, ct);
            var changing = new ChangingFiles(files, current =>
            {
                if (replace) { File.Move(current, current + ".original"); File.WriteAllBytes(current, [4, 5, 6]); }
                else { using var writer = files.Open(current, true); writer.WriteAsync(new byte[] { 4, 5, 6 }, 0, ct).GetAwaiter().GetResult(); writer.Flush(); }
            });
            var error = await Assert.ThrowsAsync<ApiFault>(() => new NativeQueueImages(changing).ReadAsync(new(new("image", "image.png", "image/png", 3, 0), path), ct)); Assert.Equal("attachment_unavailable", error.Code);
        }
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new NativeQueueImages(files).ReadAsync(new(new("missing", "image.png", "image/png", 1, 0), Path.Combine(directory.Root, "not-opened")), canceled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new NativeQueueImages(files).MeasureAsync(new(new("missing", "image.png", "image/png", 1, 0), Path.Combine(directory.Root, "not-opened")), canceled.Token));
    }
}
