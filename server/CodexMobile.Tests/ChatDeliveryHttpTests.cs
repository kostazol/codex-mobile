using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class ChatStorage : IPrivateDocuments
{
    internal MemoryDocuments Inner { get; } = new();
    internal bool RefuseUploads;
    public Task<byte[]?> ReadAsync(string path, int maximum, CancellationToken ct = default) => Inner.ReadAsync(path, maximum, ct);
    public Task WriteAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken ct = default)
    { if (path == "uploads.json" && RefuseUploads) throw new IOException("Synthetic attachment metadata refusal"); return Inner.WriteAsync(path, bytes, ct); }
}

public sealed class ChatDeliveryHttpTests
{
    [Fact(Timeout = 30000)]
    public async Task APhoneCanReadTheExactCommittedReceiptAfterLosingItsResponseWithoutReplaying()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = new ChatFixtureSource { Hold = true };
        var docs = new ChatStorage();
        await using var server = new ServerFixture
        {
            OverrideSource = source,
            ConfigureServices = services => { services.RemoveAll<IPrivateDocuments>(); services.AddSingleton<IPrivateDocuments>(docs); }
        };
        server.UseRealHttp();
        var (phone, _) = await server.Phone();
        using var client = phone;
        using var guest = server.CreateClient();
        const string messages = "/v1/threads/chat/messages";
        var request = new MessageRequest(Guid.NewGuid().ToString(), "Keep the exact queued text", null, null, [], [], Delivery: "queue");

        async Task<CommandResult?> Read(HttpClient reader, MessageRequest pending, string thread = "chat")
        {
            using var result = await reader.PostAsJsonAsync($"/v1/threads/{thread}/messages/receipt", pending, ApiJson.Wire, ct);
            Assert.Equal(HttpStatusCode.OK, result.StatusCode);
            Assert.True(result.Headers.CacheControl?.NoStore);
            var body = await result.Content.ReadFromJsonAsync<JsonElement>(ApiJson.Wire, ct);
            return body.GetProperty("receipt").Deserialize<CommandResult>(ApiJson.Wire);
        }

        using var unauthorized = await guest.PostAsJsonAsync(messages + "/receipt", request, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.Null(await Read(client, request));
        Assert.Empty(source.Calls);
        Assert.False(docs.Inner.Data.ContainsKey("operations.json"));

        using var disconnected = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sending = client.PostAsJsonAsync(messages, request, ApiJson.Wire, disconnected.Token);
        try
        {
            await source.Entered.Task.WaitAsync(ct);
            Assert.Null(await Read(client, request));
            Assert.Empty(source.Calls);
            disconnected.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
            source.Release.TrySetResult();

            CommandResult? receipt = null;
            for (var attempt = 0; attempt < 40 && receipt is null; attempt++)
            {
                receipt = await Read(client, request);
                if (receipt is null) await Task.Delay(50, ct);
            }
            Assert.Equal(new CommandResult(request.OperationId, CommandState.Accepted, CommandAction.Queue), receipt);
            var snapshot = docs.Inner.Data["operations.json"].ToArray();
            Assert.Null(await Read(client, request with { Text = "Different text" }));
            Assert.Null(await Read(client, request with { Delivery = "now" }));
            Assert.Null(await Read(client, request, "another-chat"));
            var (secondPhone, _) = await server.Phone();
            using var other = secondPhone;
            Assert.Null(await Read(other, request));
            Assert.Equal(receipt, await Read(client, request));
            Assert.Equal(snapshot, docs.Inner.Data["operations.json"]);
            Assert.Equal("enqueue", Assert.Single(source.Calls)["method"]!.GetValue<string>());
        }
        finally { source.Release.TrySetResult(); }
    }

