using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Composer;
using Xunit;

namespace CodexMobile.Tests;

public sealed class SharedDesktopSpeedTests
{
    private static readonly object Catalog = new
    {
        tools = new[] { new { @namespace = "codex_app", name = "set_thread_speed", inputSchema = new
        {
            properties = new { threadId = new { type = "string" }, hostId = new { type = "string" },
                speed = new { type = "string", @enum = new[] { "standard", "fast", "ultrafast" } } }
        } } }
    };

    private sealed class Desktop
    {
        private readonly Channel<FixtureDesktopStream> pipes = Channel.CreateUnbounded<FixtureDesktopStream>();
        private readonly FixtureDesktopFactory factory;
        public DesktopProjectTools Tools { get; }
        public int Count => factory.Connections.Count;
        public Desktop()
        {
            factory = new() { Create = () =>
            {
                var stream = new FixtureDesktopStream();
                pipes.Writer.TryWrite(stream);
                return stream;
            } };
            Tools = new DesktopProjectTools(factory);
        }

        public async Task Reply(string method, object result, CancellationToken ct, string? speed = null, string? operation = null)
        {
            var stream = await pipes.Reader.ReadAsync(ct);
            var request = await stream.Next(method, ct);
            if (speed is not null)
            {
                var parameters = request["params"]!;
                Assert.Equal("set_thread_speed", parameters["tool"]!.GetValue<string>());
                Assert.Equal("mobile-speed-" + operation, parameters["callId"]!.GetValue<string>());
                Assert.Equal("codex_app", parameters["namespace"]!.GetValue<string>());
                Assert.Equal("local", parameters["hostId"]!.GetValue<string>());
                Assert.Equal("fixture", parameters["threadId"]!.GetValue<string>());
                var args = parameters["arguments"]!.AsObject();
                Assert.Equal(3, args.Count);
                Assert.Equal("local", args["hostId"]!.GetValue<string>());
                Assert.Equal("fixture", args["threadId"]!.GetValue<string>());
                Assert.Equal(speed, args["speed"]!.GetValue<string>());
                result = new { success = true, contentItems = new[] { new { type = "inputText", text = JsonSerializer.Serialize(result) } } };
            }
            stream.Feed(JsonSerializer.Serialize(new { id = request["id"]!.GetValue<string>(), jsonrpc = "2.0", result }));
        }
    }

    [Theory(Timeout = 60000)]
    [InlineData(null, "standard", true)]
    [InlineData("priority", "fast", true)]
    [InlineData("ultrafast", "ultrafast", true)]
    [InlineData("priority", "fast", false)]
    public async Task ActiveThreadSpeedRequiresDesktopAndSessionConfirmationWithoutSendingOrStopping(
        string? tier, string speed, bool matches)
    {
        var ct = TestContext.Current.CancellationToken;
        var desktop = new Desktop();
        await using var native = new NativeSourcePeer();
        native.Thread = JsonSerializer.SerializeToElement(new { id = "fixture", model = "model", reasoningEffort = "low",
            status = new { type = "active", activeFlags = Array.Empty<string>() } });
        native.ExtraSend = (stream, request) =>
        {
            object reply = request.GetProperty("method").GetString() switch
            {
                "model/list" => new { data = new[] { new { model = "model", defaultReasoningEffort = "low",
                    supportedReasoningEfforts = new[] { new { reasoningEffort = "low" } },
                    serviceTiers = new[] { new { id = "priority" }, new { id = "ultrafast" } } } } },
                "plugin/installed" => new { marketplaces = Array.Empty<object>() },
                "configRequirements/read" => new { requirements = (object?)null },
                "thread/turns/list" => new { data = new[] { new { id = "turn", status = "inProgress" } } },
                "thread/resume" => new { thread = native.Thread, model = "model", reasoningEffort = "low", serviceTier = matches ? tier : null },
                _ => throw new InvalidOperationException("Unexpected native command.")
            };
            stream.Reply(request, reply);
        };
        var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        var messages = new NativeMessages(native.Context, native.Observations, new NativeComposerCatalog(native.Context, native.Clock),
            sessions, desktopSpeed: desktop.Tools);
        await using var server = new ServerFixture { OverrideSource = new NativeCodexSource(native.Context, native.Observations, native.Clock, messages: messages) };
        server.UseRealHttp();
        var (phone, _) = await server.Phone();
        using var client = phone;
        const string composer = "/v1/threads/fixture/composer";
        async Task<ComposerSpeed> Read() => (await client.GetFromJsonAsync<ComposerOptions>(composer, ApiJson.Wire, ct))!.Speed;
        Assert.Equal(new ComposerSpeed(false, null) { DesktopWritable = true }, await Read());
        var change = new ComposerSpeedChange(Guid.NewGuid().ToString(), "model", "low", tier, new("model", "low", null) { Known = false });
        Task<HttpResponseMessage> Post(ComposerSpeedChange request) => client.PostAsJsonAsync(composer + "/speed", request, ApiJson.Wire, ct);
        using var conflict = await Post(change with { OperationId = Guid.NewGuid().ToString(), Expected = new("model", "low", null) });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal(0, desktop.Count);
        var write = Post(change);
        await desktop.Reply("tools/list", Catalog, ct);
        await desktop.Reply("tools/call", new { threadId = "fixture", hostId = "local", speed, serviceTier = tier }, ct, speed, change.OperationId);
        using var response = await write;
        var receipt = await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct);
        Assert.Equal(matches ? CommandState.Accepted : CommandState.Uncertain, receipt!.Status);
        using var replay = await Post(change);
        Assert.Equal(receipt.Status, (await replay.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!.Status);
        Assert.Equal(2, desktop.Count);
        if (matches) Assert.Equal(new ComposerSpeed(true, tier) { DesktopWritable = true }, await Read());
        Assert.DoesNotContain(native.Requests, r => r.GetProperty("method").GetString() is "turn/start" or "turn/interrupt" or "thread/settings/update");
    }

    [Fact(Timeout = 15000)]
    public async Task SpeedRejectsMissingHandlerAndUnrelatedAcknowledgement()
    {
        var ct = TestContext.Current.CancellationToken;
        var desktop = new Desktop();
        var op = Guid.NewGuid().ToString();
        var admissions = 0;
        Task Write() => desktop.Tools.SetSpeedAsync("fixture", "turn", op, "standard", () => { admissions++; return Task.CompletedTask; }, ct);
        var missing = Write();
        await desktop.Reply("tools/list", new { tools = Array.Empty<object>() }, ct);
        var failure = await Assert.ThrowsAnyAsync<ApiFault>(() => missing);
        Assert.Equal("adapt_pc_server", failure.RequiredAction);
        Assert.Equal(0, admissions);
        var invalid = Write();
        await desktop.Reply("tools/list", Catalog, ct);
        await desktop.Reply("tools/call", new { threadId = "other", hostId = "local", speed = "standard", serviceTier = (string?)null }, ct, "standard", op);
        Assert.Equal("command_outcome_unknown", (await Assert.ThrowsAsync<ApiFault>(() => invalid)).Code);
        Assert.Equal(1, admissions);
    }
}
