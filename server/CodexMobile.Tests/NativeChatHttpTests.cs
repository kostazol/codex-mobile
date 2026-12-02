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