    [Theory(Timeout = 30000)]
    [InlineData("send")]
    [InlineData("known")]
    [InlineData("unknown")]
    [InlineData("queue")]
    [InlineData("queue-unknown")]
    [InlineData("queue-immediate")]
    [InlineData("post-storage")]
    [InlineData("pre-storage")]
    public async Task RealUploadAndGeneralMessageHttpPreservePinsRetentionAndKnownVersusUnknownDelivery(string outcome)
    {
        var ct = TestContext.Current.CancellationToken; var docs = new ChatStorage(); var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(ChatFixtureSource.Now) };
        var source = new ChatFixtureSource { Error = outcome is "known" or "unknown" ? outcome : outcome == "queue-unknown" ? "unknown" : null, EnqueueAction = outcome == "queue-immediate" ? "send" : null };
        await using var server = new ServerFixture { OverrideSource = source, ConfigureServices = services => { services.RemoveAll<IPrivateDocuments>(); services.AddSingleton<IPrivateDocuments>(docs); services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock); } };
        server.UseRealHttp(); var (phone, _) = await server.Phone(); using var client = phone;
        var file = await AttachmentHttpFixture.UploadAsync(client, "notes.txt", "text/plain", "x"u8.ToArray(), ct);
        if (outcome == "pre-storage") docs.RefuseUploads = true;
        if (outcome == "post-storage") source.AfterDispatch = () => docs.RefuseUploads = true;
        var message = new MessageRequest(Guid.NewGuid().ToString(), "Read the attachment", null, null, [], [file.Id], Delivery: outcome.StartsWith("queue", StringComparison.Ordinal) ? "queue" : "now");
        using var response = await client.PostAsJsonAsync("/v1/threads/chat/messages", message, ApiJson.Wire, ct);
        var unknown = outcome is "unknown" or "queue-unknown" or "post-storage";
        if (outcome is "known" or "pre-storage") Assert.Equal(outcome == "known" ? HttpStatusCode.Conflict : HttpStatusCode.ServiceUnavailable, response.StatusCode);
        else { response.EnsureSuccessStatusCode(); Assert.Equal(unknown ? CommandState.Uncertain : CommandState.Accepted, (await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!.Status); }
        Assert.Equal(outcome == "pre-storage" ? 0 : 1, source.Calls.Count); docs.RefuseUploads = false; source.AfterDispatch = null;
        using var replay = await client.PostAsJsonAsync("/v1/threads/chat/messages", message, ApiJson.Wire, ct); Assert.Equal(response.StatusCode, replay.StatusCode); Assert.Equal(outcome == "pre-storage" ? 0 : 1, source.Calls.Count);
        using var state = JsonDocument.Parse(docs.Inner.Data["uploads.json"]); var entry = Assert.Single(state.RootElement.GetProperty("entries").EnumerateObject()).Value;
        var pins = entry.TryGetProperty("pins", out var savedPins) ? savedPins.GetArrayLength() : 0; var retained = entry.TryGetProperty("retained", out var keep) && keep.ValueKind == JsonValueKind.True;
        var expectedPin = outcome is "queue" or "queue-unknown" or "post-storage"; Assert.Equal(expectedPin ? 1 : 0, pins); Assert.Equal(outcome is "send" or "unknown" or "queue-immediate", retained);
        if (expectedPin) Assert.Equal(outcome == "queue", savedPins[0].GetProperty("confirmed").GetBoolean());
        if (expectedPin || retained)
        {
            clock.Now = clock.Now.AddDays(2); var store = server.Services.GetRequiredService<AttachmentStore>(); await store.ExpireAsync(); var path = entry.GetProperty("data").GetProperty("path").Deserialize<string>(ApiJson.Wire)!; Assert.Equal("x", await File.ReadAllTextAsync(path, ct));
        }
    }
    [Fact(Timeout = 30000)]
    public async Task GeneralMessageCallerCancellationDoesNotAbandonItsOwnedBodyAndDuplicateReceiptNeverResends()
    {
        var ct = TestContext.Current.CancellationToken; var source = new ChatFixtureSource { Hold = true }; await using var server = new ServerFixture { OverrideSource = source }; server.UseRealHttp(); var (phone, _) = await server.Phone(); using var client = phone;
        var request = new MessageRequest(Guid.NewGuid().ToString(), "Owned 🌍\ud800", null, null, [], []); using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sending = client.PostAsJsonAsync("/v1/threads/chat/messages", request, ApiJson.Wire, canceled.Token);
        try
        {
            await source.Entered.Task.WaitAsync(ct); canceled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
            var replay = client.PostAsJsonAsync("/v1/threads/chat/messages", request, ApiJson.Wire, ct); source.Release.TrySetResult(); using var response = await replay; response.EnsureSuccessStatusCode(); Assert.Equal(CommandState.Accepted, (await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!.Status);
            Assert.Equal("Owned 🌍\ud800", Assert.Single(source.Calls)["request"]!["text"]!.GetValue<string>());
        }
        finally { source.Release.TrySetResult(); }
    }
    [Fact(Timeout = 30000)]
    public async Task MessageModuleSynchronousCloseReachesAnAlreadyPreparedFinalWriterBeforeCancellationScheduling()
    {
        var ct = TestContext.Current.CancellationToken; var source = new ChatFixtureSource { Hold = true }; await using var server = new ServerFixture { OverrideSource = source }; var (phone, _) = await server.Phone(); using var client = phone;
        var sending = client.PostAsJsonAsync("/v1/threads/chat/messages", new MessageRequest(Guid.NewGuid().ToString(), "Must not dispatch", null, null, [], []), ApiJson.Wire, ct);
        try
        {
            await source.Entered.Task.WaitAsync(ct); var stopped = server.Services.GetRequiredService<ChatMessages>().DisposeAsync().AsTask(); Assert.False(stopped.IsCompleted); source.Release.TrySetResult();
            using var response = await sending; Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode); await stopped; Assert.Empty(source.Calls);
        }
        finally { source.Release.TrySetResult(); }
    }
}
