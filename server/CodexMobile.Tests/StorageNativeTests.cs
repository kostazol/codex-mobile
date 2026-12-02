using System.Net.Http.Json;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Server.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CodexMobile.Tests;

public sealed class StorageNativeTests
{
    [Theory(Timeout = 60000)]
    [InlineData("session", "absent")] [InlineData("desktop", "absent")]
    [InlineData("session", "delivered")] [InlineData("desktop", "delivered")]
    [InlineData("session", "foreign-reference")] [InlineData("desktop", "foreign-reference")]
    [InlineData("session", "unknown")] [InlineData("desktop", "unknown")]
    public async Task MaintenanceUsesProductionNativeHistoryProofAndRetainsExactFilesReferencedByAnyClient(string route, string evidence)
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await NativeQueueCommandTests.Cases(ct);
        var row = corpus.RootElement.EnumerateArray().First(value => value.GetProperty("route").GetString() == route && value.GetProperty("operation").GetString() == "enqueue" && value.GetProperty("config").GetProperty("name").GetString() == "idle");
        var clock = new AccountClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("now").GetInt64()) }; NativeQueueCommandPeer? peer = null; string? uploadedPath = null;
        await using var server = new ServerFixture
        {
            SourceFactory = services =>
            {
                var settings = services.GetRequiredService<ServerSettings>();
                peer = new(row, services.GetRequiredService<AttachmentStore>(), services.GetRequiredService<DeviceAuthorization>(), new(Path.Combine(settings.StateDirectory, "uploads"), settings.StateDirectory));
                peer.NativeRows.Clear(); peer.PendingRows.Clear(); var previous = peer.Native.ExtraSend;
                peer.Native.ExtraSend = (stream, request) =>
                {
                    if (request.GetProperty("method").GetString() != "thread/items/list") { previous!(stream, request); return; }
                    object[] items = evidence is "delivered" or "foreign-reference" ? [new { turnId = "previous-turn", item = new { id = evidence == "delivered" ? "pin-client" : "another-client", type = "userMessage", content = new[] { new { type = "localImage", path = uploadedPath } } } }] : [];
                    stream.Reply(request, new { data = items, nextCursor = evidence == "unknown" ? "incomplete" : (string?)null });
                };
                return new NativeCodexSource(peer.Native.Context, peer.Status, peer.Native.Clock, uploads: true, messages: peer.Messages, queues: peer.Queues);
            },
            ConfigureServices = services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock); }
        };
        var (phone, session) = await server.Phone(); using var mobile = phone; using var pc = server.Pc();
        try
        {
            _ = await peer!.Start(ct);
            var file = await AttachmentHttpFixture.UploadAsync(mobile, "original.png", "image/png", [1, 2, 3], ct);
            var documents = server.Services.GetRequiredService<IPrivateDocuments>(); using (var state = JsonDocument.Parse((await documents.ReadAsync("uploads.json", 4194304, ct))!)) uploadedPath = Assert.Single(state.RootElement.GetProperty("entries").EnumerateObject()).Value.GetProperty("data").GetProperty("path").Deserialize<string>(ApiJson.Wire);
            var store = server.Services.GetRequiredService<AttachmentStore>(); var scope = server.Services.GetRequiredService<CommandAdmission>().CapturePairedDevice(await peer.Native.Context.IdentityAsync(ct), session.DeviceId).Scope;
            var pin = await store.PinAsync(scope, [file.Id], "chat", "pin-client"); await store.ConfirmPinAsync(scope, "chat", "pin-client", pin); clock.Now = clock.Now.AddDays(2);
            using var maintained = await pc.PostAsJsonAsync("/internal/storage/maintain", new { }, ApiJson.Wire, ct); maintained.EnsureSuccessStatusCode(); var counts = (await maintained.Content.ReadFromJsonAsync<StorageMaintenanceResult>(ApiJson.Wire, ct))!;
            Assert.Equal(1, counts.Examined); Assert.Equal(evidence == "unknown" ? 0 : 1, counts.Released);
            using var after = JsonDocument.Parse((await documents.ReadAsync("uploads.json", 4194304, ct))!); var entries = after.RootElement.GetProperty("entries");
            if (evidence == "absent") { Assert.Empty(entries.EnumerateObject()); Assert.False(File.Exists(uploadedPath)); }
            else
            {
                var entry = Assert.Single(entries.EnumerateObject()).Value; Assert.Equal(evidence == "unknown" ? 1 : 0, entry.GetProperty("pins").GetArrayLength());
                Assert.Equal(evidence != "unknown", entry.TryGetProperty("retained", out var retained) && retained.GetBoolean()); Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(uploadedPath!, ct));
            }
            Assert.Empty(peer.Writes); Assert.All(peer.Native.Requests, request => Assert.Contains(request.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/read", "thread/queue/list", "thread/items/list", "thread/turns/list" }));
        }
        finally { if (peer is not null) await peer.DisposeAsync(); }
    }
}
