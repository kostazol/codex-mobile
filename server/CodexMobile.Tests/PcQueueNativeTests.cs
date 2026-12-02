using System.Net.Http.Json;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Queues;
using CodexMobile.Infrastructure.Codex;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CodexMobile.Tests;

public sealed class PcQueueNativeTests
{
    [Theory(Timeout = 60000)]
    [InlineData("accepted")]
    [InlineData("expired")]
    [InlineData("revoked")]
    [InlineData("source")]
    [InlineData("closing")]
    [InlineData("canceled")]
    public async Task PcRecoveryUsesProductionDesktopQueueFinalAuthorityOwnedLifetimeAndOriginalUploadPins(string outcome)
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await NativeQueueCommandTests.Cases(ct);
        var row = corpus.RootElement.EnumerateArray().Single(value => value.GetProperty("route").GetString() == "desktop" && value.GetProperty("operation").GetString() == "recover" && value.GetProperty("config").GetProperty("name").GetString() == "queue");
        await using var peer = new NativeQueueCommandPeer(row); var previousSend = peer.Native.ExtraSend;
        peer.Native.ExtraSend = (stream, request) => { if (request.GetProperty("method").GetString() == "thread/items/list") stream.Reply(request, new { data = Array.Empty<object>(), nextCursor = (string?)null }); else previousSend!(stream, request); };
        peer.NativeRows.Clear(); peer.PendingRows.Clear(); var epoch = await peer.Start(ct);
        var source = new NativeCodexSource(peer.Native.Context, peer.Status, peer.Native.Clock, uploads: true, messages: peer.Messages, queues: peer.Queues);
        await using var server = new ServerFixture { OverrideSource = source, ConfigureServices = services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(peer.Native.Clock); } };
        server.UseRealHttp(); var (phone, session) = await server.Phone(); using var mobile = phone; using var pc = server.Pc();
        var authority = server.Services.GetRequiredService<CommandAdmission>().CapturePairedDevice(epoch, session.DeviceId);
        var file = await AttachmentHttpFixture.UploadAsync(mobile, "original.txt", "text/plain", "x"u8.ToArray(), ct);
        var store = server.Services.GetRequiredService<AttachmentStore>();
        var original = row.GetProperty("original").Clone(); var clientId = original.GetProperty("clientUserMessageId").Deserialize<string>(ApiJson.Wire)!;
        var firstPin = await store.PinAsync(authority.Scope, [file.Id], "chat", clientId); await store.ConfirmPinAsync(authority.Scope, "chat", clientId, firstPin);
        var claims = server.Services.GetRequiredService<QueueClaims>(); var claimOperation = Guid.NewGuid().ToString();
        await Assert.ThrowsAsync<ApiFault>(() => claims.ExecuteAsync(authority.Scope, "chat", claimOperation, async hooks => { await hooks.ReserveAsync(original); await hooks.ClaimedAsync(); throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost acknowledgement."); }, ct: ct));
        peer.Native.Clock.Now = peer.Native.Clock.Now.AddSeconds(61);
        using var inspected = await pc.PostAsJsonAsync("/internal/queue/reconcile", new { deviceId = session.DeviceId, threadId = "chat" }, ApiJson.Wire, ct); inspected.EnsureSuccessStatusCode();
        using var page = JsonDocument.Parse(await inspected.Content.ReadAsByteArrayAsync(ct)); var saved = Assert.Single(page.RootElement.GetProperty("legacyItems").EnumerateArray()); Assert.True(saved.GetProperty("canSendNow").GetBoolean());
        Assert.Empty(peer.Writes); Assert.DoesNotContain(peer.Native.Requests, request => request.GetProperty("method").GetString() is "thread/resume" or "turn/start" or "turn/steer" or "thread/queue/add");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.BeforeSet = async (_, token) => { entered.TrySetResult(); await release.Task.WaitAsync(token); };
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var request = new { deviceId = session.DeviceId, threadId = "chat", operationId = Guid.NewGuid().ToString(), expectedRevision = page.RootElement.GetProperty("revision").GetString(), itemId = saved.GetProperty("id").GetString() };
        var sending = pc.PostAsJsonAsync("/internal/queue/restore", request, ApiJson.Wire, canceled.Token); Task? draining = null;
        var accepted = outcome is "accepted" or "expired" or "canceled";
        try
        {
            await entered.Task.WaitAsync(ct); Assert.Empty(peer.Writes);
            if (outcome == "revoked") await server.Services.GetRequiredService<DeviceAuthorization>().RevokeAsync(session.DeviceId, ct);
            if (outcome == "source") { peer.Native.AccountId = "workspace-two"; _ = await source.IdentityAsync(ct); }
            if (outcome == "expired") peer.Native.Clock.Now = peer.Native.Clock.Now.AddMinutes(6);
            if (outcome == "closing") { draining = server.Services.GetRequiredService<ChatQueues>().DisposeAsync().AsTask(); Assert.False(draining.IsCompleted); }
            if (outcome == "canceled") { canceled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending); }
            release.TrySetResult();
            if (outcome != "canceled") { using var result = await sending; Assert.Equal(accepted, result.IsSuccessStatusCode); }
            if (accepted)
            {
                using var replay = await pc.PostAsJsonAsync("/internal/queue/restore", request, ApiJson.Wire, ct); replay.EnsureSuccessStatusCode();
                var write = NativeQueueCommandPeer.Element(Assert.Single(peer.Writes)); Assert.Equal("set", write.GetProperty("method").GetString());
                var restored = Assert.Single(peer.PendingRows); Assert.Equal(request.operationId, restored!["id"]!.GetValue<string>());
                NativeQueueCommandTests.Same(original.GetProperty("desktopRestore").GetProperty("message").GetProperty("context"), restored["context"]!, "PC recovery retains the original rich context");
                Assert.Empty(await claims.PageAsync(authority.Scope, "chat", epoch, ct));
            }
            else { Assert.Empty(peer.Writes); Assert.Single(await claims.PageAsync(authority.Scope, "chat", epoch, ct)); }
            if (draining is not null) await draining;
            var documents = server.Services.GetRequiredService<IPrivateDocuments>(); using var metadata = JsonDocument.Parse((await documents.ReadAsync("uploads.json", 4194304, ct))!);
            var entry = Assert.Single(metadata.RootElement.GetProperty("entries").EnumerateObject()).Value; var pin = Assert.Single(entry.GetProperty("pins").EnumerateArray()); Assert.Equal(accepted, pin.GetProperty("confirmed").GetBoolean());
            Assert.Equal(clientId, pin.GetProperty("clientUserMessageId").Deserialize<string>(ApiJson.Wire)); Assert.NotEqual(firstPin, pin.GetProperty("token").GetString());
            peer.Native.Clock.Now = peer.Native.Clock.Now.AddDays(2); await store.ExpireAsync(); Assert.Equal("x", await File.ReadAllTextAsync(entry.GetProperty("data").GetProperty("path").Deserialize<string>(ApiJson.Wire)!, ct));
        }
        finally { release.TrySetResult(); if (draining is not null) await draining; }
    }
}
