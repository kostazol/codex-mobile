using System.Text.Json;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Chats;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeTitleGenerationTests
{
    private sealed class Peer : IAsyncDisposable
    {
        public NativeSourcePeer Native { get; } = new();
        public bool MissingModel, HoldCompletion, WrongAck;
        public string? Text = "{\"title\":\"Исправить просмотр изображений\"}";
        public string Status = "completed";
        public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Peer()
        {
            Native.ExtraSend = (stream, request) => {
                var method = request.GetProperty("method").GetString();
                if (method == "model/list") { stream.Reply(request, new { data = MissingModel ? Array.Empty<object>() : new object[] { new { model = "gpt-6-luna", supportedReasoningEfforts = new[] { new { reasoningEffort = "low" } } } } }); return; }
                if (method == "config/read") { stream.Reply(request, new { config = new { mcp_servers = new { synthetic = new { url = "https://private.example.invalid", enabled = true } } } }); return; }
                if (method == "thread/start") { stream.Reply(request, new { thread = new { id = "metadata-thread", ephemeral = true } }); return; }
                if (method == "turn/start") {
                    Assert.Equal("metadata-thread", request.GetProperty("params").GetProperty("threadId").GetString());
                    Notice("turn/started", new { threadId = "metadata-thread", turn = new { id = "metadata-turn" } });
                    Notice("item/completed", new { threadId = "unrelated-work", turnId = "work-turn", item = new { type = "agentMessage", text = "{\"title\":\"Wrong chat\"}" } });
                    if (!HoldCompletion) {
                        Notice("item/completed", new { threadId = "metadata-thread", turnId = "metadata-turn", item = new { type = "agentMessage", text = Text } });
                        Notice("turn/completed", new { threadId = "metadata-thread", turn = new { id = "metadata-turn", status = Status } });
                    }
                    stream.Reply(request, new { turn = new { id = WrongAck ? "wrong-turn" : "metadata-turn" } }); Started.TrySetResult(); return;
                }
                Assert.Contains(method, new[] { "turn/interrupt", "thread/unsubscribe" }); stream.Reply(request, new { });
            };
        }
        private void Notice(string method, object parameters) => Native.Stream.Feed(JsonSerializer.Serialize(new { method, @params = parameters }));
        public async Task<(NativeReadScope Scope, CommandContext Authority)> Start()
        {
            var epoch = await Native.Context.IdentityAsync(TestContext.Current.CancellationToken); var scope = Native.Context.Capture(epoch);
            void Check() => Native.Context.Check(scope);
            return (scope, new(epoch, "synthetic-device", () => { Check(); return Task.CompletedTask; }, Check));
        }
        public ValueTask DisposeAsync() => Native.DisposeAsync();
    }
    [Fact]
    public async Task MetadataUsesAnEphemeralReadOnlyStructuredTurnWithNoToolsAndNoWorkChatMutation()
    {
        await using var peer = new Peer(); var (scope, authority) = await peer.Start();
        var title = await new NativeTitleGeneration(peer.Native.Context, peer.Native.Rpc).GenerateAsync(scope, "Synthetic title request", authority, TestContext.Current.CancellationToken);
        Assert.Equal("Исправить просмотр изображений", title);
        var start = peer.Native.Requests.Single(x => x.GetProperty("method").GetString() == "thread/start").GetProperty("params");
        Assert.True(start.GetProperty("ephemeral").GetBoolean()); Assert.Equal("thread_title", start.GetProperty("threadSource").GetString());
        Assert.Equal(":read-only", start.GetProperty("permissions").GetString()); Assert.Equal(0, start.GetProperty("runtimeWorkspaceRoots").GetArrayLength());
        Assert.Equal("gpt-6-luna", start.GetProperty("model").GetString()); Assert.False(start.GetProperty("allowProviderModelFallback").GetBoolean());
        var config = start.GetProperty("config"); Assert.Equal("low", config.GetProperty("model_reasoning_effort").GetString());
        Assert.False(config.GetProperty("features.shell_tool").GetBoolean()); Assert.False(config.GetProperty("features.plugins").GetBoolean());
        Assert.All(config.GetProperty("mcp_servers").EnumerateObject(), entry => Assert.False(entry.Value.GetProperty("enabled").GetBoolean()));
        Assert.DoesNotContain("private.example.invalid", config.GetRawText());
        Assert.Single(peer.Native.Requests, x => x.GetProperty("method").GetString() == "turn/start");
        Assert.Contains(peer.Native.Requests, x => x.GetProperty("method").GetString() == "thread/unsubscribe");
        Assert.DoesNotContain(peer.Native.Requests, x => x.GetProperty("method").GetString() is "thread/resume" or "thread/name/set");
    }
    [Theory]
    [InlineData("not json", "completed", false)]
    [InlineData("{\"title\":\"wrong\"}", "failed", false)]
    [InlineData("{\"title\":\"wrong\"}", "completed", true)]
    [InlineData("{\"title\":\"\"}", "completed", false)]
    [InlineData("{\"title\":\"one\\ntwo\"}", "completed", false)]
    public async Task MalformedFailedOrMismatchedStructuredResultsCannotBecomeTitles(string text, string status, bool wrongAck)
    {
        await using var peer = new Peer { Text = text, Status = status, WrongAck = wrongAck }; var (scope, authority) = await peer.Start();
        Assert.Null(await new NativeTitleGeneration(peer.Native.Context, peer.Native.Rpc).GenerateAsync(scope, "Synthetic", authority, TestContext.Current.CancellationToken));
    }
    [Fact]
    public async Task AnUnavailableMetadataModelDoesNotBorrowTheWorkModelOrStartATurn()
    {
        await using var peer = new Peer { MissingModel = true }; var (scope, authority) = await peer.Start();
        Assert.Null(await new NativeTitleGeneration(peer.Native.Context, peer.Native.Rpc).GenerateAsync(scope, "Synthetic", authority, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(peer.Native.Requests, x => x.GetProperty("method").GetString() is "thread/start" or "turn/start");
    }
    [Fact(Timeout = 10000)]
    public async Task CancellationInterruptsOnlyTheKnownTemporaryTurnAndUnsubscribes()
    {
        await using var peer = new Peer { HoldCompletion = true }; var (scope, authority) = await peer.Start();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var generating = new NativeTitleGeneration(peer.Native.Context, peer.Native.Rpc).GenerateAsync(scope, "Synthetic", authority, cancel.Token);
        await peer.Started.Task.WaitAsync(cancel.Token);
        // The peer enqueued the start acknowledgement. Wait for a later reply on
        // the same reader, then let the independently scheduled RPC waiter settle
        // before exercising cancellation of the acknowledged turn.
        await peer.Native.Rpc.ReadAsync("account/read", new { refreshToken = false }, cancel.Token);
        await Task.Delay(TimeSpan.FromMilliseconds(250), cancel.Token);
        Assert.False(generating.IsCompleted);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generating);
        Assert.Contains(peer.Native.Requests, x => x.GetProperty("method").GetString() == "turn/interrupt" && x.GetProperty("params").GetProperty("threadId").GetString() == "metadata-thread");
        Assert.Contains(peer.Native.Requests, x => x.GetProperty("method").GetString() == "thread/unsubscribe");
    }
}
