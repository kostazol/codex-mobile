using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeChatHttpTests
{
    [Fact(Timeout = 60000)]
    public async Task SendNowRechecksTheNativeRevisionAfterTheHttpRevisionWasAccepted()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixtures = await NativeQueueCommandTests.Cases(ct);
        var row = fixtures.RootElement.EnumerateArray().Single(value => value.GetProperty("route").GetString() == "session" &&
            value.GetProperty("operation").GetString() == "sendNow" && value.GetProperty("config").GetProperty("name").GetString() == "active");
        await using var peer = new NativeQueueCommandPeer(row, preferLoadedSession: true);
        var source = new NativeCodexSource(peer.Native.Context, peer.Status, peer.Native.Clock, messages: peer.Messages, queues: peer.Queues);
        await using var server = new ServerFixture { OverrideSource = source };
        var (phone, _) = await server.Phone(); using var client = phone;
        const string path = "/v1/threads/chat/queue";
        var before = (await client.GetFromJsonAsync<QueuePage>(path, ApiJson.Wire, ct))!;
        var old = Assert.Single(before.Items, item => item.Id == "native-1");
        var respond = peer.Native.ExtraSend!;
        peer.Native.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() == "thread/resume")
                peer.NativeRows[1]!["input"]![0]!["text"] = "Changed after HTTP revision check";
            respond(stream, request);
        };
        var mutation = new QueueMutationRequest(Guid.NewGuid().ToString(), "send_now", before.Revision, old.Id);

        using var refusal = await client.PostAsJsonAsync(path, mutation, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.Conflict, refusal.StatusCode);
        var fault = (await refusal.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!;
        Assert.Equal("queue_conflict", fault.Error);
        using var replay = await client.PostAsJsonAsync(path, mutation, ApiJson.Wire, ct);
        Assert.Equal(refusal.StatusCode, replay.StatusCode);
        Assert.Equal(fault, await replay.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct));
        Assert.Equal("thread/resume", NativeQueueCommandPeer.Element(Assert.Single(peer.Writes)).GetProperty("method").GetString());
        var after = (await client.GetFromJsonAsync<QueuePage>(path, ApiJson.Wire, ct))!;
        Assert.Equal(before.Items.Select(item => item.Id), after.Items.Select(item => item.Id));
        Assert.Equal("Changed after HTTP revision check", Assert.Single(after.Items, item => item.Id == old.Id).Message.Text);
        Assert.Empty(after.LegacyItems.EnumerateArray());
    }

    [Fact(Timeout = 60000)]
    public async Task AQueueEditWithAnUnconfirmedAcknowledgementNeverRepeatsItsNativeWrite()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixtures = await NativeQueueCommandTests.Cases(ct);
        var row = fixtures.RootElement.EnumerateArray().Single(value => value.GetProperty("route").GetString() == "session" &&
            value.GetProperty("operation").GetString() == "mutate" && value.GetProperty("config").GetProperty("name").GetString() == "edit");
        await using var peer = new NativeQueueCommandPeer(row, preferLoadedSession: true);
        var source = new NativeCodexSource(peer.Native.Context, peer.Status, peer.Native.Clock, messages: peer.Messages, queues: peer.Queues);
        await using var server = new ServerFixture { OverrideSource = source };
        var (phone, _) = await server.Phone(); using var client = phone;
        const string path = "/v1/threads/chat/queue";
        var before = (await client.GetFromJsonAsync<QueuePage>(path, ApiJson.Wire, ct))!;
        var respond = peer.Native.ExtraSend!;
        peer.Native.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() != "thread/queue/update") { respond(stream, request); return; }
            var parameters = request.GetProperty("params");
            Assert.Equal("native-1", parameters.GetProperty("queuedSubmissionId").GetString());
            peer.NativeRows[1]!["input"] = NativeQueueCommandPeer.Node(parameters.GetProperty("input"));
            stream.Reply(request, new { });
        };
        var mutation = new QueueMutationRequest(Guid.NewGuid().ToString(), "edit", before.Revision, "native-1", Text: "Accepted before the acknowledgement failed");

        using var response = await client.PostAsJsonAsync(path, mutation, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Equal("command_outcome_unknown", (await response.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!.Error);
        using var replay = await client.PostAsJsonAsync(path, mutation, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.GatewayTimeout, replay.StatusCode);
        Assert.Equal("command_outcome_unknown", (await replay.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!.Error);
        Assert.Single(peer.Native.Requests, request => request.GetProperty("method").GetString() == "thread/queue/update");
        var after = (await client.GetFromJsonAsync<QueuePage>(path, ApiJson.Wire, ct))!;
        Assert.Equal(before.Items.Select(item => item.Id), after.Items.Select(item => item.Id));
        Assert.Equal(mutation.Text, Assert.Single(after.Items, item => item.Id == "native-1").Message.Text);
    }

    [Theory(Timeout = 60000)]
    [InlineData("now", true)]
    [InlineData("queue", true)]
    [InlineData("now", false)]
    [InlineData("queue", false)]
    public async Task ForeignWriterRefusesAChatMessageBeforePayloadDispatch(string delivery, bool shared)
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixtures = await NativeQueueCommandTests.Cases(ct);
        var row = fixtures.RootElement.EnumerateArray().First(value => value.GetProperty("route").GetString() == "session" &&
            value.GetProperty("operation").GetString() == "enqueue" && value.GetProperty("config").GetProperty("name").GetString() == "active");
        await using var peer = new NativeQueueCommandPeer(row, preferLoadedSession: shared);
        var respond = peer.Native.ExtraSend!;
        peer.Native.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() == "thread/resume")
                stream.Error(request, -32600, "thread private-native-id already has an active writer");
            else
                respond(stream, request);
        };
        var source = new NativeCodexSource(peer.Native.Context, peer.Status, peer.Native.Clock, uploads: true, messages: peer.Messages, queues: peer.Queues);
        await using var server = new ServerFixture { OverrideSource = source };
        var (phone, _) = await server.Phone();
        using var client = phone;
        var message = new MessageRequest(Guid.NewGuid().ToString(), "Keep this draft", null, null, [], [], Delivery: delivery);
        const string path = "/v1/threads/chat/messages";

        using var response = await client.PostAsJsonAsync(path, message, ApiJson.Wire, ct);
        Assert.Equal(shared ? HttpStatusCode.UnprocessableEntity : HttpStatusCode.Conflict, response.StatusCode);
        var refusal = (await response.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!;
        Assert.Equal("session_in_use", refusal.Error);
        Assert.DoesNotContain("private-native-id", refusal.Message, StringComparison.Ordinal);
        if (shared) Assert.Contains("Restart in shared mode", refusal.Message, StringComparison.Ordinal);

        using var replay = await client.PostAsJsonAsync(path, message, ApiJson.Wire, ct);
        Assert.Equal(response.StatusCode, replay.StatusCode);
        Assert.Equal(refusal, await replay.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct));
        var resume = Assert.Single(peer.Native.Requests, request => request.GetProperty("method").GetString() == "thread/resume");
        Assert.False(resume.GetProperty("params").TryGetProperty("input", out _));
        Assert.Empty(peer.Writes);
    }

    [Theory(Timeout = 60000)]
    [InlineData("now", "turn/steer")]
    [InlineData("queue", "thread/queue/add")]
    public async Task SharedChatMessageStillFencesAnUnconfirmedPayloadDispatch(string delivery, string method)
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixtures = await NativeQueueCommandTests.Cases(ct);
        var row = fixtures.RootElement.EnumerateArray().First(value => value.GetProperty("route").GetString() == "session" &&
            value.GetProperty("operation").GetString() == "enqueue" && value.GetProperty("config").GetProperty("name").GetString() == "active");
        await using var peer = new NativeQueueCommandPeer(row, preferLoadedSession: true);
        var respond = peer.Native.ExtraSend!;
        peer.Native.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() == method)
                stream.Reply(request, new { });
            else
                respond(stream, request);
        };
        var source = new NativeCodexSource(peer.Native.Context, peer.Status, peer.Native.Clock, uploads: true, messages: peer.Messages, queues: peer.Queues);
        await using var server = new ServerFixture { OverrideSource = source };
        var (phone, _) = await server.Phone();
        using var client = phone;
        var message = new MessageRequest(Guid.NewGuid().ToString(), "Check this delivery", null, null, [], [], Delivery: delivery);
        const string path = "/v1/threads/chat/messages";

        using var response = await client.PostAsJsonAsync(path, message, ApiJson.Wire, ct);
        response.EnsureSuccessStatusCode();
        var result = (await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!;
        Assert.Equal(CommandState.Uncertain, result.Status);

        using var replay = await client.PostAsJsonAsync(path, message, ApiJson.Wire, ct);
        replay.EnsureSuccessStatusCode();
        Assert.Equal(result, await replay.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
        Assert.Single(peer.Native.Requests, request => request.GetProperty("method").GetString() == method);
    }

    [Theory(Timeout = 60000)]
    [InlineData("session", "send")]
    [InlineData("desktop", "send")]
    [InlineData("session", "queue")]
    [InlineData("desktop", "queue")]
    [InlineData("session", "stop")]
    [InlineData("desktop", "stop")]
    [InlineData("shared", "stop")]
    [InlineData("session", "idle-stop")]
    [InlineData("desktop", "idle-stop")]
    public async Task GeneralChatHttpUsesTheProductionNativeFacadeAndReplaysWithoutRepeatingItsOwnerOperation(string route, string action)
    {
        var ct = TestContext.Current.CancellationToken; using var fixtures = await NativeQueueCommandTests.Cases(ct);
        var shared = route == "shared";
        var row = fixtures.RootElement.EnumerateArray().First(value => value.GetProperty("route").GetString() == (shared ? "session" : route) && value.GetProperty("operation").GetString() == "enqueue" && value.GetProperty("config").GetProperty("name").GetString() == (action == "idle-stop" ? "idle" : "active"));
        await using var peer = new NativeQueueCommandPeer(row, preferLoadedSession: shared); var source = new NativeCodexSource(peer.Native.Context, peer.Status, peer.Native.Clock, uploads: true, messages: peer.Messages, queues: peer.Queues);
        await using var server = new ServerFixture { OverrideSource = source }; server.UseRealHttp(); var (phone, session) = await server.Phone(); using var client = phone;
        Assert.True(session.Capabilities.Commands); Assert.True(session.Capabilities.MessageQueue); Assert.True(session.Capabilities.Composer);
        if (route == "session" && action == "send")
        {
            using var composer = await client.GetAsync("/v1/threads/chat/composer", ct); composer.EnsureSuccessStatusCode(); using var options = JsonDocument.Parse(await composer.Content.ReadAsByteArrayAsync(ct)); Assert.True(options.RootElement.GetProperty("canSend").GetBoolean());
            var bridge = new JsonObject { ["capabilities"] = LegacyJson.Own(JsonSerializer.SerializeToElement(session.Capabilities, ApiJson.Wire)), ["composer"] = LegacyJson.Own(options.RootElement) };
            var fixtureDirectory = Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
            await File.WriteAllTextAsync(Path.Combine(fixtureDirectory, "csharp-chat-observed.json"), LegacyJson.Stringify(bridge), ct);
        }
        var operation = Guid.NewGuid().ToString(); object request = action.EndsWith("stop", StringComparison.Ordinal) ? new { operationId = operation } : new MessageRequest(operation, "Native API message", null, null, [], [], Delivery: action == "queue" ? "queue" : "now");
        var path = "/v1/threads/chat/" + (action.EndsWith("stop", StringComparison.Ordinal) ? "stop" : "messages");
        using var response = await client.PostAsJsonAsync(path, request, ApiJson.Wire, ct);
        if (action == "idle-stop") { Assert.Equal(HttpStatusCode.Conflict, response.StatusCode); Assert.DoesNotContain(peer.Native.Requests, value => value.GetProperty("method").GetString() == "turn/interrupt"); Assert.DoesNotContain(peer.Writes, value => NativeQueueCommandPeer.Element(value).GetProperty("method").GetString() == "stop"); return; }
        response.EnsureSuccessStatusCode(); var result = (await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!; Assert.Equal(CommandState.Accepted, result.Status);
        var wireCount = peer.Native.Requests.Count(value => value.GetProperty("method").GetString() is "turn/start" or "turn/steer" or "thread/queue/add" or "turn/interrupt"); var ownerCount = peer.Writes.Count;
        using var replay = await client.PostAsJsonAsync(path, request, ApiJson.Wire, ct); replay.EnsureSuccessStatusCode(); Assert.Equal(result, await replay.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
        Assert.Equal(wireCount, peer.Native.Requests.Count(value => value.GetProperty("method").GetString() is "turn/start" or "turn/steer" or "thread/queue/add" or "turn/interrupt")); Assert.Equal(ownerCount, peer.Writes.Count);
        if (action == "queue") Assert.Equal(CommandAction.Queue, result.Action); else if (action == "stop") Assert.Equal(CommandAction.Stop, result.Action); else Assert.Equal(CommandAction.Steer, result.Action);
        if (route == "desktop") Assert.Equal(1, ownerCount); else Assert.Equal(1, wireCount);
        if (shared)
        {
            Assert.DoesNotContain(peer.Native.Requests, value => value.GetProperty("method").GetString() == "thread/resume");
            var interrupt = Assert.Single(peer.Native.Requests, value => value.GetProperty("method").GetString() == "turn/interrupt");
            Assert.Equal("turn", interrupt.GetProperty("params").GetProperty("turnId").GetString());
        }
        if (action == "queue")
        {
            using var page = await client.GetAsync("/v1/threads/chat/queue", ct); page.EnsureSuccessStatusCode();
            var text = await page.Content.ReadAsStringAsync(ct);
            using var payload = JsonDocument.Parse(text);
            Assert.Equal("codex", payload.RootElement.GetProperty("source").GetString());
            Assert.False(payload.RootElement.TryGetProperty("canPause", out _));
            Assert.False(payload.RootElement.TryGetProperty("paused", out _));
            Assert.DoesNotContain("PRIVATE_QUEUE_MODE", text, StringComparison.Ordinal);
            if (route == "desktop") Assert.Contains(operation, text, StringComparison.Ordinal);
        }
    }
}
