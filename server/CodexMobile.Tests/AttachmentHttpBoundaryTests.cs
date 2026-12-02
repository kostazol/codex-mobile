using System.Net;
using System.Net.Http.Json;
using System.Numerics;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

public sealed class AttachmentHttpBoundaryTests
{
    private sealed class StreamingJson(string text) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            for (var offset = 0; offset < bytes.Length; offset += 16384) await stream.WriteAsync(bytes.AsMemory(offset, Math.Min(16384, bytes.Length - offset)));
        }
    }
    private sealed class BlockingSpace : IStorageSpaceProbe
    {
        public bool Pause;
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<BigInteger> AvailableBytesAsync(CancellationToken ct = default)
        { if (Pause) { Entered.TrySetResult(); await Release.Task.WaitAsync(ct); } return BigInteger.One << 60; }
    }
    private sealed class FailedUploads(IPrivateDocuments inner) : IPrivateDocuments
    {
        public Exception? Failure;
        public Task<byte[]?> ReadAsync(string path, int maximum, CancellationToken ct = default) => inner.ReadAsync(path, maximum, ct);
        public Task WriteAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken ct = default)
        { if (path == "uploads.json" && Failure is { } error) throw error; return inner.WriteAsync(path, bytes, ct); }
    }
    [Fact(Timeout = 45000)]
    public async Task KestrelAcceptsTwoMiBInFullChunksButBoundsUnknownLengthJsonBodies()
    {
        var ct = TestContext.Current.CancellationToken; await using var server = new ServerFixture(); server.Source.Uploads = true; server.UseRealHttp(); var (phone, _) = await server.Phone(); using var client = phone;
        var bytes = new byte[2 * 1024 * 1024]; Array.Fill(bytes, (byte)45);
        var uploaded = await AttachmentHttpFixture.UploadAsync(client, "two-mib.bin", "application/octet-stream", bytes, ct);
        Assert.Equal(bytes.Length, uploaded.Size);
        var operation = Guid.NewGuid().ToString();
        using var begin = await client.PostAsJsonAsync("/v1/attachment-transfers", new BeginAttachmentTransfer(operation, "chunk.bin", "application/octet-stream", null), ct); begin.EnsureSuccessStatusCode();
        using var chunk = new StreamingJson(JsonSerializer.Serialize(new { offset = 0, dataBase64 = Convert.ToBase64String(bytes.AsSpan(0, AttachmentStore.ChunkBytes)) })); chunk.Headers.ContentType = new("application/json");
        using var appended = await client.PostAsync($"/v1/attachment-transfers/{operation}/chunks", chunk, ct); appended.EnsureSuccessStatusCode(); Assert.Equal(AttachmentStore.ChunkBytes, (await appended.Content.ReadFromJsonAsync<AttachmentChunkAccepted>(ct))!.Offset);
        var documents = server.Services.GetRequiredService<IPrivateDocuments>(); var beforeRejected = await documents.ReadAsync("uploads.json", 64 * 1024 * 1024, ct);
        for (var attempt = 0; attempt < 10; attempt++)
        {
            using var oversized = new StreamingJson("{\"offset\":524288,\"dataBase64\":\"" + new string('a', 1024 * 1024) + "\"}"); oversized.Headers.ContentType = new("application/json");
            using var rejected = await client.PostAsync($"/v1/attachment-transfers/{operation}/chunks", oversized, ct); Assert.Equal(HttpStatusCode.RequestEntityTooLarge, rejected.StatusCode); var text = await rejected.Content.ReadAsStringAsync(ct); Assert.Contains("body_too_large", text);
            using var error = JsonDocument.Parse(text); Assert.Equal("body_too_large", error.RootElement.GetProperty("error").GetString()); Assert.False(error.RootElement.GetProperty("retryable").GetBoolean()); Assert.Equal((long)Encoding.UTF8.GetByteCount(text), rejected.Content.Headers.ContentLength);
        }
        Assert.Equal(beforeRejected, await documents.ReadAsync("uploads.json", 64 * 1024 * 1024, ct));
    }
    [Theory(Timeout = 30000)]
    [InlineData(false)] [InlineData(true)]
    public async Task ChunkAwaitingCapacityCannotWriteAfterSourceChangeOrDeviceRevocation(bool revoke)
    {
        var ct = TestContext.Current.CancellationToken; var probe = new BlockingSpace(); await using var server = new ServerFixture { ConfigureServices = services => services.AddSingleton<IStorageSpaceProbe>(probe) }; server.Source.Uploads = true;
        var (phone, session) = await server.Phone(); using var client = phone; var operation = Guid.NewGuid().ToString();
        using var begin = await client.PostAsJsonAsync("/v1/attachment-transfers", new BeginAttachmentTransfer(operation, "fenced.bin", "application/octet-stream", null), ct); begin.EnsureSuccessStatusCode();
        var documents = server.Services.GetRequiredService<IPrivateDocuments>(); var before = await documents.ReadAsync("uploads.json", 64 * 1024 * 1024, ct); probe.Pause = true;
        var append = client.PostAsJsonAsync($"/v1/attachment-transfers/{operation}/chunks", new { offset = 0, dataBase64 = "AQIDBA==" }, ct);
        try
        {
            await probe.Entered.Task.WaitAsync(ct);
            if (revoke) await server.Services.GetRequiredService<DeviceAuthorization>().RevokeAsync(session.DeviceId, ct); else server.Source.Epoch = "different-native-account";
        }
        finally { probe.Release.TrySetResult(); }
        using var denied = await append; Assert.Equal(revoke ? HttpStatusCode.Unauthorized : HttpStatusCode.Conflict, denied.StatusCode);
        Assert.Equal(before, await documents.ReadAsync("uploads.json", 64 * 1024 * 1024, ct));
        var path = Directory.GetFiles(Path.Combine(server.Services.GetRequiredService<CodexMobile.Server.Hosting.ServerSettings>().StateDirectory, "uploads")).Single(); Assert.Equal(0, new FileInfo(path).Length);
    }
    [Theory(Timeout = 30000)]
    [InlineData(false)] [InlineData(true)]
    public async Task StorageFailuresReturnOwnedRetryableErrorsAndSameOperationCanRecover(bool full)
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); var documents = new FailedUploads(new PrivateDocuments(directory.Root));
        await using var server = new ServerFixture { StateDirectory = directory.Root, ConfigureServices = services => services.AddSingleton<IPrivateDocuments>(documents) }; server.Source.Uploads = true;
        var (phone, _) = await server.Phone(); using var client = phone; var operation = Guid.NewGuid().ToString(); var input = new BeginAttachmentTransfer(operation, "recover.bin", "application/octet-stream", null);
        documents.Failure = full ? new IOException("private-sentinel", unchecked((int)0x80070070)) : new IOException("private-sentinel");
        using var failed = await client.PostAsJsonAsync("/v1/attachment-transfers", input, ct); Assert.Equal(full ? 507 : 503, (int)failed.StatusCode); var text = await failed.Content.ReadAsStringAsync(ct);
        using var error = JsonDocument.Parse(text); Assert.Equal(full ? "upload_disk_full" : "attachment_storage_unavailable", error.RootElement.GetProperty("error").GetString()); Assert.True(error.RootElement.GetProperty("retryable").GetBoolean()); Assert.DoesNotContain("private-sentinel", text);
        Assert.Null(await documents.ReadAsync("uploads.json", 64 * 1024 * 1024, ct)); Assert.Empty(Directory.GetFiles(Path.Combine(directory.Root, "uploads")));
        documents.Failure = null; using var retried = await client.PostAsJsonAsync("/v1/attachment-transfers", input, ct); retried.EnsureSuccessStatusCode(); Assert.Equal(0, (await retried.Content.ReadFromJsonAsync<AttachmentTransferStarted>(ct))!.Offset); Assert.Single(Directory.GetFiles(Path.Combine(directory.Root, "uploads")));
    }
    [Fact(Timeout = 30000)]
    public async Task HostRetainsItsLeaseUntilAdmittedAttachmentWorkDrains()
    {
        var ct = TestContext.Current.CancellationToken; var probe = new BlockingSpace(); await using var server = new ServerFixture { ConfigureServices = services => services.AddSingleton<IStorageSpaceProbe>(probe) }; using var client = server.CreateClient();
        var store = server.Services.GetRequiredService<AttachmentStore>(); var host = server.Services.GetRequiredService<CodexMobile.Server.Hosting.ServerLifetime>(); var state = server.Services.GetRequiredService<CodexMobile.Server.Hosting.ServerSettings>().StateDirectory;
        probe.Pause = true; var begin = store.BeginAsync("synthetic-host:device", new BeginAttachmentTransfer(Guid.NewGuid().ToString(), "drain.bin", "application/octet-stream", null));
        try
        {
            await probe.Entered.Task.WaitAsync(ct); var stop = host.StopAsync(ct); Assert.False(stop.IsCompleted); Assert.True(File.Exists(Path.Combine(state, "instance.lock")));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => store.ExpireAsync()); probe.Release.TrySetResult(); await begin; await stop; Assert.False(File.Exists(Path.Combine(state, "instance.lock")));
        }
        finally { probe.Release.TrySetResult(); }
    }
}
