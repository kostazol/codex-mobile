using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core.Authorization;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Queues;
using CodexMobile.Infrastructure.Codex.Composer;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeComposerPredictionHttpTests
{
    private const string Route = "/v1/threads/fixture/composer/prediction";

    [Fact(Timeout = 30000)]
    public async Task CompletedTurnSamplesOnceOverAuthenticatedHttpAndDropsStaleResults()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        var latest = "turn-1";
        var samples = Channel.CreateUnbounded<(FixtureRpcTransport Stream, JsonElement Request)>();
        native.ExtraSend = (stream, request) =>
        {
            switch (Method(request))
            {
                case "thread/turns/list":
                    stream.Reply(request, new { data = new[] { new { id = latest, status = "completed" } } });
                    break;
                case "thread/sample":
                    samples.Writer.TryWrite((stream, request));
                    break;
                default:
                    throw new InvalidOperationException("Unexpected composer prediction operation.");
            }
        };
        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock,
            composerPredictions: new NativeComposerPredictions(native.Context, native.Clock));
        await using var server = new ServerFixture { OverrideSource = source };
        server.UseRealHttp();

        using var anonymous = server.CreateClient();
        using var denied = await anonymous.PostAsJsonAsync(Route, new { turnId = latest }, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Empty(native.Requests);

        var (phone, session) = await server.Phone();
        using var client = phone;
        Assert.True(session.Capabilities.ComposerPredictions);
        using var invalid = await client.PostAsJsonAsync(Route, new { turnId = "invalid.turn" }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var first = Predict(client, latest, ct);
        var sample = await samples.Reader.ReadAsync(ct);
        var repeated = Predict(client, latest, ct);
        var request = sample.Request.GetProperty("params");
        Assert.Equal("fixture", request.GetProperty("threadId").GetString());
        Assert.Equal(latest, request.GetProperty("expectedTurnId").GetString());
        Assert.True(request.GetProperty("disableMcp").GetBoolean());
        Assert.False(request.GetProperty("allowInProgressTurn").GetBoolean());
        Assert.False(request.GetProperty("stream").GetBoolean());
        Assert.Equal("low", request.GetProperty("effort").GetString());
        sample.Stream.Reply(sample.Request, new { sourceTurnId = latest, text = "  Check the results.  " });

        var expected = new ComposerPrediction(latest, "Check the results.");
        Assert.Equal(expected, await first);
        Assert.Equal(expected, await repeated);
        Assert.Single(native.Requests, request => Method(request) == "thread/sample");

        latest = "turn-2";
        var held = Predict(client, latest, ct);
        var lateSample = await samples.Reader.ReadAsync(ct);
        latest = "turn-3";
        lateSample.Stream.Reply(lateSample.Request, new { sourceTurnId = "turn-2", text = "Stale response." });
        Assert.Equal(new ComposerPrediction("turn-2", null), await held);
        Assert.Equal(new ComposerPrediction("turn-1", null), await Predict(client, "turn-1", ct));
        Assert.Equal(2, native.Requests.Count(request => Method(request) == "thread/sample"));
        Assert.All(native.Requests, recorded => Assert.Contains(Method(recorded),
            new[] { "initialize", "initialized", "account/read", "thread/read", "thread/turns/list", "thread/sample" }));
    }

    [Theory(Timeout = 30000)]
    [InlineData("matched")]
    [InlineData("long-reply")]
    [InlineData("other-turn")]
    [InlineData("missing-effort")]
    [InlineData("conflicting-context")]
    [InlineData("outside-storage")]
    [InlineData("resumed-rollout")]
    [InlineData("resumed-other-thread")]
    [InlineData("resumed-wrong-header")]
    [InlineData("resumed-invalid-suffix")]
    [InlineData("windows-extended-drive")]
    [InlineData("windows-extended-unc")]
    [InlineData("windows-extended-outside-storage")]
    [InlineData("windows-extended-traversal")]
    public async Task PredictionOnlyReturnsSettingsFromTheExactCompletedTurn(string evidence)
    {
        const string turnId = "turn-1";
        var ct = TestContext.Current.CancellationToken;
        using var profile = new TestDirectory();
        var directory = Path.Combine(profile.Root, evidence is "outside-storage" or "windows-extended-outside-storage" ? "outside" : "sessions");
        Directory.CreateDirectory(directory);
        const string segment = "11111111-2222-4333-8444-555555555555";
        var filename = evidence switch
        {
            "resumed-rollout" or "resumed-wrong-header" => $"rollout-2026-12-31T18-17-08-fixture_{segment}.jsonl",
            "resumed-other-thread" => $"rollout-2026-12-31T18-17-08-other_{segment}.jsonl",
            "resumed-invalid-suffix" => "rollout-2026-12-31T18-17-08-fixture_invalid.jsonl",
            _ => "rollout-fixture.jsonl"
        };
        var path = Path.Combine(directory, filename);
        var records = new List<string>
        {
            JsonSerializer.Serialize(new { type = "session_meta", payload = new { id = evidence == "resumed-wrong-header" ? "other" : "fixture" } }),
            Context("older-turn", "older-model", "high"),
            Context(evidence == "other-turn" ? "another-turn" : turnId, "previous-model", evidence == "missing-effort" ? null : "medium")
        };
        if (evidence == "long-reply")
            records.Add(JsonSerializer.Serialize(new { type = "response_item", payload = new string('x', 2 * 1024 * 1024) }));
        if (evidence == "conflicting-context")
            records.Add(Context(turnId, "different-model", "low"));
        await File.WriteAllLinesAsync(path, records, ct);
        var nativePath = evidence switch
        {
            "windows-extended-drive" or "windows-extended-outside-storage" => @"\\?\" + path,
            "resumed-rollout" when OperatingSystem.IsWindows() => @"\\?\" + path,
            "windows-extended-unc" => @"\\?\UNC\localhost\sessions\rollout-fixture.jsonl",
            "windows-extended-traversal" => @"\\?\" + Path.Combine(directory, "child", "..", Path.GetFileName(path)),
            _ => path
        };

        await using var native = new NativeSourcePeer();
        native.Thread = JsonSerializer.SerializeToElement(new
        {
            id = "fixture", path = nativePath, status = new { type = "idle" }, model = "current-model", reasoningEffort = "high"
        });
        native.ExtraSend = (stream, request) =>
        {
            switch (Method(request))
            {
                case "thread/turns/list":
                    stream.Reply(request, new { data = new[] { new { id = turnId, status = "completed" } } });
                    break;
                case "thread/sample":
                    stream.Reply(request, new { sourceTurnId = turnId, text = "Check the results." });
                    break;
                default:
                    throw new InvalidOperationException("Unexpected composer prediction operation.");
            }
        };
        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock,
            composerPredictions: new NativeComposerPredictions(native.Context, native.Clock, storedContext: new NativeStoredContext(profile.Root)));
        await using var server = new ServerFixture { OverrideSource = source };
        server.UseRealHttp();
        using var phone = (await server.Phone()).Client;

        var settingsVerified = evidence is "matched" or "long-reply" or "resumed-rollout" ||
            (evidence == "windows-extended-drive" && OperatingSystem.IsWindows());
        var expected = new ComposerPrediction(turnId, "Check the results.", settingsVerified ? new("previous-model", "medium") : null);
        Assert.Equal(expected, await Predict(phone, turnId, ct));

        static string Context(string id, string model, string? effort) =>
            JsonSerializer.Serialize(new { type = "turn_context", payload = new { turn_id = id, model, effort } });
    }

    [Fact(Timeout = 30000)]
    public async Task PredictionDispatchStartsOneTurnWithThePriorSettingsAndRejectsAnOlderOffer()
    {
        const string sendRoute = "/v1/threads/fixture/messages";
        const string priorTurn = "turn-1";
        var ct = TestContext.Current.CancellationToken;
        using var profile = new TestDirectory();
        var directory = Path.Combine(profile.Root, "sessions");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "rollout-2026-12-31T18-17-08-fixture_11111111-2222-4333-8444-555555555555.jsonl");
        await File.WriteAllLinesAsync(path, [
            """{"type":"session_meta","payload":{"id":"fixture"}}""",
            """{"type":"turn_context","payload":{"turn_id":"turn-1","model":"previous-model","effort":"medium"}}"""
        ], ct);

        await using var native = new NativeSourcePeer();
        native.Thread = JsonSerializer.SerializeToElement(new
        {
            id = "fixture", name = "Synthetic", path = OperatingSystem.IsWindows() ? @"\\?\" + path : path,
            status = new { type = "idle" }, model = "current-model", reasoningEffort = "high"
        });
        var latest = priorTurn;
        native.ExtraSend = (stream, request) =>
        {
            switch (Method(request))
            {
                case "thread/turns/list":
                    stream.Reply(request, new { data = new[] { new { id = latest, status = "completed" } } });
                    break;
                case "thread/sample":
                    stream.Reply(request, new { sourceTurnId = latest, text = "Check the results." });
                    break;
                case "model/list":
                    stream.Reply(request, new { data = new[]
                    {
                        new { model = "previous-model", supportedReasoningEfforts = new[] { new { reasoningEffort = "medium" }, new { reasoningEffort = "high" } } },
                        new { model = "current-model", supportedReasoningEfforts = new[] { new { reasoningEffort = "high" } } }
                    } });
                    break;
                case "plugin/installed":
                    stream.Reply(request, new { marketplaces = Array.Empty<object>() });
                    break;
                case "thread/resume":
                    stream.Reply(request, new { thread = native.Thread, model = "current-model", reasoningEffort = "high" });
                    break;
                case "turn/start":
                    stream.Reply(request, new { turn = new { id = "turn-2" } });
                    break;
                default:
                    throw new InvalidOperationException("Unexpected operation during direct prediction send.");
            }
        };

        var storedContext = new NativeStoredContext(profile.Root);
        await using var catalog = new NativeComposerCatalog(native.Context, native.Clock);
        var session = new NativeSessionConnection(native.Context, native.Rpc, native.Observations, sharedDesktop: true);
        var messages = new NativeMessages(native.Context, native.Observations, catalog, session, predictionContext: storedContext);
        var authorization = new DeviceAuthorization(new MemoryDocuments(), native.Clock);
        var retention = new NativeHistoryAttachments(native.Context, new(profile.Root), new ObservedAttachments(), authorization, native.Clock);
        var queue = new NativeQueues(native.Context, native.Observations, catalog, session, messages, retention);
        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, messages: messages, queues: queue,
            composerPredictions: new NativeComposerPredictions(native.Context, native.Clock, storedContext: storedContext));
        await using var server = new ServerFixture { OverrideSource = source };
        server.UseRealHttp();
        using var phone = (await server.Phone()).Client;

        var prediction = Assert.IsType<ComposerPrediction>(await Predict(phone, priorTurn, ct));
        var settings = Assert.IsType<ComposerPredictionSettings>(prediction.Settings);
        Assert.Equal(new ComposerPredictionSettings("previous-model", "medium"), settings);
        var message = new MessageRequest(Guid.NewGuid().ToString(), prediction.Text!, settings.Model, settings.Effort, [], [],
            Delivery: "prediction", PredictionTurnId: prediction.TurnId);

        using var mismatch = await phone.PostAsJsonAsync(sendRoute,
            message with { OperationId = Guid.NewGuid().ToString(), Effort = "high" }, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatch.StatusCode);
        Assert.Equal("prediction_send_unavailable", (await mismatch.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!.Error);

        using var first = await phone.PostAsJsonAsync(sendRoute, message, ApiJson.Wire, ct);
        first.EnsureSuccessStatusCode();
        var result = (await first.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!;
        Assert.Equal(CommandState.Accepted, result.Status);
        Assert.Equal(CommandAction.Send, result.Action);
        Assert.Equal(message.OperationId, result.OperationId);

        latest = "turn-2";
        using var replay = await phone.PostAsJsonAsync(sendRoute, message, ApiJson.Wire, ct);
        replay.EnsureSuccessStatusCode();
        Assert.Equal(result, await replay.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));

        using var stale = await phone.PostAsJsonAsync(sendRoute, message with { OperationId = Guid.NewGuid().ToString() }, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, stale.StatusCode);
        Assert.Equal("prediction_turn_changed", (await stale.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!.Error);

        var dispatch = Assert.Single(native.Requests, request => Method(request) == "turn/start").GetProperty("params");
        Assert.Equal(message.OperationId, dispatch.GetProperty("clientUserMessageId").GetString());
        Assert.Equal("Check the results.", dispatch.GetProperty("input")[0].GetProperty("text").GetString());
        Assert.Equal("previous-model", dispatch.GetProperty("model").GetString());
        Assert.Equal("medium", dispatch.GetProperty("effort").GetString());
        Assert.DoesNotContain(native.Requests, request => Method(request) is "turn/steer" or "thread/settings/update" or "thread/queue/add");
    }

    [Fact(Timeout = 30000)]
    public async Task IneligibleOrUnavailableTurnDoesNotExposeAComposerPrediction()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        var status = "completed";
        native.ExtraSend = (stream, request) =>
        {
            if (Method(request) == "thread/turns/list")
                stream.Reply(request, new { data = new[] { new { id = "turn", status } } });
            else if (Method(request) == "thread/sample")
                stream.Error(request, -32601, "Experimental sampling is unavailable.");
            else
                throw new InvalidOperationException("Unexpected composer prediction operation.");
        };
        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock,
            composerPredictions: new NativeComposerPredictions(native.Context, native.Clock));
        await using var server = new ServerFixture { OverrideSource = source };
        server.UseRealHttp();
        using var phone = (await server.Phone()).Client;
        var empty = new ComposerPrediction("turn", null);

        foreach (var runtime in new[] { "active", "notLoaded" })
        {
            native.Thread = ThreadWithStatus(runtime);
            Assert.Equal(empty, await Predict(phone, empty.TurnId, ct));
        }
        native.Thread = ThreadWithStatus("idle");
        status = "interrupted";
        Assert.Equal(empty, await Predict(phone, empty.TurnId, ct));
        Assert.DoesNotContain(native.Requests, request => Method(request) == "thread/sample");

        status = "completed";
        Assert.Equal(empty, await Predict(phone, empty.TurnId, ct));
        Assert.Equal(empty, await Predict(phone, empty.TurnId, ct));
        Assert.Single(native.Requests, request => Method(request) == "thread/sample");
    }

    [Fact(Timeout = 30000)]
    public async Task UnloadedTurnOnlySamplesFromBoundedReadOnlyContextOnExplicitRequest()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new ColdPredictionPeer();
        await using var server = new ServerFixture { OverrideSource = native.Source };
        server.UseRealHttp();
        using var phone = (await server.Phone()).Client;
        var empty = new ComposerPrediction("turn", null);

        Assert.Equal(empty, await Predict(phone, "turn", ct));
        Assert.Equal(empty, await Predict(phone, "turn", ct, manual: false));
        using var invalid = await phone.PostAsJsonAsync(Route, new { turnId = "turn", manual = "true" }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Empty(native.Writes);

        var expected = new ComposerPrediction("turn", "Check the summary.");
        Assert.Equal(expected, await Predict(phone, "turn", ct, manual: true));
        Assert.Equal(expected, await Predict(phone, "turn", ct, manual: true));
        Assert.Equal(empty, await Predict(phone, "turn", ct));

        var writes = native.Writes;
        Assert.Equal(new[] { "thread/start", "turn/start", "thread/unsubscribe" }, writes.Select(Method));
        var metadata = writes[0].GetProperty("params");
        Assert.True(metadata.GetProperty("ephemeral").GetBoolean());
        Assert.Equal("composer_prediction", metadata.GetProperty("threadSource").GetString());
        Assert.Equal("gpt-6-luna", metadata.GetProperty("model").GetString());
        Assert.False(metadata.GetProperty("allowProviderModelFallback").GetBoolean());
        Assert.Equal(":read-only", metadata.GetProperty("permissions").GetString());
        Assert.Empty(metadata.GetProperty("runtimeWorkspaceRoots").EnumerateArray());
        var scratch = metadata.GetProperty("cwd").GetString();
        Assert.NotEqual(native.WorkingDirectory, scratch);
        Assert.False(Directory.Exists(scratch));
        var config = metadata.GetProperty("config");
        Assert.False(config.GetProperty("features.hooks").GetBoolean());
        Assert.False(config.GetProperty("features.shell_tool").GetBoolean());
        Assert.All(config.GetProperty("mcp_servers").EnumerateObject(), entry => Assert.False(entry.Value.GetProperty("enabled").GetBoolean()));
        Assert.Equal(0, config.GetProperty("thread_unload_delay_secs").GetInt32());

        var start = writes[1].GetProperty("params");
        Assert.Equal(ColdPredictionPeer.TemporaryThreadId, start.GetProperty("threadId").GetString());
        Assert.Equal(ColdPredictionPeer.TemporaryThreadId, writes[2].GetProperty("params").GetProperty("threadId").GetString());
        Assert.Equal("prediction", start.GetProperty("outputSchema").GetProperty("required")[0].GetString());
        var prompt = start.GetProperty("input")[0].GetProperty("text").GetString();
        Assert.Contains("Prepare the summary.", prompt, StringComparison.Ordinal);
        Assert.Contains("The summary is ready.", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("private-image-path", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("private-tool-result", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("private-commentary", prompt, StringComparison.Ordinal);
    }

    [Fact(Timeout = 30000)]
    public async Task ColdPredictionRefusesChangedAndIneligibleSourceWithoutSending()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new ColdPredictionPeer();
        await using var server = new ServerFixture { OverrideSource = native.Source };
        server.UseRealHttp();
        using var phone = (await server.Phone()).Client;
        var empty = new ComposerPrediction("turn", null);

        native.Archived = true;
        Assert.Equal(empty, await Predict(phone, "turn", ct, manual: true));
        native.Archived = false;
        native.Status = "interrupted";
        Assert.Equal(empty, await Predict(phone, "turn", ct, manual: true));
        native.Status = "completed";
        native.RetargetHistory = true;
        Assert.Equal(empty, await Predict(phone, "turn", ct, manual: true));
        native.RetargetHistory = false;
        native.ChangeBeforeGeneration = true;
        Assert.Equal(empty, await Predict(phone, "turn", ct, manual: true));
        Assert.Empty(native.Writes);
    }

    [Fact(Timeout = 30000)]
    public async Task ColdPredictionDiscardsTemporaryToolActivity()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new ColdPredictionPeer { ToolAttemptDuringGeneration = true };
        await using var server = new ServerFixture { OverrideSource = native.Source };
        server.UseRealHttp();
        using var phone = (await server.Phone()).Client;

        Assert.Equal(new ComposerPrediction("turn", null), await Predict(phone, "turn", ct, manual: true));
        Assert.Equal(new[] { "thread/start", "turn/start", "turn/interrupt", "thread/unsubscribe" }, native.Writes.Select(Method));
        Assert.All(native.Writes.Skip(1), request =>
            Assert.Equal(ColdPredictionPeer.TemporaryThreadId, request.GetProperty("params").GetProperty("threadId").GetString()));
    }

    private sealed class ColdPredictionPeer : IAsyncDisposable
    {
        internal const string TemporaryThreadId = "prediction-thread";
        private readonly NativeSourcePeer native = new();
        private readonly NativeSessionConnection sessions;
        internal string WorkingDirectory { get; } = Path.Combine(Path.GetTempPath(), "fixture-prediction-source");
        internal NativeCodexSource Source { get; }
        internal string LatestTurnId = "turn", Status = "completed";
        internal bool Archived, RetargetHistory, ChangeBeforeGeneration, ToolAttemptDuringGeneration;

        internal JsonElement[] Writes => native.Requests.Where(request => Method(request) is not
            ("initialize" or "initialized" or "account/read" or "thread/read" or "thread/list" or "thread/turns/list" or
             "thread/items/list" or "model/list" or "config/read")).ToArray();

        internal ColdPredictionPeer()
        {
            native.Thread = JsonSerializer.SerializeToElement(new
            {
                id = "fixture", cwd = WorkingDirectory, ephemeral = false, status = new { type = "notLoaded" }
            });
            sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
            var desktop = new DesktopIpcClient(new FixtureDesktopFactory(), native.Clock);
            var archive = new NativeChatArchive(native.Context, sessions, desktop, DesktopPendingQueue.ForProfile(WorkingDirectory), ownsDesktop: true);
            Source = new NativeCodexSource(native.Context, native.Observations, native.Clock, archive: archive,
                composerPredictions: new NativeComposerPredictions(native.Context, native.Clock, new NativeTitleGeneration(native.Context, native.Rpc), archive));
            native.ExtraSend = Reply;
        }

        private void Reply(FixtureRpcTransport stream, JsonElement frame)
        {
            switch (Method(frame))
            {
                case "thread/turns/list":
                    stream.Reply(frame, new { data = new[] { new { id = LatestTurnId, status = Status } } });
                    break;
                case "thread/list":
                    var archived = frame.GetProperty("params").GetProperty("archived").GetBoolean();
                    stream.Reply(frame, new { data = Archived == archived ? new[] { new { id = "fixture", cwd = WorkingDirectory } } : [], nextCursor = (string?)null });
                    break;
                case "thread/items/list":
                    stream.Reply(frame, History());
                    break;
                case "model/list":
                    if (ChangeBeforeGeneration) LatestTurnId = "next-turn";
                    stream.Reply(frame, new { data = new[] { new { model = "gpt-6-luna", supportedReasoningEfforts = new[] { new { reasoningEffort = "low" } } } } });
                    break;
                case "config/read":
                    stream.Reply(frame, new { config = new { } });
                    break;
                case "thread/start":
                    stream.Reply(frame, new { thread = new { id = TemporaryThreadId, ephemeral = true } });
                    break;
                case "turn/start":
                    CompletePrediction(stream, frame);
                    break;
                case "turn/interrupt":
                case "thread/unsubscribe":
                    stream.Reply(frame, new { status = "unsubscribed" });
                    break;
                default:
                    throw new InvalidOperationException("Unexpected operation in cold prediction fixture.");
            }
        }

        private object History()
        {
            var turnId = RetargetHistory ? "incorrect-turn" : "turn";
            return new
            {
                data = new object[]
                {
                    new { turnId, item = new { type = "agentMessage", phase = "final_answer", text = "The summary is ready." } },
                    new { turnId, item = new { type = "agentMessage", phase = "commentary", text = "private-commentary" } },
                    new { turnId, item = new { type = "commandExecution", text = "private-tool-result" } },
                    new { turnId, item = new { type = "userMessage", content = new object[]
                    {
                        new { type = "localImage", path = "private-image-path" },
                        new { type = "text", text = "Prepare the summary." }
                    } } }
                }
            };
        }

        private void CompletePrediction(FixtureRpcTransport stream, JsonElement frame)
        {
            const string turnId = "prediction-turn";
            stream.Reply(frame, new { turn = new { id = turnId } });
            void Notice(string method, object parameters) => stream.Feed(JsonSerializer.Serialize(new { method, @params = parameters }));
            Notice("turn/started", new { threadId = TemporaryThreadId, turn = new { id = turnId } });
            if (ToolAttemptDuringGeneration)
                Notice("item/started", new { threadId = TemporaryThreadId, turnId, item = new { type = "commandExecution" } });
            Notice("item/completed", new
            {
                threadId = TemporaryThreadId,
                turnId,
                item = new { type = "agentMessage", text = "{\"prediction\":\"Check the summary.\"}" }
            });
            if (!ToolAttemptDuringGeneration)
                Notice("turn/completed", new { threadId = TemporaryThreadId, turn = new { id = turnId, status = "completed" } });
        }

        public async ValueTask DisposeAsync()
        {
            await Source.DisposeAsync();
            await sessions.DisposeAsync();
            await native.DisposeAsync();
        }
    }

    private static JsonElement ThreadWithStatus(string runtime) =>
        JsonSerializer.SerializeToElement(new { id = "fixture", status = new { type = runtime } });

    private static string? Method(JsonElement request) => request.GetProperty("method").GetString();

    private static async Task<ComposerPrediction?> Predict(HttpClient client, string turnId, CancellationToken ct, bool? manual = null)
    {
        object body = manual is { } explicitMode ? new { turnId, manual = explicitMode } : new { turnId };
        using var response = await client.PostAsJsonAsync(Route, body, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ComposerPrediction>(ApiJson.Wire, ct);
    }
}
