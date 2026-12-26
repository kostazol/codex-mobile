using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Queues;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Queues;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

[Collection(nameof(NativeDesktopQueueAdmissionTests))]
public sealed class NativeDesktopQueueAdmissionTests
{
    private sealed class SeparateDesktop : IDesktopThreadActivityTool, IDesktopQueueWake
    {
        public string? Phase { get; set; } = "running";
        public string? ArchivePhase { get; set; }
        public int ArchivePhaseReads { get; private set; }
        public Action? Wake { get; set; }
        public bool CanWake { get; set; } = true;
        public bool WakeSucceeds { get; set; } = true;
        public int MissedOwnerReads { get; set; }
        public Task<string?> PhaseAsync(string threadId, string turnId, CancellationToken ct)
        {
            Assert.Equal("fixture", threadId);
            Assert.Equal("turn", turnId);
            if (MissedOwnerReads > 0) { MissedOwnerReads--; return Task.FromResult<string?>(null); }
            return Task.FromResult(Phase);
        }
        public Task<string?> ArchivePhaseAsync(string threadId, string turnId, CancellationToken ct)
        {
            Assert.Equal("fixture", threadId);
            Assert.Equal("turn", turnId);
            ArchivePhaseReads++;
            return Task.FromResult(ArchivePhase);
        }
        public Task<bool> AvailableAsync(string threadId, CancellationToken ct) => Task.FromResult(CanWake);
        public Task<bool> RequestAsync(string threadId, Action verify, CancellationToken ct)
        {
            Assert.Equal("fixture", threadId);
            verify();
            Wake!();
            return Task.FromResult(WakeSucceeds);
        }
    }

    [Theory(Timeout = 30000)]
    [InlineData(false, false, true, true, false, 0)]
    [InlineData(true, false, true, true, false, 0)]
    [InlineData(false, true, true, true, false, 0)]
    [InlineData(false, true, true, false, false, 0)]
    [InlineData(true, true, true, true, false, 0)]
    [InlineData(true, true, true, true, false, 0, "exact")]
    [InlineData(true, true, true, true, false, 0, "changed")]
    [InlineData(true, true, true, true, false, 0, "metadata")]
    [InlineData(true, true, true, true, false, 0, "partial")]
    [InlineData(true, true, true, true, false, 0, "consumed")]
    [InlineData(true, true, true, true, false, 0, "consumed-timeout")]
    [InlineData(true, true, true, true, false, 0, "consumed-changed")]
    [InlineData(true, true, true, true, false, 0, "consumed-stale")]
    [InlineData(true, true, true, true, false, 0, "consumed-duplicate")]
    [InlineData(true, true, true, true, false, 0, "consumed-bad-cursor")]
    [InlineData(true, true, true, true, false, 0, "consumed-larger-history")]
    [InlineData(true, true, true, true, false, 0, "consumed-different-client")]
    [InlineData(true, true, true, true, false, 0, "consumed-foreign")]
    [InlineData(true, true, true, true, false, 0, "consumed-file")]
    [InlineData(false, true, false, false, false, 0)]
    [InlineData(false, false, true, true, true, 0)]
    [InlineData(false, false, true, true, false, 18)]
    public async Task SeparateDesktopUsesTheSharedQueueWithoutResumingOrOverridingSettings(bool lostReceipt, bool idle, bool canWake, bool wakeSucceeds, bool writerConflict, int mirroredCount, string? receiptReadback = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var disconnected = new FixtureDesktopFactory { Create = () => throw new IOException("No legacy Desktop pipe.") };
        await using var desktop = new DesktopSubscriptions(new DesktopIpcClient(disconnected, TimeProvider.System), TimeProvider.System);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop));
        native.Thread = JsonSerializer.SerializeToElement(new { id = "fixture", model = "foreign-default", reasoningEffort = "max", status = new { type = "notLoaded" } });
        var app = new SeparateDesktop { Phase = idle ? "idle" : "running", CanWake = canWake, WakeSucceeds = wakeSucceeds };
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop, app);
        // This IPC client has no transport and can never dispatch a legacy command.
        await using var ipc = new DesktopIpcClient(disconnected, TimeProvider.System);
        var owner = new NativeMessageOwner(reads, new DesktopOwnerCommands(ipc));
        var catalog = new NativeComposerCatalog(native.Context, native.Clock);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        await using var messages = new NativeMessages(native.Context, native.Observations, catalog, sessions, owner, time: native.Clock, desktopWake: app);
        var retention = new NativeHistoryAttachments(native.Context, new(Path.GetTempPath()), new ObservedAttachments(), new DeviceAuthorization(new MemoryDocuments(), native.Clock), native.Clock);
        const string waitingText = "Repeated text in distinct messages";
        var queued = Enumerable.Range(0, mirroredCount).Select(index => new
        {
            id = $"native-{index}", clientUserMessageId = $"desktop-{index}",
            input = JsonSerializer.SerializeToElement(new[] { new { type = "text", text = waitingText } }),
            responsesapiClientMetadata = (object?)null
        }).ToList();
        var pending = new FixedPending(JsonSerializer.SerializeToElement(Enumerable.Range(0, mirroredCount == 0 ? 0 : mirroredCount + 1).Select(index => new
        {
            id = index == mirroredCount ? "Desktop-0" : $"desktop-{index}", text = waitingText, context = new { prompt = waitingText }
        })));
        var wakeFailures = 0;
        await using var queue = new NativeQueues(native.Context, native.Observations, catalog, sessions, messages, retention, owner, pending,
            time: native.Clock, desktopWake: app, wakeFailed: () => wakeFailures++);
        await using var activity = new NativeActivity(native.Context, native.Observations, native.Clock, reads);
        var request = new MessageRequest(Guid.NewGuid().ToString(), "Queue a synthetic reply", null, null, [], [], Delivery: "queue");
        var written = false;
        var alreadyConsumed = receiptReadback?.StartsWith("consumed", StringComparison.Ordinal) == true;
        var withFile = receiptReadback == "consumed-file";
        var historyAnchor = JsonSerializer.SerializeToElement(new { turnId = "turn", item = new { id = "history-anchor", type = "agentMessage" } });
        JsonElement consumedRow = default;
        var wakes = 0;
        var refusedResumes = 0;
        var receiptHistoryReads = 0;
        app.Wake = () =>
        {
            Assert.True(idle);
            Assert.True(written);
            wakes++;
        };
        native.ExtraSend = (stream, frame) =>
        {
            var method = frame.GetProperty("method").GetString();
            switch (method)
            {
                case "model/list": stream.Reply(frame, new { data = Array.Empty<object>() }); break;
                case "plugin/installed": stream.Reply(frame, new { marketplaces = Array.Empty<object>() }); break;
                case "thread/turns/list": stream.Reply(frame, new { data = new[] { new { id = "turn", status = idle ? "completed" : "inProgress" } } }); break;
                case "thread/items/list":
                    if (!alreadyConsumed || frame.GetProperty("params").TryGetProperty("turnId", out _))
                    {
                        stream.Reply(frame, new { data = Array.Empty<object>(), nextCursor = (string?)null });
                        break;
                    }
                    Assert.True(written);
                    receiptHistoryReads++;
                    var history = receiptReadback switch
                    {
                        "consumed-duplicate" => new[] { consumedRow, JsonSerializer.SerializeToElement(new { turnId = "another-turn", item = consumedRow.GetProperty("item") }), historyAnchor },
                        _ => new[] { consumedRow, historyAnchor }
                    };
                    var cursor = receiptReadback switch { "consumed-bad-cursor" => "", "consumed-larger-history" => "older-items", _ => null };
                    stream.Reply(frame, new { data = history, nextCursor = cursor });
                    break;
                case "thread/goal/get": stream.Reply(frame, new { goal = (object?)null }); break;
                case "thread/queue/list":
                    stream.Reply(frame, new { data = queued, nextCursor = written && receiptReadback == "partial" ? "next" : null });
                    break;
                case "thread/resume":
                    Assert.True(writerConflict);
                    Assert.False(written);
                    refusedResumes++;
                    stream.Error(frame, -32600, "thread already has an active writer");
                    break;
                case "thread/queue/add":
                    Assert.False(written);
                    written = true;
                    var parameters = frame.GetProperty("params");
                    Assert.Equal("fixture", parameters.GetProperty("threadId").GetString());
                    var nativeId = parameters.GetProperty("clientUserMessageId").GetString()!;
                    if (withFile) Assert.Equal(request.OperationId, nativeId);
                    else Assert.NotEqual(request.OperationId, nativeId);
                    Assert.Equal(request.OperationId, NativeQueueClientId.OperationId(nativeId));
                    var preparedText = parameters.GetProperty("input")[0].GetProperty("text").GetString()!;
                    if (withFile) Assert.Contains(request.Text, preparedText);
                    else Assert.Equal(request.Text, preparedText);
                    Assert.Equal(3, parameters.EnumerateObject().Count());
                    if (alreadyConsumed)
                    {
                        // Model a foreign producer using the original API UUID.
                        // The requested write itself did not take effect.
                        var independentInput = new[] { new { type = "text", text = request.Text, text_elements = Array.Empty<object>() } };
                        var content = receiptReadback == "consumed-changed"
                            ? JsonSerializer.SerializeToElement(new[] { new { type = "text", text = "Changed in Desktop", text_elements = Array.Empty<object>() } })
                            : receiptReadback == "consumed-foreign" ? JsonSerializer.SerializeToElement(independentInput) : parameters.GetProperty("input").Clone();
                        consumedRow = JsonSerializer.SerializeToElement(new { turnId = "consuming-turn", item = new
                        {
                            id = "different-history-id", type = "userMessage",
                            clientId = receiptReadback switch
                            {
                                "consumed-different-client" => "another-client",
                                "consumed-foreign" => request.OperationId,
                                _ => nativeId
                            },
                            content,
                            startedAtMs = native.Clock.GetUtcNow().ToUnixTimeMilliseconds() - (receiptReadback == "consumed-stale" ? 1 : 0),
                            completedAtMs = native.Clock.GetUtcNow().ToUnixTimeMilliseconds()
                        } });
                    }
                    else if (mirroredCount != 0 || receiptReadback is not null)
                    {
                        var stored = receiptReadback == "changed"
                            ? JsonSerializer.SerializeToElement(new[] { new { type = "text", text = "A different message", text_elements = Array.Empty<object>() } })
                            : parameters.GetProperty("input").Clone();
                        queued.Add(new { id = "native-item", clientUserMessageId = nativeId, input = stored,
                            responsesapiClientMetadata = receiptReadback == "metadata" ? (object)new { fixture = "unexpected attribution" } : null });
                    }
                    if (receiptReadback != "consumed-timeout")
                        stream.Reply(frame, new { queuedSubmission = new { id = "native-item", clientUserMessageId = lostReceipt ? "other" : nativeId } });
                    break;
                default: throw new InvalidOperationException("Unexpected native operation: " + method);
            }
        };
        var epoch = await native.Context.IdentityAsync(ct);
        var authority = new CommandContext(epoch, "synthetic", () => Task.CompletedTask, () => { });
        Assert.Equal(idle ? "idle" : "running", (await activity.ActivityAsync("fixture", epoch, ct)).Phase);
        var composer = await messages.ComposerAsync("fixture", epoch, ct);
        Assert.Equal(!idle || canWake, composer.CanSend);
        Assert.False(composer.CanStop);
        Assert.Null(composer.SelectedModel);
        Assert.Null(composer.SelectedEffort);
        Assert.True(composer.QueueOnly);
        var connect = await Assert.ThrowsAsync<ApiFault>(() => messages.ConnectSessionAsync("fixture", authority, ct));
        Assert.Equal("desktop_handoff_waiting", connect.Code);
        var rejected = await Assert.ThrowsAsync<ApiFault>(() => queue.EnqueueAsync("fixture", request with { Model = "requested" }, [], authority, ct));
        Assert.Equal(422, rejected.Status);
        var stop = await Assert.ThrowsAsync<ApiFault>(() => messages.StopAsync("fixture", authority, ct));
        Assert.Equal(422, stop.Status);
        Assert.Equal("adapt_pc_server", stop.RequiredAction);
        Assert.False(written);
        if (idle && !canWake)
        {
            var noWake = await Assert.ThrowsAsync<DesktopCompatibilityFault>(() => queue.EnqueueAsync("fixture", request, [], authority, ct));
            Assert.Equal("desktop_incompatible", noWake.Code);
            Assert.False(written);
            Assert.Equal(0, wakes);
            return;
        }
        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, activity: activity, messages: messages, queues: queue);
        await using var http = new ServerFixture { OverrideSource = source };
        http.UseRealHttp();
        var (phone, session) = await http.Phone();
        using var client = phone;
        if (withFile)
        {
            var device = http.Services.GetRequiredService<CommandAdmission>().CapturePairedDevice(epoch, session.DeviceId);
            var uploads = http.Services.GetRequiredService<AttachmentStore>();
            var file = await AttachmentStoreFixture.UploadAsync(uploads, device.Scope, "notes.txt", "text/plain", "Synthetic file"u8.ToArray(), ct);
            request = request with { AttachmentIds = [file.Id] };
        }
        app.MissedOwnerReads = writerConflict ? 2 : 0;
        const string queueRoute = "/v1/threads/fixture/queue";
        if (mirroredCount != 0)
        {
            var before = (await client.GetFromJsonAsync<QueuePage>(queueRoute, ApiJson.Wire, ct))!;
            Assert.Equal(queued.Select(row => row.id).Append("Desktop-0"), before.Items.Select(item => item.Id));
            Assert.False(before.Items[^1].CanMutate);
        }
        using var first = await client.PostAsJsonAsync("/v1/threads/fixture/messages", request, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var result = (await first.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!;
        Assert.Equal(request.OperationId, result.OperationId);
        var confirmed = !lostReceipt || receiptReadback is "exact" or "consumed" or "consumed-timeout" or "consumed-larger-history";
        Assert.Equal(confirmed ? CommandState.Accepted : CommandState.Uncertain, result.Status);
        Assert.Equal(CommandAction.Queue, result.Action);
        using var replay = await client.PostAsJsonAsync("/v1/threads/fixture/messages", request, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(result, await replay.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
        if (mirroredCount != 0)
        {
            var after = (await client.GetFromJsonAsync<QueuePage>(queueRoute, ApiJson.Wire, ct))!;
            Assert.Equal(20, after.Items.Length);
            Assert.Equal(queued.Select(row => row.id).Append("Desktop-0"), after.Items.Select(item => item.Id));
            Assert.Equal("native-item", Assert.Single(after.Items, item => item.Message.OperationId == request.OperationId).Id);
            using var full = await client.PostAsJsonAsync("/v1/threads/fixture/messages", request with { OperationId = Guid.NewGuid().ToString() }, ApiJson.Wire, ct);
            Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
            Assert.Equal("queue_full", (await full.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!.Error);
        }
        Assert.Equal(idle && confirmed && !alreadyConsumed ? 1 : 0, wakes);
        Assert.Equal(idle && confirmed && !wakeSucceeds ? 1 : 0, wakeFailures);
        Assert.Equal(alreadyConsumed && !withFile ? 1 : 0, receiptHistoryReads);
        Assert.Equal(writerConflict ? 1 : 0, refusedResumes);
        Assert.True(written);
        Assert.Empty(disconnected.Connections);
    }

    [Theory(Timeout = 30000)]
    [InlineData("success", true, true)]
    [InlineData("released-after-read", true, true)]
    [InlineData("writer-conflict", true, false)]
    [InlineData("unverified-after-read", true, false)]
    [InlineData("desktop-resumed", true, false)]
    [InlineData("running", false, false)]
    [InlineData("waiting", false, false)]
    [InlineData("native-queue", false, false)]
    [InlineData("native-queue-budget", false, false)]
    [InlineData("desktop-pending", false, false)]
    [InlineData("desktop-pending-unavailable", false, false)]
    [InlineData("active-goal", false, false)]
    [InlineData("unknown-goal", false, false)]
    [InlineData("runtime-flags", false, false)]
    [InlineData("turn-changed-after-resume", true, false)]
    [InlineData("queue-appeared-after-resume", true, false)]
    [InlineData("goal-activated-after-resume", true, false)]
    public async Task ExplicitIdleDesktopConnectControlsTheSameChatOnlyAfterNativeWriterAdmission(string scenario, bool eligible, bool accept)
    {
        var ct = TestContext.Current.CancellationToken;
        const string threadId = "fixture";
        const string model = "fixture-model";
        var disconnected = new FixtureDesktopFactory { Create = () => throw new IOException("No legacy Desktop pipe.") };
        await using var desktop = new DesktopSubscriptions(new DesktopIpcClient(disconnected, TimeProvider.System), TimeProvider.System);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop));
        var managed = native.Thread;
        native.Thread = JsonSerializer.SerializeToElement(new
        {
            id = threadId,
            status = new { type = "notLoaded", activeFlags = scenario == "runtime-flags" ? new[] { "waitingOnUserInput" } : [] }
        });
        var desktopPhase = scenario is "running" or "waiting" ? scenario : "idle";
        var app = new SeparateDesktop { Phase = desktopPhase, ArchivePhase = desktopPhase };
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop, app);
        await using var ipc = new DesktopIpcClient(disconnected, TimeProvider.System);
        var owner = new NativeMessageOwner(reads, new DesktopOwnerCommands(ipc));
        await using var catalog = new NativeComposerCatalog(native.Context, native.Clock);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        var pending = new FixedPending(JsonSerializer.SerializeToElement<object>(scenario switch
        {
            "desktop-pending" => new[] { new { id = "desktop-row", text = "Waiting", context = new { prompt = "Waiting" } } },
            "desktop-pending-unavailable" => new { },
            _ => Array.Empty<object>()
        }));
        await using var messages = new NativeMessages(native.Context, native.Observations, catalog, sessions, owner,
            time: native.Clock, desktopWake: app, desktopPending: pending);
        var retention = new NativeHistoryAttachments(native.Context, new(Path.GetTempPath()), new ObservedAttachments(),
            new DeviceAuthorization(new MemoryDocuments(), native.Clock), native.Clock);
        await using var queues = new NativeQueues(native.Context, native.Observations, catalog, sessions, messages, retention, owner, pending);
        var resumed = false;
        var showQueue = false;
        const string connectRoute = "/v1/threads/fixture/connect?desktopHandoff=true";
        static string Method(JsonElement frame) => frame.GetProperty("method").GetString()!;
        native.ExtraSend = (stream, frame) =>
        {
            switch (Method(frame))
            {
                case "thread/turns/list":
                    stream.Reply(frame, new { data = new[] { new { id = resumed && scenario == "turn-changed-after-resume" ? "newer-turn" : "turn", status = "completed" } } });
                    break;
                case "thread/queue/list":
                    if (scenario == "native-queue-budget") { stream.Reply(frame, new { data = new { } }); break; }
                    object[] rows = showQueue || scenario == "native-queue" || resumed && scenario == "queue-appeared-after-resume"
                        ? [new { id = "native-row", clientUserMessageId = "native-client", input = new[] { new { type = "text", text = "Waiting" } } }] : [];
                    stream.Reply(frame, new { data = rows, nextCursor = (string?)null });
                    break;
                case "thread/goal/get":
                    if (scenario == "unknown-goal") stream.Reply(frame, new { });
                    else stream.Reply(frame, new { goal = scenario == "active-goal" || resumed && scenario == "goal-activated-after-resume"
                        ? new { threadId, status = "active", objective = "Fixture goal", tokensUsed = 0, timeUsedSeconds = 0 } : null });
                    break;
                case "model/list":
                    stream.Reply(frame, new { data = new[] { new { model, supportedReasoningEfforts = new[] { new { reasoningEffort = "low" } }, defaultReasoningEffort = "low" } } });
                    break;
                case "plugin/installed":
                    stream.Reply(frame, new { marketplaces = Array.Empty<object>() });
                    break;
                case "configRequirements/read":
                    stream.Reply(frame, new { requirements = (object?)null });
                    break;
                case "thread/resume":
                    if (scenario == "writer-conflict") stream.Error(frame, -32600, "thread already has an active writer");
                    else
                    {
                        resumed = true;
                        var conflict = Assert.Throws<ApiFault>(() => sessions.HoldOwnerMutation(threadId));
                        Assert.Equal("desktop_handoff_waiting", conflict.Code);
                        native.Thread = managed;
                        stream.Reply(frame, new { thread = managed, model, reasoningEffort = "low" });
                    }
                    break;
                default: throw new InvalidOperationException("Unexpected native operation: " + Method(frame));
            }
        };
        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, messages: messages, queues: queues);
        await using var http = new ServerFixture { OverrideSource = source };
        http.UseRealHttp();
        var (phone, _) = await http.Phone();
        using var client = phone;
        var before = (await client.GetFromJsonAsync<ComposerOptions>("/v1/threads/fixture/composer", ApiJson.Wire, ct))!;
        Assert.True(before.QueueOnly);
        Assert.Empty(before.Models);
        Assert.Equal(eligible, before.CanAttemptDesktopHandoff);
        Assert.Empty(Writes());

        if (scenario == "released-after-read") app.Phase = app.ArchivePhase = "notLoaded";
        if (scenario == "unverified-after-read") app.Phase = app.ArchivePhase = null;
        if (scenario == "desktop-resumed") app.Phase = app.ArchivePhase = "running";
        using var connected = await client.PostAsJsonAsync(connectRoute, new { }, ApiJson.Wire, ct);
        if (accept)
        {
            connected.EnsureSuccessStatusCode();
            Assert.Equal(new ConnectedSession(true), await connected.Content.ReadFromJsonAsync<ConnectedSession>(ApiJson.Wire, ct));
            var after = (await client.GetFromJsonAsync<ComposerOptions>("/v1/threads/fixture/composer", ApiJson.Wire, ct))!;
            Assert.False(after.QueueOnly);
            Assert.False(after.CanAttemptDesktopHandoff);
            Assert.Equal(model, after.SelectedModel);
            Assert.Equal("low", after.SelectedEffort);
            Assert.Contains(after.Models, choice => choice.Id == model && choice.Efforts.Contains("low"));
            showQueue = true;
            var queue = (await client.GetFromJsonAsync<QueuePage>("/v1/threads/fixture/queue", ApiJson.Wire, ct))!;
            var item = Assert.Single(queue.Items);
            Assert.NotEqual(false, item.CanMutate);
            Assert.True(item.Editable);
            Assert.True(item.CanSendNow);
        }
        else
        {
            var (status, code) = scenario switch
            {
                "native-queue-budget" => (HttpStatusCode.BadGateway, "source_budget_exceeded"),
                "desktop-pending-unavailable" => (HttpStatusCode.ServiceUnavailable, "queue_state_unavailable"),
                _ => (HttpStatusCode.UnprocessableEntity, "desktop_handoff_waiting")
            };
            Assert.Equal(status, connected.StatusCode);
            var error = (await connected.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!;
            Assert.Equal(code, error.Error);
            if (scenario == "writer-conflict") Assert.Contains("Desktop still holds", error.Message);
        }
        var writes = Writes();
        if (accept || scenario is "writer-conflict" or "turn-changed-after-resume" or "queue-appeared-after-resume" or "goal-activated-after-resume")
        {
            var request = Assert.Single(writes);
            Assert.Equal("thread/resume", Method(request));
            var parameters = request.GetProperty("params");
            Assert.Equal(threadId, parameters.GetProperty("threadId").GetString());
            Assert.True(parameters.GetProperty("excludeTurns").GetBoolean());
        }
        else Assert.Empty(writes);
        Assert.Empty(disconnected.Connections);

        JsonElement[] Writes() => native.Requests.Where(frame => Method(frame) == "thread/resume" || Method(frame).StartsWith("turn/", StringComparison.Ordinal) ||
            Method(frame) == "thread/settings/update" || Method(frame).StartsWith("thread/queue/", StringComparison.Ordinal) && Method(frame) != "thread/queue/list").ToArray();
    }

    [Theory(Timeout = 30000)]
    [InlineData(null)]
    [InlineData("writer-conflict")]
    [InlineData("newer-turn")]
    [InlineData("native-pending")]
    [InlineData("queue-arrival")]
    [InlineData("goal-activated")]
    [InlineData("runtime-changed")]
    [InlineData("local-command-in-flight")]
    [InlineData("unfinished-turn")]
    [InlineData("local-pending")]
    [InlineData("active-goal")]
    public async Task ReleasedSeparateDesktopQueueDeliveryResumesOnlyWithoutBlockers(string? blocker)
    {
        var ct = TestContext.Current.CancellationToken;
        const string threadId = "fixture";
        const string model = "fixture-model";
        var disconnected = new FixtureDesktopFactory { Create = () => throw new IOException("No legacy Desktop pipe.") };
        await using var desktop = new DesktopSubscriptions(new DesktopIpcClient(disconnected, TimeProvider.System), TimeProvider.System);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop));
        var idleThread = native.Thread;
        native.Thread = JsonSerializer.SerializeToElement(new { id = threadId, status = new { type = "notLoaded" } });
        var app = new SeparateDesktop { Phase = "notLoaded", ArchivePhase = "notLoaded" };
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop, app);
        await using var ipc = new DesktopIpcClient(disconnected, TimeProvider.System);
        var owner = new NativeMessageOwner(reads, new DesktopOwnerCommands(ipc));
        await using var catalog = new NativeComposerCatalog(native.Context, native.Clock);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        await using var messages = new NativeMessages(native.Context, native.Observations, catalog, sessions, owner, time: native.Clock, desktopWake: app);
        var retention = new NativeHistoryAttachments(native.Context, new(Path.GetTempPath()), new ObservedAttachments(), new DeviceAuthorization(new MemoryDocuments(), native.Clock), native.Clock);
        var pending = new FixedPending(blocker == "local-pending"
            ? JsonSerializer.SerializeToElement(new[] { new { id = "desktop-pending", text = "Pending in Desktop", context = new { prompt = "Pending in Desktop" } } })
            : JsonSerializer.SerializeToElement(Array.Empty<object>()));
        await using var queues = new NativeQueues(native.Context, native.Observations, catalog, sessions, messages, retention, owner, pending,
            time: native.Clock, desktopWake: app);
        await using var activity = new NativeActivity(native.Context, native.Observations, native.Clock, reads);
        var resumed = false;
        native.ExtraSend = (stream, frame) =>
        {
            switch (Method(frame))
            {
                case "thread/turns/list":
                    stream.Reply(frame, new { data = new[] { new { id = resumed && blocker == "newer-turn" ? "other-turn" : "turn", status = blocker == "unfinished-turn" ? "inProgress" : "completed" } }, nextCursor = (string?)null });
                    break;
                case "thread/queue/list":
                    object[] waiting = blocker == "native-pending" || resumed && blocker == "queue-arrival"
                        ? [new { id = "waiting-row", clientUserMessageId = "waiting-message", input = new[] { new { type = "text", text = "Waiting" } } }]
                        : [];
                    stream.Reply(frame, new { data = waiting, nextCursor = (string?)null });
                    break;
                case "thread/goal/get":
                    stream.Reply(frame, new { goal = new { threadId, status = blocker == "active-goal" || resumed && blocker == "goal-activated" ? "active" : "paused", objective = "Synthetic goal", tokensUsed = 0, timeUsedSeconds = 0 } });
                    break;
                case "model/list":
                    stream.Reply(frame, new { data = new[] { new { model, supportedReasoningEfforts = new[] { new { reasoningEffort = "low" } }, defaultReasoningEffort = "low" } } });
                    break;
                case "plugin/installed":
                    stream.Reply(frame, new { marketplaces = Array.Empty<object>() });
                    break;
                case "thread/resume":
                    if (blocker == "writer-conflict")
                    {
                        app.Phase = "running";
                        app.ArchivePhase = "running";
                        stream.Error(frame, -32600, "thread already has an active writer");
                        break;
                    }
                    resumed = true;
                    var concurrent = Assert.Throws<ApiFault>(() => sessions.HoldOwnerMutation(threadId));
                    Assert.Equal("desktop_handoff_waiting", concurrent.Code);
                    native.Thread = blocker == "runtime-changed"
                        ? JsonSerializer.SerializeToElement(new { id = threadId, name = "Synthetic", model, status = new { type = "active" } })
                        : idleThread;
                    stream.Reply(frame, new { thread = idleThread, model, reasoningEffort = "low" });
                    break;
                case "turn/start":
                    stream.Reply(frame, new { turn = new { id = "phone-turn" } });
                    break;
                default: throw new InvalidOperationException("Unexpected native operation: " + Method(frame));
            }
        };

        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, activity: activity, messages: messages, queues: queues);
        await using var http = new ServerFixture { OverrideSource = source };
        http.UseRealHttp();
        var (phone, _) = await http.Phone();
        using var client = phone;
        var request = new MessageRequest(Guid.NewGuid().ToString(), "Continue the same chat", null, null, [], [], Delivery: "queue");
        using var other = blocker == "local-command-in-flight"
            ? sessions.HoldOwnerMutation(threadId, native.Context.Capture(await native.Source.IdentityAsync(ct)))
            : null;

        await AssertPostAsync();
        var releaseChecks = app.ArchivePhaseReads;
        Assert.True(releaseChecks > 0);
        var writes = NativeWrites();
        string[] expectedWrites = blocker switch
        {
            null => ["thread/resume", "turn/start"],
            "writer-conflict" or "newer-turn" or "queue-arrival" or "goal-activated" or "runtime-changed" => ["thread/resume"],
            _ => []
        };
        Assert.Equal(expectedWrites, writes.Select(Method));
        if (writes.Length > 0)
        {
            var resume = writes[0].GetProperty("params");
            Assert.Equal(threadId, resume.GetProperty("threadId").GetString());
            Assert.True(resume.GetProperty("excludeTurns").GetBoolean());
        }
        if (blocker is null)
        {
            var start = writes[1].GetProperty("params");
            Assert.Equal(threadId, start.GetProperty("threadId").GetString());
            Assert.Equal(request.OperationId, start.GetProperty("clientUserMessageId").GetString());
            var input = Assert.Single(start.GetProperty("input").EnumerateArray());
            Assert.Equal(request.Text, input.GetProperty("text").GetString());
        }

        await AssertPostAsync();
        Assert.Equal(expectedWrites, NativeWrites().Select(Method));
        Assert.Equal(releaseChecks, app.ArchivePhaseReads);
        Assert.Empty(disconnected.Connections);
        using var guardReleased = sessions.HoldOwnerMutation(threadId);

        static string Method(JsonElement frame) => frame.GetProperty("method").GetString()!;
        JsonElement[] NativeWrites() => native.Requests.Where(frame => Method(frame) is
            "thread/resume" or "turn/start" or "turn/steer" or "thread/settings/update" ||
            Method(frame).StartsWith("thread/queue/", StringComparison.Ordinal) && Method(frame) != "thread/queue/list").ToArray();
        async Task AssertPostAsync()
        {
            using var response = await client.PostAsJsonAsync("/v1/threads/fixture/messages", request, ApiJson.Wire, ct);
            if (blocker is null)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal(new CommandResult(request.OperationId, CommandState.Accepted, CommandAction.Send),
                    await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
                return;
            }
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var error = (await response.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!;
            Assert.Equal("desktop_handoff_waiting", error.Error);
            Assert.False(error.Retryable);
        }
    }

    [Theory(Timeout = 30000)]
    [InlineData(true, """{"model":"gpt-6.1-sol","reasoningEffort":"low"}""", "gpt-6.1-sol", "low")]
    [InlineData(true, """{"model":"gpt-6.1-sol","reasoningEffort":[]}""", "gpt-6.1-sol", null)]
    [InlineData(true, """{"model":27,"reasoningEffort":"low"}""", null, "low")]
    [InlineData(true, """{"model":"  ","reasoningEffort":""}""", null, null)]
    [InlineData(true, """{"model":null,"reasoningEffort":null}""", null, null)]
    [InlineData(true, "{}", null, null)]
    [InlineData(true, null, null, null)]
    [InlineData(false, """{"model":"gpt-6.1-sol","reasoningEffort":"low"}""", null, null)]
    public async Task ComposerProjectsLastSavedSettingsOnlyForSeparateDesktop(bool confirmedOwner, string? metadata, string? expectedModel, string? expectedEffort)
    {
        var ct = TestContext.Current.CancellationToken;
        var disconnected = new FixtureDesktopFactory { Create = () => throw new IOException("No legacy Desktop pipe.") };
        await using var desktop = new DesktopSubscriptions(new DesktopIpcClient(disconnected, TimeProvider.System), TimeProvider.System);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop));
        var thread = metadata is null
            ? new JsonObject { ["model"] = new string('x', 201), ["reasoningEffort"] = "low\nother" }
            : JsonNode.Parse(metadata)!.AsObject();
        thread["id"] = "fixture";
        thread["status"] = new JsonObject { ["type"] = "notLoaded" };
        native.Thread = JsonSerializer.SerializeToElement(thread);
        var app = new SeparateDesktop { Phase = confirmedOwner ? "running" : null };
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop, app);
        await using var ipc = new DesktopIpcClient(disconnected, TimeProvider.System);
        var owner = new NativeMessageOwner(reads, new DesktopOwnerCommands(ipc));
        await using var catalog = new NativeComposerCatalog(native.Context, native.Clock);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        await using var messages = new NativeMessages(native.Context, native.Observations, catalog, sessions, owner, time: native.Clock);
        native.ExtraSend = (stream, frame) =>
        {
            switch (frame.GetProperty("method").GetString())
            {
                case "model/list": stream.Reply(frame, new { data = Array.Empty<object>() }); break;
                case "plugin/installed": stream.Reply(frame, new { marketplaces = Array.Empty<object>() }); break;
                case "thread/turns/list": stream.Reply(frame, new { data = new[] { new { id = "turn", status = "inProgress" } } }); break;
                case "configRequirements/read": stream.Reply(frame, new { requirements = (object?)null }); break;
                default: throw new InvalidOperationException("Unexpected native operation: " + frame.GetProperty("method").GetString());
            }
        };

        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, messages: messages);
        await using var http = new ServerFixture { OverrideSource = source };
        var (phone, _) = await http.Phone();
        using var client = phone;
        var page = await client.GetFromJsonAsync<JsonElement>("/v1/threads/fixture/composer", ApiJson.Wire, ct);
        Assert.Equal(confirmedOwner, page.TryGetProperty("queueOnly", out var queueOnly) && queueOnly.GetBoolean());
        Assert.True(page.GetProperty("canSend").GetBoolean());
        Assert.False(page.GetProperty("canStop").GetBoolean());
        Assert.Equal(confirmedOwner ? null : "gpt-6.1-sol", page.GetProperty("selectedModel").GetString());
        Assert.Equal(confirmedOwner ? null : "low", page.GetProperty("selectedEffort").GetString());
        var hasSaved = page.TryGetProperty("lastSavedDesktopSettings", out var saved);
        Assert.Equal(expectedModel is not null || expectedEffort is not null, hasSaved);
        if (hasSaved)
        {
            Assert.Equal(JsonValueKind.Object, saved.ValueKind);
            Assert.Equal(expectedModel, saved.GetProperty("model").GetString());
            Assert.Equal(expectedEffort, saved.GetProperty("effort").GetString());
        }
    }

    [Theory]
    [InlineData("ca56634d-5107-4f84-8cb1-e7e17c03ab57")]
    [InlineData("URN:UUID:CA56634D-5107-4F84-8CB1-E7E17C03AB57")]
    public void AppendedClientIdentityPreservesApiSpellingAndIsUnique(string operationId)
    {
        var first = NativeQueueClientId.ForAppend(operationId);
        Assert.NotEqual(first, NativeQueueClientId.ForAppend(operationId));
        Assert.Equal(operationId, NativeQueueClientId.OperationId(first));
        Assert.Equal(operationId, NativeQueueClientId.OperationId(operationId));
        var malformed = first[..^1] + "!";
        Assert.Equal(malformed, NativeQueueClientId.OperationId(malformed));
    }

    [Fact]
    public void EmptyClientIdsDoNotReduceTheCombinedQueueCount()
    {
        var source = JsonSerializer.SerializeToElement(new
        {
            data = Enumerable.Range(0, 20).Select(index => new
            {
                id = $"native-{index}", clientUserMessageId = index == 0 ? "" : $"client-{index}",
                input = new[] { new { type = "text", text = "Waiting" } }
            })
        });
        var pending = JsonSerializer.SerializeToElement(new[] { new { id = "", text = "Waiting", context = new { prompt = "Waiting" } } });

        var failure = Assert.Throws<ApiFault>(() => DesktopQueueProjection.Project("fixture", source, pending, canSend: false));
        Assert.Equal("queue_full", failure.Code);
    }

    private sealed class FixedPending(JsonElement rows) : IDesktopPendingQueue
    {
        public Task<JsonElement> ReadAsync(string id, CancellationToken ct) => Task.FromResult(rows);
    }

    [Theory(Timeout = 30000)]
    [InlineData("running", true, false, false)]
    [InlineData("idle", true, false, false)]
    [InlineData("idle", false, false, false)]
    [InlineData("running", true, true, false)]
    [InlineData("running", true, false, true)]
    [InlineData("running", true, false, false, "same-uuid")]
    [InlineData("running", true, false, false, "tagged-saved")]
    public async Task SavedNativeRestoreUsesTheSeparateDesktopQueueAndNeverReplaysUncertainty(string phase, bool canWake, bool desktopContext, bool loseReply, string? identityMode = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var disconnected = new FixtureDesktopFactory { Create = () => throw new IOException("No legacy Desktop pipe.") };
        await using var desktop = new DesktopSubscriptions(new DesktopIpcClient(disconnected, TimeProvider.System), TimeProvider.System);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop));
        native.Thread = JsonSerializer.SerializeToElement(new { id = "fixture", status = new { type = "notLoaded" } });
        var app = new SeparateDesktop { Phase = phase, CanWake = canWake };
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop, app);
        await using var ipc = new DesktopIpcClient(disconnected, TimeProvider.System);
        var owner = new NativeMessageOwner(reads, new DesktopOwnerCommands(ipc));
        var catalog = new NativeComposerCatalog(native.Context, native.Clock);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        await using var messages = new NativeMessages(native.Context, native.Observations, catalog, sessions, owner, time: native.Clock, desktopWake: app);
        var retention = new NativeHistoryAttachments(native.Context, new(Path.GetTempPath()), new ObservedAttachments(), new DeviceAuthorization(new MemoryDocuments(), native.Clock), native.Clock);
        var originalUuid = Guid.NewGuid().ToString();
        var unrelatedClient = identityMode == "same-uuid" ? NativeQueueClientId.ForAppend(originalUuid) : null;
        var pendingRows = unrelatedClient is null ? Array.Empty<object>() :
            [new { id = unrelatedClient, text = "Another queued message", context = new { prompt = "Another queued message" } }];
        var pending = new FixedPending(JsonSerializer.SerializeToElement(pendingRows));
        await using var queue = new NativeQueues(native.Context, native.Observations, catalog, sessions, messages, retention, owner, pending,
            time: native.Clock, desktopWake: app);
        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, messages: messages, queues: queue);
        await using var http = new ServerFixture
        {
            OverrideSource = source,
            ConfigureServices = services => { if (unrelatedClient is not null) services.AddSingleton<TimeProvider>(native.Clock); }
        };
        http.UseRealHttp();
        var (phone, session) = await http.Phone();
        using var client = phone;
        var epoch = await native.Context.IdentityAsync(ct);
        var admission = http.Services.GetRequiredService<CommandAdmission>();
        var authority = admission.CapturePairedDevice(epoch, session.DeviceId);
        var uploadScope = authority.Scope;
        if (phase == "idle" && canWake)
        {
            var (otherPhone, uploader) = await http.Phone();
            using var other = otherPhone;
            uploadScope = admission.CapturePairedDevice(epoch, uploader.DeviceId).Scope;
            Assert.NotEqual(authority.Scope, uploadScope);
        }
        var claims = http.Services.GetRequiredService<QueueClaims>();
        var uploads = http.Services.GetRequiredService<AttachmentStore>();
        var claimOperation = Guid.NewGuid().ToString();
        var restorationOperation = Guid.NewGuid().ToString();
        var originalClient = identityMode switch
        {
            "same-uuid" => originalUuid,
            "tagged-saved" => NativeQueueClientId.ForAppend(originalUuid),
            _ => "original-client-message"
        };
        var file = await AttachmentStoreFixture.UploadAsync(uploads, uploadScope, "notes.txt", "text/plain", "saved input"u8.ToArray(), ct);
        var stored = Assert.Single(await uploads.ResolveAsync(uploadScope, [file.Id]));
        var firstPin = await uploads.PinAsync(uploadScope, [file.Id], "fixture", originalClient);
        await uploads.ConfirmPinAsync(uploadScope, "fixture", originalClient, firstPin);
        var original = new JsonObject
        {
            ["id"] = "original-native-row",
            ["clientUserMessageId"] = originalClient,
            ["input"] = JsonSerializer.SerializeToNode(new object[]
            {
                new { type = "text", text = "restore exact contents", text_elements = Array.Empty<object>() },
                new { type = "mention", name = "notes.txt", path = stored.Path }
            }),
            ["responsesapiClientMetadata"] = new JsonObject { ["fixture"] = "original attribution" }
        };
        if (desktopContext) original["desktopRestore"] = new JsonObject { ["message"] = new JsonObject { ["context"] = new JsonObject { ["prompt"] = "keep original Desktop context" } } };
        await Assert.ThrowsAsync<ApiFault>(() => claims.ExecuteAsync(authority.Scope, "fixture", claimOperation, async hooks =>
        {
            await hooks.ReserveAsync(JsonSerializer.SerializeToElement(original));
            await hooks.ClaimedAsync();
            if (unrelatedClient is not null) throw new ApiFault(504, "command_outcome_unknown", "The saved original needs verification.");
            throw new ApiFault(409, "synthetic_pre_dispatch_refusal", "The saved original was not sent.");
        }, sourceEpoch: epoch, ct: ct));

        var additions = 0;
        var wakes = 0;
        app.Wake = () => { Assert.Equal(1, additions); wakes++; };
        var nativeRows = new List<JsonElement>();
        if (unrelatedClient is not null)
        {
            nativeRows.Add(JsonSerializer.SerializeToElement(new { id = "unrelated-native-row", clientUserMessageId = unrelatedClient,
                input = new[] { new { type = "text", text = "Another queued message" } } }));
        }
        native.ExtraSend = (stream, frame) =>
        {
            switch (frame.GetProperty("method").GetString())
            {
                case "thread/turns/list": stream.Reply(frame, new { data = new[] { new { id = "turn", status = phase == "idle" ? "completed" : "inProgress" } } }); break;
                case "thread/items/list": stream.Reply(frame, new { data = Array.Empty<object>() }); break;
                case "thread/queue/list": stream.Reply(frame, new { data = nativeRows, nextCursor = (string?)null }); break;
                case "thread/queue/add":
                {
                    additions++;
                    var parameters = frame.GetProperty("params");
                    Assert.Equal("fixture", parameters.GetProperty("threadId").GetString());
                    Assert.Equal(restorationOperation, parameters.GetProperty("clientUserMessageId").GetString());
                    Assert.True(JsonNode.DeepEquals(original["input"], JsonNode.Parse(parameters.GetProperty("input").GetRawText())));
                    Assert.True(JsonNode.DeepEquals(original["responsesapiClientMetadata"], JsonNode.Parse(parameters.GetProperty("responsesapiClientMetadata").GetRawText())));
                    Assert.Equal(4, parameters.EnumerateObject().Count());
                    var restored = JsonSerializer.SerializeToElement(new { id = "restored-native-row", clientUserMessageId = restorationOperation, input = parameters.GetProperty("input") });
                    if (!loseReply) nativeRows.Add(restored);
                    stream.Reply(frame, new { queuedSubmission = loseReply ? JsonSerializer.SerializeToElement(new { id = "unknown-row" }) : restored });
                    break;
                }
                default: throw new InvalidOperationException("Unexpected native operation: " + frame.GetProperty("method").GetString());
            }
        };
        const string route = "/v1/threads/fixture/queue";
        if (unrelatedClient is not null) native.Clock.Now = native.Clock.Now.AddMinutes(2);
        var before = (await client.GetFromJsonAsync<QueuePage>(route, ApiJson.Wire, ct))!;
        if (unrelatedClient is not null)
        {
            var unrelated = Assert.Single(before.Items);
            Assert.Equal("unrelated-native-row", unrelated.Id);
            Assert.Equal(originalUuid, unrelated.Message.OperationId);
        }
        var saved = Assert.Single(before.LegacyItems.EnumerateArray());
        Assert.Equal("claimed-" + claimOperation, saved.GetProperty("id").GetString());
        Assert.Equal(identityMode is null ? originalClient : originalUuid, saved.GetProperty("message").GetProperty("operationId").GetString());
        Assert.Equal(0, additions);
        Assert.False(saved.GetProperty("canSendNow").GetBoolean());
        var action = new QueueMutationRequest(restorationOperation, "migrate", before.Revision, saved.GetProperty("id").GetString());
        using var moved = await client.PostAsJsonAsync(route, action, ApiJson.Wire, ct);
        var expected = desktopContext ? HttpStatusCode.Conflict : !canWake ? HttpStatusCode.UnprocessableEntity : loseReply ? HttpStatusCode.GatewayTimeout : HttpStatusCode.OK;
        Assert.Equal(expected, moved.StatusCode);
        Assert.Equal(!desktopContext, saved.TryGetProperty("canRestoreToSharedQueue", out var repair) && repair.GetBoolean());
        using var replay = await client.PostAsJsonAsync(route, action, ApiJson.Wire, ct);
        Assert.Equal(expected, replay.StatusCode);
        var after = (await client.GetFromJsonAsync<QueuePage>(route, ApiJson.Wire, ct))!;
        Assert.Equal(desktopContext || !canWake ? 0 : 1, additions);
        Assert.Equal(phase == "idle" && canWake ? 1 : 0, wakes);
        if (expected == HttpStatusCode.OK)
        {
            Assert.Equal(unrelatedClient is null ? 1 : 2, after.Items.Length);
            Assert.Equal(restorationOperation, Assert.Single(after.Items, item => item.Id == "restored-native-row").Message.OperationId);
            Assert.Empty(after.LegacyItems.EnumerateArray());
            var inspectedClients = new List<string>();
            var result = await uploads.ReconcileConfirmedPinsAsync((_, _, clientId) =>
            {
                inspectedClients.Add(clientId);
                return Task.FromResult(clientId == restorationOperation ? AttachmentDeliveryEvidence.Queued : AttachmentDeliveryEvidence.Absent);
            });
            Assert.Equal(restorationOperation, Assert.Single(inspectedClients));
            Assert.Equal(0, result.Released);
            if (uploadScope != authority.Scope)
                await Assert.ThrowsAsync<ApiFault>(() => uploads.ResolveAsync(authority.Scope, [file.Id]));
        }
        else
        {
            Assert.Empty(after.Items);
            Assert.Equal(loseReply ? "uncertain" : "queued", Assert.Single(after.LegacyItems.EnumerateArray()).GetProperty("state").GetString());
        }
    }

    private sealed class PreparedQueueInput(Func<JsonArray, JsonArray> prepare) : INativeQueueInputPreparer
    {
        public Task<JsonArray> PrepareAsync(JsonArray input, CancellationToken ct) => Task.FromResult(prepare(input));
    }

    [Theory(Timeout = 60000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeparateDesktopSizesPreparedImageBeforeAppendAndReconcilesItsExactBytes(bool overflow)
    {
        var ct = TestContext.Current.CancellationToken;
        var disconnected = new FixtureDesktopFactory { Create = () => throw new IOException("No legacy Desktop pipe.") };
        await using var desktop = new DesktopSubscriptions(new DesktopIpcClient(disconnected, TimeProvider.System), TimeProvider.System);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop));
        native.Thread = JsonSerializer.SerializeToElement(new { id = "fixture", status = new { type = "notLoaded" } });
        var app = new SeparateDesktop();
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop, app);
        await using var ipc = new DesktopIpcClient(disconnected, TimeProvider.System);
        var owner = new NativeMessageOwner(reads, new DesktopOwnerCommands(ipc));
        await using var catalog = new NativeComposerCatalog(native.Context, native.Clock);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        await using var messages = new NativeMessages(native.Context, native.Observations, catalog, sessions, owner, time: native.Clock);
        var retention = new NativeHistoryAttachments(native.Context, new(Path.GetTempPath()), new ObservedAttachments(), new DeviceAuthorization(new MemoryDocuments(), native.Clock), native.Clock);
        var pending = new FixedPending(JsonSerializer.SerializeToElement(Array.Empty<object>()));

        const string smallImage = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNgYGAAAAAEAAH2FzhVAAAAAElFTkSuQmCC";
        var preparedUrl = overflow ? QueueEditBudgetImage(2, 0x63ce3d9f) : "data:image/png;base64," + smallImage;
        var priorInput = JsonSerializer.SerializeToElement<object[]>([
            new { type = "text", text = new string('a', 3000), text_elements = Array.Empty<object>() },
            new { type = "image", url = QueueEditBudgetImage(1, 0x544e345d), detail = (string?)null }]);
        var prior = new { id = "native-neighbor", clientUserMessageId = "neighbor", input = priorInput, responsesapiClientMetadata = (object?)null };
        var rows = new[] { prior }.ToList();
        const string text = "Queue this image";
        var operation = Guid.NewGuid().ToString();
        var expectedImage = JsonSerializer.SerializeToElement(new { type = "image", url = preparedUrl, detail = (string?)null });
        var expectedBytes = NativeJson.Serialize(new
        {
            data = new[] { prior, new { id = Guid.Empty.ToString(), clientUserMessageId = operation,
                input = JsonSerializer.SerializeToElement<object[]>([new { type = "text", text, text_elements = Array.Empty<object>() }, expectedImage]),
                responsesapiClientMetadata = (object?)null } },
            nextCursor = (string?)null
        }).Length;
        Assert.Equal(overflow, expectedBytes > NativeQueueProjection.ContextBytes);

        var preparations = 0;
        string? preparedPath = null;
        var preparer = new PreparedQueueInput(input =>
        {
            preparations++;
            Assert.Equal("localImage", (string?)input[1]?["type"]);
            preparedPath = (string?)input[1]?["path"];
            return new JsonArray(input[0]!.DeepClone(), JsonNode.Parse(expectedImage.GetRawText()));
        });
        await using var queue = new NativeQueues(native.Context, native.Observations, catalog, sessions, messages, retention, owner, pending,
            time: native.Clock, inputPreparer: preparer);

        var nativeAdds = 0;
        JsonElement lastInput = default;
        native.ExtraSend = (stream, frame) =>
        {
            var method = frame.GetProperty("method").GetString();
            switch (method)
            {
                case "model/list": stream.Reply(frame, new { data = Array.Empty<object>() }); break;
                case "plugin/installed": stream.Reply(frame, new { marketplaces = Array.Empty<object>() }); break;
                case "thread/turns/list": stream.Reply(frame, new { data = new[] { new { id = "turn", status = "inProgress" } } }); break;
                case "thread/items/list": stream.Reply(frame, new { data = Array.Empty<object>() }); break;
                case "thread/queue/list": stream.Reply(frame, new { data = rows, nextCursor = (string?)null }); break;
                case "thread/queue/add":
                    nativeAdds++;
                    var parameters = frame.GetProperty("params");
                    Assert.Equal(operation, parameters.GetProperty("clientUserMessageId").GetString());
                    lastInput = parameters.GetProperty("input").Clone();
                    var normalized = JsonSerializer.SerializeToElement<object[]>([lastInput[0], expectedImage]);
                    rows.Add(new { id = "native-accepted", clientUserMessageId = operation, input = normalized, responsesapiClientMetadata = (object?)null });
                    // Lost acknowledgement, with only the exact normalized row available for readback.
                    stream.Reply(frame, new { queuedSubmission = new { id = "bad-acknowledgement" } });
                    break;
                default: throw new InvalidOperationException("Unexpected native operation: " + method);
            }
        };
        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, messages: messages, queues: queue);
        await using var http = new ServerFixture { OverrideSource = source };
        http.UseRealHttp();
        var (phone, session) = await http.Phone();
        using var client = phone;
        var epoch = await native.Context.IdentityAsync(ct);
        var scope = http.Services.GetRequiredService<CommandAdmission>().CapturePairedDevice(epoch, session.DeviceId).Scope;
        var uploads = http.Services.GetRequiredService<AttachmentStore>();
        var file = await AttachmentStoreFixture.UploadAsync(uploads, scope, "image.png", "image/png", Convert.FromBase64String(smallImage), ct);
        var expectedPath = Assert.Single(await uploads.ResolveAsync(scope, [file.Id])).Path;
        const string route = "/v1/threads/fixture/queue";
        var before = (await client.GetFromJsonAsync<QueuePage>(route, ApiJson.Wire, ct))!;
        var request = new MessageRequest(operation, text, null, null, [], [file.Id], Delivery: "queue");
        using var reply = await client.PostAsJsonAsync("/v1/threads/fixture/messages", request, ApiJson.Wire, ct);
        if (overflow)
        {
            Assert.Equal(HttpStatusCode.Conflict, reply.StatusCode);
            Assert.Equal("queue_full", (await reply.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!.Error);
            var after = (await client.GetFromJsonAsync<QueuePage>(route, ApiJson.Wire, ct))!;
            Assert.Equal(before.Revision, after.Revision);
            Assert.Equal("native-neighbor", Assert.Single(after.Items).Id);
            Assert.Equal(0, nativeAdds);
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
            Assert.Equal(CommandState.Accepted, (await reply.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!.Status);
            Assert.Equal(1, nativeAdds);
            Assert.True(JsonElement.DeepEquals(expectedImage, lastInput[1]));
            Assert.Contains(expectedPath, lastInput[0].GetProperty("text").GetString()!);
        }
        using var replay = await client.PostAsJsonAsync("/v1/threads/fixture/messages", request, ApiJson.Wire, ct);
        Assert.Equal(reply.StatusCode, replay.StatusCode);
        Assert.Equal(overflow ? 0 : 1, nativeAdds);
        Assert.Equal(1, preparations);
        Assert.Equal(expectedPath, preparedPath);
    }

    [Fact(Timeout = 60000)]
    public async Task SeparateDesktopRejectsQueueEditThatWouldExceedNativeByteBudget()
    {
        var ct = TestContext.Current.CancellationToken;
        var disconnected = new FixtureDesktopFactory { Create = () => throw new IOException("No legacy Desktop pipe.") };
        await using var desktop = new DesktopSubscriptions(new DesktopIpcClient(disconnected, TimeProvider.System), TimeProvider.System);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop));
        native.Thread = JsonSerializer.SerializeToElement(new { id = "fixture", status = new { type = "notLoaded" } });
        var app = new SeparateDesktop();
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop, app);
        await using var ipc = new DesktopIpcClient(disconnected, TimeProvider.System);
        var owner = new NativeMessageOwner(reads, new DesktopOwnerCommands(ipc));
        await using var catalog = new NativeComposerCatalog(native.Context, native.Clock);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        await using var messages = new NativeMessages(native.Context, native.Observations, catalog, sessions, owner, time: native.Clock);
        var retention = new NativeHistoryAttachments(native.Context, new(Path.GetTempPath()), new ObservedAttachments(), new DeviceAuthorization(new MemoryDocuments(), native.Clock), native.Clock);
        var pending = new FixedPending(JsonSerializer.SerializeToElement(Array.Empty<object>()));
        await using var queue = new NativeQueues(native.Context, native.Observations, catalog, sessions, messages, retention, owner, pending, time: native.Clock);

        const string editedId = "native-first", neighborId = "native-neighbor";
        const string editedClientId = "client-first", neighborClientId = "client-neighbor";
        const string originalText = "Original image request", fittingText = "A fitting edit to the original image request";
        var overflowingText = new string('x', 3500);
        var firstImage = new { type = "image", url = QueueEditBudgetImage(1, 0x544e345d), detail = (string?)null };
        var otherImage = new { type = "image", url = QueueEditBudgetImage(2, 0x63ce3d9f), detail = (string?)null };
        var editedInput = Input(originalText, firstImage);
        var neighbor = new { id = neighborId, clientUserMessageId = neighborClientId,
            input = Input("Unchanged image request", otherImage), responsesapiClientMetadata = (object?)null };
        object EditedRow(JsonElement input) => new { id = editedId, clientUserMessageId = editedClientId, input, responsesapiClientMetadata = (object?)null };
        object Snapshot(JsonElement input) => new { data = new[] { EditedRow(input), neighbor }, nextCursor = (string?)null };
        Assert.InRange(NativeJson.Serialize(Snapshot(editedInput)).Length, NativeQueueProjection.ContextBytes - 4096, NativeQueueProjection.ContextBytes);
        Assert.True(NativeJson.Serialize(Snapshot(Input(fittingText, firstImage))).Length <= NativeQueueProjection.ContextBytes);
        Assert.InRange(NativeJson.Serialize(Snapshot(Input(overflowingText, firstImage))).Length,
            NativeQueueProjection.ContextBytes + 1, NativeRpc.MaximumFrameBytes - 1024);

        var updateTexts = new List<string>();
        native.ExtraSend = (stream, frame) =>
        {
            var method = frame.GetProperty("method").GetString();
            switch (method)
            {
                case "thread/turns/list": stream.Reply(frame, new { data = new[] { new { id = "turn", status = "inProgress" } } }); break;
                case "thread/items/list": stream.Reply(frame, new { data = Array.Empty<object>() }); break;
                case "thread/queue/list": stream.Reply(frame, Snapshot(editedInput)); break;
                case "thread/queue/update":
                {
                    var parameters = frame.GetProperty("params");
                    Assert.Equal("fixture", parameters.GetProperty("threadId").GetString());
                    Assert.Equal(editedId, parameters.GetProperty("queuedSubmissionId").GetString());
                    var updated = parameters.GetProperty("input");
                    Assert.Equal(2, updated.GetArrayLength());
                    Assert.True(JsonElement.DeepEquals(editedInput[1], updated[1]), "The native image input must stay unchanged.");
                    editedInput = updated.Clone();
                    updateTexts.Add(editedInput[0].GetProperty("text").GetString()!);
                    stream.Reply(frame, new { queuedSubmission = EditedRow(editedInput) });
                    break;
                }
                default: throw new InvalidOperationException("Unexpected native operation: " + method);
            }
        };

        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, messages: messages, queues: queue);
        await using var http = new ServerFixture { OverrideSource = source };
        http.UseRealHttp();
        var (phone, _) = await http.Phone();
        using var client = phone;
        const string route = "/v1/threads/fixture/queue";
        var before = (await client.GetFromJsonAsync<QueuePage>(route, ApiJson.Wire, ct))!;
        AssertRows(before, originalText);
        Assert.True(before.Items[0].Editable);
        var fitting = new QueueMutationRequest(Guid.NewGuid().ToString(), "edit", before.Revision, editedId, Text: fittingText);
        using var accepted = await client.PostAsJsonAsync(route, fitting, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var fitted = (await accepted.Content.ReadFromJsonAsync<QueuePage>(ApiJson.Wire, ct))!;
        Assert.NotEqual(before.Revision, fitted.Revision);
        AssertRows(fitted, fittingText);
        Assert.Equal(new[] { fittingText }, updateTexts);

        var overflow = new QueueMutationRequest(Guid.NewGuid().ToString(), "edit", fitted.Revision, editedId, Text: overflowingText);
        using var refused = await client.PostAsJsonAsync(route, overflow, ApiJson.Wire, ct);
        using var readback = await client.GetAsync(route, ct);
        Assert.Multiple(
            () => Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode),
            () => Assert.Single(updateTexts),
            () => Assert.Equal(HttpStatusCode.OK, readback.StatusCode));
        Assert.Equal("queue_full", (await refused.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!.Error);
        var after = (await readback.Content.ReadFromJsonAsync<QueuePage>(ApiJson.Wire, ct))!;
        Assert.Equal(fitted.Revision, after.Revision);
        AssertRows(after, fittingText);

        static JsonElement Input(string text, object image) => JsonSerializer.SerializeToElement(new[]
        {
            (object)new { type = "text", text, text_elements = Array.Empty<object>() }, image
        });

        static void AssertRows(QueuePage page, string text)
        {
            Assert.False(page.Truncated);
            Assert.Equal(new[] { editedId, neighborId }, page.Items.Select(row => row.Id));
            Assert.Equal(new[] { editedClientId, neighborClientId }, page.Items.Select(row => row.Message.OperationId));
            Assert.Equal(new[] { text, "Unchanged image request" }, page.Items.Select(row => row.Message.Text));
            Assert.All(page.Items, row => Assert.Equal("image", Assert.Single(row.PreviewAttachments!).Kind));
        }
    }

    [Theory(Timeout = 90000)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OversizedDesktopQueueReturnsReadOnlyPreviewsUntilNormalSnapshotFits(bool aboveFrameBudget, bool changedOrder)
    {
        var ct = TestContext.Current.CancellationToken;
        var disconnected = new FixtureDesktopFactory { Create = () => throw new IOException("No legacy Desktop pipe.") };
        await using var desktop = new DesktopSubscriptions(new DesktopIpcClient(disconnected, TimeProvider.System), TimeProvider.System);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop));
        native.Thread = JsonSerializer.SerializeToElement(new { id = "fixture", status = new { type = "notLoaded" } });
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop, new SeparateDesktop());
        await using var ipc = new DesktopIpcClient(disconnected, TimeProvider.System);
        var owner = new NativeMessageOwner(reads, new DesktopOwnerCommands(ipc));
        await using var catalog = new NativeComposerCatalog(native.Context, native.Clock);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        await using var messages = new NativeMessages(native.Context, native.Observations, catalog, sessions, owner, time: native.Clock);
        var retention = new NativeHistoryAttachments(native.Context, new(Path.GetTempPath()), new ObservedAttachments(), new DeviceAuthorization(new MemoryDocuments(), native.Clock), native.Clock);
        var pending = new FixedPending(JsonSerializer.SerializeToElement(Array.Empty<object>()));
        await using var queue = new NativeQueues(native.Context, native.Observations, catalog, sessions, messages, retention, owner, pending, time: native.Clock);

        var image = new { type = "image", url = QueueEditBudgetImage(1, 0x544e345d), detail = (string?)null };
        var count = aboveFrameBudget ? 3 : 2;
        var rows = Enumerable.Range(0, count).Select(index => new
        {
            id = $"native-{index}", clientUserMessageId = $"client-{index}",
            input = new[] { (object)new { type = "text", text = new string('x', 2400) }, image }, responsesapiClientMetadata = (object?)null
        }).ToArray();
        var snapshotBytes = NativeJson.Serialize(new { data = rows, nextCursor = (string?)null }).Length;
        Assert.True(snapshotBytes > NativeQueueProjection.ContextBytes);
        Assert.Equal(aboveFrameBudget, snapshotBytes > NativeRpc.MaximumFrameBytes);
        var remaining = count;
        var previewOffsets = new List<int>();
        native.ExtraSend = (stream, frame) =>
        {
            switch (frame.GetProperty("method").GetString())
            {
                case "thread/turns/list": stream.Reply(frame, new { data = new[] { new { id = "turn", status = "inProgress" } } }); break;
                case "thread/queue/list":
                    var parameters = frame.GetProperty("params");
                    var limit = parameters.GetProperty("limit").GetInt32();
                    var offset = parameters.TryGetProperty("cursor", out var cursor) && cursor.ValueKind == JsonValueKind.String
                        ? int.Parse(cursor.GetString()!, System.Globalization.CultureInfo.InvariantCulture) : 0;
                    if (limit == 1) previewOffsets.Add(offset);
                    var start = changedOrder && limit == 1 && offset == 1 ? 0 : offset;
                    stream.Reply(frame, new { data = rows.Take(remaining).Skip(start).Take(limit), nextCursor = offset + limit < remaining
                        ? (offset + limit).ToString(System.Globalization.CultureInfo.InvariantCulture) : null });
                    break;
                default: throw new InvalidOperationException("Unexpected native operation: " + frame.GetProperty("method").GetString());
            }
        };

        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, messages: messages, queues: queue);
        await using var http = new ServerFixture { OverrideSource = source };
        http.UseRealHttp();
        var (phone, session) = await http.Phone();
        using var client = phone;
        const string route = "/v1/threads/fixture/queue";
        var epoch = await native.Context.IdentityAsync(ct);
        var authority = http.Services.GetRequiredService<CommandAdmission>().CapturePairedDevice(epoch, session.DeviceId);
        var claims = http.Services.GetRequiredService<QueueClaims>();
        var claimOperation = Guid.NewGuid().ToString();
        var claimedInput = JsonSerializer.SerializeToElement(new
        {
            rows[0].id, rows[0].clientUserMessageId,
            input = new[] { new { type = "text", text = "Saved original" } }
        });
        await Assert.ThrowsAsync<ApiFault>(() => claims.ExecuteAsync(authority.Scope, "fixture", claimOperation, async hooks =>
        {
            await hooks.ReserveAsync(claimedInput);
            await hooks.ClaimedAsync();
            throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost acknowledgement.");
        }, sourceEpoch: epoch, ct: ct));
        var generation = native.Rpc.CaptureState().Generation;
        using var response = await client.GetAsync(route, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadFromJsonAsync<JsonElement>(ApiJson.Wire, ct);
        var preview = raw.Deserialize<QueuePage>(ApiJson.Wire)!;
        Assert.Equal(generation, native.Rpc.CaptureState().Generation);
        Assert.True(preview.Truncated);
        var expectedOffsets = Enumerable.Range(0, changedOrder ? 2 : count).ToArray();
        Assert.Equal(expectedOffsets, previewOffsets);
        Assert.Equal(rows.Take(changedOrder ? 1 : count).Select(row => row.id), preview.Items.Select(row => row.Id));
        Assert.Empty(raw.GetProperty("reconciledOperations").EnumerateArray());
        var saved = Assert.Single(raw.GetProperty("legacyItems").EnumerateArray());
        Assert.Equal("claimed-" + claimOperation, saved.GetProperty("id").GetString());
        Assert.Equal("uncertain", saved.GetProperty("state").GetString());
        Assert.False(saved.GetProperty("canMutate").GetBoolean());
        Assert.False(saved.GetProperty("canSendNow").GetBoolean());
        Assert.All(preview.Items, row =>
        {
            Assert.False(row.CanMutate);
            Assert.False(row.Editable);
            Assert.False(row.CanSendNow);
            Assert.Equal("image", Assert.Single(row.PreviewAttachments!).Kind);
        });

        var mutation = new QueueMutationRequest(Guid.NewGuid().ToString(), "remove", preview.Revision, rows[0].id);
        using var refused = await client.PostAsJsonAsync(route, mutation, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("queue_conflict", (await refused.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!.Error);
        var visible = JsonSerializer.SerializeToElement(new { id = rows[0].id, clientUserMessageId = rows[0].clientUserMessageId });
        Assert.Equal(QueueEvidence.Unknown, await queue.InspectAsync("fixture", [visible], epoch, () => Task.CompletedTask, ct));

        remaining = 1;
        using var conditionalRead = new HttpRequestMessage(HttpMethod.Get, route);
        conditionalRead.Headers.IfNoneMatch.Add(response.Headers.ETag!);
        using var current = await client.SendAsync(conditionalRead, ct);
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        var recovered = (await current.Content.ReadFromJsonAsync<QueuePage>(ApiJson.Wire, ct))!;
        Assert.False(recovered.Truncated);
        Assert.NotEqual(preview.Revision, recovered.Revision);
        Assert.Equal(rows[0].id, Assert.Single(recovered.Items).Id);
        Assert.NotEqual(false, recovered.Items[0].CanMutate);
        using var stale = await client.PostAsJsonAsync(route, mutation with { OperationId = Guid.NewGuid().ToString() }, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("queue_conflict", (await stale.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!.Error);
        Assert.Equal(expectedOffsets, previewOffsets);
    }

    private static string QueueEditBudgetImage(byte marker, uint paddingChecksum)
    {
        // Pad a valid 1×1 PNG with a private ancillary chunk so the native wire
        // fixture is near the byte limit without depending on image compression.
        var small = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNgYGAAAAAEAAH2FzhVAAAAAElFTkSuQmCC");
        const int paddingBytes = 4_717_568;
        const int chunkOverhead = 12;
        var end = small.Length - chunkOverhead;
        var image = new byte[small.Length + paddingBytes + chunkOverhead];
        small.AsSpan(0, end).CopyTo(image);
        BinaryPrimitives.WriteInt32BigEndian(image.AsSpan(end), paddingBytes);
        "paDd"u8.CopyTo(image.AsSpan(end + 4));
        image[end + 8] = marker;
        BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(end + 8 + paddingBytes), paddingChecksum);
        small.AsSpan(end).CopyTo(image.AsSpan(end + paddingBytes + chunkOverhead));
        return "data:image/png;base64," + Convert.ToBase64String(image);
    }

    [Fact(Timeout = 30000)]
    public async Task SeparateDesktopQueueKeepsNativePriorityActionsAndRefusesPendingOnlyActions()
    {
        var ct = TestContext.Current.CancellationToken;
        var disconnected = new FixtureDesktopFactory { Create = () => throw new IOException("No legacy Desktop pipe.") };
        await using var desktop = new DesktopSubscriptions(new DesktopIpcClient(disconnected, TimeProvider.System), TimeProvider.System);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop));
        native.Thread = JsonSerializer.SerializeToElement(new { id = "fixture", status = new { type = "notLoaded" } });
        var app = new SeparateDesktop();
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop, app);
        await using var ipc = new DesktopIpcClient(disconnected, TimeProvider.System);
        var owner = new NativeMessageOwner(reads, new DesktopOwnerCommands(ipc));
        var catalog = new NativeComposerCatalog(native.Context, native.Clock);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        await using var messages = new NativeMessages(native.Context, native.Observations, catalog, sessions, owner, time: native.Clock);
        var retention = new NativeHistoryAttachments(native.Context, new(Path.GetTempPath()), new ObservedAttachments(), new DeviceAuthorization(new MemoryDocuments(), native.Clock), native.Clock);
        var pending = new FixedPending(JsonSerializer.SerializeToElement(new[]
        {
            new { id = "desktop-pending", text = "Pending exclusively in Desktop", context = new { prompt = "Pending exclusively in Desktop" } }
        }));
        await using var queue = new NativeQueues(native.Context, native.Observations, catalog, sessions, messages, retention, owner, pending, time: native.Clock);
        const string richId = "native-first", originalText = "Review these attachments Ω", editedText = "Review the unchanged attachments Ω";
        const string documentPath = "/synthetic/queue/notes.txt";
        object[] attachments =
        [
            new { type = "localImage", path = "/synthetic/queue/diagram.png" },
            new { type = "text", text = "Attached file: notes.txt\n" + documentPath, text_elements = Array.Empty<object>() },
            new { type = "mention", name = "notes.txt", path = documentPath }
        ];
        static object TextInput(string text) => new { type = "text", text, text_elements = Array.Empty<object>() };
        string[] order = ["native-first", "native-second", "native-third"];
        var inputs = order.ToDictionary(id => id, id => JsonSerializer.SerializeToElement(new[] { TextInput(id) }));
        inputs[richId] = JsonSerializer.SerializeToElement<object[]>([TextInput(originalText), .. attachments]);
        var reorders = 0;
        var updates = 0;
        var deletes = 0;
        native.ExtraSend = (stream, frame) =>
        {
            switch (frame.GetProperty("method").GetString())
            {
                case "thread/turns/list":
                    stream.Reply(frame, new { data = new[] { new { id = "turn", status = "inProgress" } } });
                    break;
                case "thread/items/list":
                    stream.Reply(frame, new { data = Array.Empty<object>() });
                    break;
                case "thread/queue/list":
                    stream.Reply(frame, new
                    {
                        data = order.Select(id => new
                        {
                            id,
                            clientUserMessageId = "original-" + id,
                            input = inputs[id]
                        }),
                        nextCursor = (string?)null
                    });
                    break;
                case "thread/queue/reorder":
                    var parameters = frame.GetProperty("params");
                    Assert.Equal("fixture", parameters.GetProperty("threadId").GetString());
                    order = parameters.GetProperty("queuedSubmissionIds").EnumerateArray().Select(row => row.GetString()!).ToArray();
                    Assert.Equal(new[] { "native-third", "native-first", "native-second" }, order);
                    reorders++;
                    stream.Reply(frame, new { });
                    break;
                case "thread/queue/update":
                {
                    var update = frame.GetProperty("params");
                    Assert.Equal("fixture", update.GetProperty("threadId").GetString());
                    Assert.Equal(richId, update.GetProperty("queuedSubmissionId").GetString());
                    Assert.Equal(3, update.EnumerateObject().Count());
                    inputs[richId] = update.GetProperty("input").Clone();
                    updates++;
                    stream.Reply(frame, new { queuedSubmission = new { id = richId, clientUserMessageId = "original-" + richId, input = inputs[richId] } });
                    break;
                }
                case "thread/queue/delete":
                {
                    var delete = frame.GetProperty("params");
                    Assert.Equal("fixture", delete.GetProperty("threadId").GetString());
                    Assert.Equal(richId, delete.GetProperty("queuedSubmissionId").GetString());
                    Assert.Equal(2, delete.EnumerateObject().Count());
                    var deleted = inputs.Remove(richId);
                    order = order.Where(id => id != richId).ToArray();
                    deletes++;
                    stream.Reply(frame, new { deleted });
                    break;
                }
                default:
                    throw new InvalidOperationException("Unexpected native operation: " + frame.GetProperty("method").GetString());
            }
        };

        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, messages: messages, queues: queue);
        await using var http = new ServerFixture { OverrideSource = source };
        http.UseRealHttp();
        var (phone, _) = await http.Phone();
        using var client = phone;
        const string route = "/v1/threads/fixture/queue";
        var before = (await client.GetFromJsonAsync<QueuePage>(route, ApiJson.Wire, ct))!;
        Assert.Equal(new[] { "native-first", "native-second", "native-third", "desktop-pending" }, before.Items.Select(row => row.Id));
        Assert.All(before.Items.Take(3), row => { Assert.NotEqual(false, row.CanMutate); Assert.False(row.CanSendNow); });
        Assert.False(before.Items[3].CanMutate);

        var move = new QueueMutationRequest(Guid.NewGuid().ToString(), "move", before.Revision, "native-third", Index: 0);
        using var promoted = await client.PostAsJsonAsync(route, move, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.OK, promoted.StatusCode);
        var after = (await promoted.Content.ReadFromJsonAsync<QueuePage>(ApiJson.Wire, ct))!;
        Assert.NotEqual(before.Revision, after.Revision);
        Assert.Equal(new[] { "native-third", "native-first", "native-second", "desktop-pending" }, after.Items.Select(row => row.Id));
        Assert.Equal("original-native-third", after.Items[0].Message.OperationId);
        using var replay = await client.PostAsJsonAsync(route, move, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using var stale = await client.PostAsJsonAsync(route, move with { OperationId = Guid.NewGuid().ToString() }, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var pendingMove = await client.PostAsJsonAsync(route,
            new QueueMutationRequest(Guid.NewGuid().ToString(), "move", after.Revision, "desktop-pending", Index: 0), ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, pendingMove.StatusCode);
        using var immediate = await client.PostAsJsonAsync(route,
            new QueueMutationRequest(Guid.NewGuid().ToString(), "send_now", after.Revision, "native-first"), ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, immediate.StatusCode);
        Assert.Equal(1, reorders);

        var original = Assert.Single(after.Items, item => item.Id == richId);
        Assert.True(original.Editable);
        Assert.Equal(originalText, original.Message.Text);
        Assert.Equal(new[] { new QueuePreviewAttachment("diagram.png", "image"), new QueuePreviewAttachment("notes.txt", "file") }, original.PreviewAttachments);

        var edit = new QueueMutationRequest(Guid.NewGuid().ToString(), "edit", after.Revision, richId, Text: editedText);
        await ExpectConflict(edit with { OperationId = Guid.NewGuid().ToString(), ExpectedRevision = before.Revision }, "queue_conflict");
        Assert.Equal(0, updates);
        using var editResponse = await client.PostAsJsonAsync(route, edit, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.OK, editResponse.StatusCode);
        var edited = (await editResponse.Content.ReadFromJsonAsync<QueuePage>(ApiJson.Wire, ct))!;
        var editedRow = Assert.Single(edited.Items, item => item.Id == richId);
        Assert.Equal(original.Message.OperationId, editedRow.Message.OperationId);
        Assert.Equal(editedText, editedRow.Message.Text);
        Assert.Equal(original.PreviewAttachments, editedRow.PreviewAttachments);
        Assert.Equal(after.Items.Select(item => item.Id), edited.Items.Select(item => item.Id));
        Assert.NotEqual(after.Revision, edited.Revision);
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement<object[]>([TextInput(editedText), .. attachments]), inputs[richId]));
        AssertUnchangedNeighbors(after, edited);
        using var editReplay = await client.PostAsJsonAsync(route, edit, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.OK, editReplay.StatusCode);
        Assert.Equal(1, updates);

        var remove = new QueueMutationRequest(Guid.NewGuid().ToString(), "remove", edited.Revision, richId);
        await ExpectConflict(remove with { OperationId = Guid.NewGuid().ToString(), ExpectedRevision = after.Revision }, "queue_conflict");
        Assert.Equal(0, deletes);
        using var removeResponse = await client.PostAsJsonAsync(route, remove, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.OK, removeResponse.StatusCode);
        var removed = (await removeResponse.Content.ReadFromJsonAsync<QueuePage>(ApiJson.Wire, ct))!;
        Assert.Equal(new[] { "native-third", "native-second", "desktop-pending" }, removed.Items.Select(item => item.Id));
        Assert.NotEqual(edited.Revision, removed.Revision);
        AssertUnchangedNeighbors(edited, removed);
        using var removeReplay = await client.PostAsJsonAsync(route, remove, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.OK, removeReplay.StatusCode);

        // Desktop can consume a row between observations while its base turn stays under Desktop ownership.
        order = ["native-third"];
        var consumed = (await client.GetFromJsonAsync<QueuePage>(route, ApiJson.Wire, ct))!;
        Assert.Equal(new[] { "native-third", "desktop-pending" }, consumed.Items.Select(item => item.Id));
        await ExpectConflict(edit with { OperationId = Guid.NewGuid().ToString(), ExpectedRevision = consumed.Revision, ItemId = "native-second" }, "queue_item_unavailable");
        await ExpectConflict(remove with { OperationId = Guid.NewGuid().ToString(), ExpectedRevision = consumed.Revision, ItemId = "native-second" }, "queue_item_unavailable");
        Assert.Equal(1, updates);
        Assert.Equal(1, deletes);
        Assert.Empty(disconnected.Connections);

        async Task ExpectConflict(QueueMutationRequest request, string code)
        {
            using var response = await client.PostAsJsonAsync(route, request, ApiJson.Wire, ct);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(code, (await response.Content.ReadFromJsonAsync<ApiError>(cancellationToken: ct))!.Error);
        }

        static void AssertUnchangedNeighbors(QueuePage previous, QueuePage current)
        {
            Assert.Equal(JsonSerializer.Serialize(previous.Items.Where(item => item.Id != richId), ApiJson.Wire),
                JsonSerializer.Serialize(current.Items.Where(item => item.Id != richId), ApiJson.Wire));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LegacyDesktopPendingRowsExplicitlyDisableReordering(bool clipped)
    {
        const string threadId = "fixture";
        var text = clipped ? new string('x', 4097) : "Short preview";
        var source = JsonSerializer.SerializeToElement(new
        {
            data = new[]
            {
                new { id = "native-first", clientUserMessageId = "client-first", input = new[] { new { type = "text", text } } },
                new { id = "native-second", clientUserMessageId = "client-second", input = new[] { new { type = "text", text = "Second" } } }
            },
            nextCursor = (string?)null
        });
        var pending = JsonSerializer.SerializeToElement(new[]
        {
            new { id = "desktop-pending", text = "Desktop pending", context = new { prompt = "Desktop pending" } }
        });

        var nativeOnly = DesktopQueueProjection.Project(threadId, source,
            JsonSerializer.SerializeToElement(Array.Empty<object>()), canSend: true, canMutateLegacy: true);
        Assert.Equal(clipped, nativeOnly.Truncated);
        Assert.Equal(clipped ? true : (bool?)null, nativeOnly.OrderComplete);

        var page = DesktopQueueProjection.Project(threadId, source, pending, canSend: true, canMutateLegacy: true);
        Assert.Equal(new[] { "native-first", "native-second", "desktop-pending" }, page.Items.Select(row => row.Id));
        Assert.Equal(clipped, page.Truncated);
        Assert.False(page.OrderComplete);
    }

    [Theory(Timeout = 30000)]
    [InlineData("mixed-budget")]
    [InlineData("native-clipped")]
    [InlineData("native-incomplete")]
    public async Task SharedDesktopQueueSeparatesClippedPreviewsFromIncompleteOrder(string scenario)
    {
        const string threadId = "fixture", route = "/v1/threads/fixture/queue";
        const int responseBudget = 64 * 1024;
        var ct = TestContext.Current.CancellationToken;
        var disconnected = new FixtureDesktopFactory { Create = () => throw new IOException("No legacy Desktop pipe.") };
        await using var desktop = new DesktopSubscriptions(new DesktopIpcClient(disconnected, TimeProvider.System), TimeProvider.System);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop));
        native.Thread = JsonSerializer.SerializeToElement(new { id = threadId, status = new { type = "notLoaded" } });
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop, new SeparateDesktop());
        await using var ipc = new DesktopIpcClient(disconnected, TimeProvider.System);
        var owner = new NativeMessageOwner(reads, new DesktopOwnerCommands(ipc));
        await using var catalog = new NativeComposerCatalog(native.Context, native.Clock);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        await using var messages = new NativeMessages(native.Context, native.Observations, catalog, sessions, owner, time: native.Clock);
        var retention = new NativeHistoryAttachments(native.Context, new(Path.GetTempPath()), new ObservedAttachments(), new DeviceAuthorization(new MemoryDocuments(), native.Clock), native.Clock);

        var mixed = scenario == "mixed-budget";
        var incomplete = scenario == "native-incomplete";
        string[] nativeOrder = ["native-first", "native-second", "native-third"];
        string[] movedOrder = ["native-third", "native-first", "native-second"];
        var pendingRows = Enumerable.Range(0, mixed ? 17 : 0).Select(index =>
        {
            var text = new string((char)('a' + index), 4096);
            return new { id = $"desktop-pending-{index}", text, context = new { prompt = text } };
        }).ToArray();
        if (mixed) Assert.True(pendingRows.Sum(row => row.text.Length) > responseBudget);
        var pending = new FixedPending(JsonSerializer.SerializeToElement(pendingRows));
        await using var queue = new NativeQueues(native.Context, native.Observations, catalog, sessions, messages, retention, owner, pending, time: native.Clock);

        var longPreview = new string('x', 4097);
        var order = nativeOrder;
        native.ExtraSend = (stream, frame) =>
        {
            var parameters = frame.GetProperty("params");
            Assert.Equal(threadId, parameters.GetProperty("threadId").GetString());
            switch (frame.GetProperty("method").GetString())
            {
                case "thread/turns/list":
                    stream.Reply(frame, new { data = new[] { new { id = "turn", status = "inProgress" } } });
                    break;
                case "thread/queue/list":
                    stream.Reply(frame, new
                    {
                        data = order.Select(id => new
                        {
                            id, clientUserMessageId = "original-" + id,
                            input = new[] { new { type = "text", text = !mixed && id == "native-third" ? longPreview : id } }
                        }),
                        nextCursor = incomplete ? "more-native" : null
                    });
                    break;
                case "thread/queue/reorder":
                    order = parameters.GetProperty("queuedSubmissionIds").EnumerateArray().Select(row => row.GetString()!).ToArray();
                    Assert.Equal(movedOrder, order);
                    stream.Reply(frame, new { });
                    break;
                default: throw new InvalidOperationException("Unexpected native operation: " + frame.GetProperty("method").GetString());
            }
        };

        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, messages: messages, queues: queue);
        await using var http = new ServerFixture
        {
            OverrideSource = source,
            ConfigureServices = services => services.AddDataProtection().UseEphemeralDataProtectionProvider()
        };
        var (phone, _) = await http.Phone();
        using var client = phone;
        using var response = await client.GetAsync(route, ct);
        var before = await ReadPage(response, nativeOrder);
        if (incomplete)
        {
            using var refused = await client.PostAsJsonAsync(route,
                new QueueMutationRequest(Guid.NewGuid().ToString(), "move", before.Revision, "native-third", Index: 0), ApiJson.Wire, ct);
            Assert.False(refused.IsSuccessStatusCode);
            Assert.DoesNotContain(native.Requests, request => request.GetProperty("method").GetString() == "thread/queue/reorder");
            return;
        }

        using var promoted = await client.PostAsJsonAsync(route,
            new QueueMutationRequest(Guid.NewGuid().ToString(), "move", before.Revision, "native-third", Index: 0), ApiJson.Wire, ct);
        var after = await ReadPage(promoted, movedOrder);
        Assert.NotEqual(before.Revision, after.Revision);
        if (mixed)
        {
            var pendingId = pendingRows[0].id;
            foreach (var mutation in new[]
            {
                new QueueMutationRequest(Guid.NewGuid().ToString(), "move", after.Revision, pendingId, Index: 0),
                new QueueMutationRequest(Guid.NewGuid().ToString(), "edit", after.Revision, pendingId, Text: "Replacement"),
                new QueueMutationRequest(Guid.NewGuid().ToString(), "remove", after.Revision, pendingId)
            })
            {
                using var denied = await client.PostAsJsonAsync(route, mutation, ApiJson.Wire, ct);
                Assert.Equal(HttpStatusCode.UnprocessableEntity, denied.StatusCode);
                Assert.Equal("desktop_incompatible", (await denied.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!.Error);
            }
        }
        Assert.Single(native.Requests, request => request.GetProperty("method").GetString() == "thread/queue/reorder");
        Assert.DoesNotContain(native.Requests, request => request.GetProperty("method").GetString() is "thread/queue/update" or "thread/queue/delete" or "thread/resume");
        Assert.Empty(disconnected.Connections);

        async Task<QueuePage> ReadPage(HttpResponseMessage result, string[] expectedNativeOrder)
        {
            var bytes = await result.Content.ReadAsByteArrayAsync(ct);
            Assert.True(result.StatusCode == HttpStatusCode.OK,
                $"Expected HTTP 200, received {(int)result.StatusCode}: {System.Text.Encoding.UTF8.GetString(bytes)}");
            Assert.InRange(bytes.Length, 1, responseBudget);
            using var document = JsonDocument.Parse(bytes);
            var raw = document.RootElement;
            var page = raw.Deserialize<QueuePage>(ApiJson.Wire)!;
            Assert.True(page.Truncated);
            if (incomplete) Assert.False(raw.TryGetProperty("orderComplete", out _));
            else Assert.True(raw.TryGetProperty("orderComplete", out var complete) && complete.ValueKind == JsonValueKind.True,
                "Clipping previews must preserve the complete queue order.");
            Assert.Equal(expectedNativeOrder.Concat(pendingRows.Select(row => row.id)), page.Items.Select(row => row.Id));
            Assert.Equal(expectedNativeOrder.Select(id => "original-" + id), page.Items.Take(expectedNativeOrder.Length).Select(row => row.Message.OperationId));
            Assert.All(page.Items.Skip(expectedNativeOrder.Length), row => Assert.False(row.CanMutate));
            if (!mixed) Assert.InRange(Assert.Single(page.Items, row => row.Id == "native-third").Message.Text.Length, 1, 4096);
            return page;
        }
    }

    private const string RemovedQueueItemId = "native-selected";

    [Theory(Timeout = 30000)]
    [InlineData("edit", -32600, "queued submission not found: " + RemovedQueueItemId, "queue_item_unavailable")]
    [InlineData("move", -32600, "queue reorder must include every queued submission exactly once", "queue_conflict")]
    [InlineData("edit", -32600, "queued submission not found: native-other", "command_rejected")]
    [InlineData("edit", -32600, "queue reorder must include every queued submission exactly once", "command_rejected")]
    [InlineData("move", -32600, "queued submission not found: " + RemovedQueueItemId, "command_rejected")]
    [InlineData("edit", -32602, "queued submission not found: " + RemovedQueueItemId, "command_rejected")]
    [InlineData("move", -32602, "queue reorder must include every queued submission exactly once", "command_rejected")]
    public async Task NativeQueueMutationRefusalIsReplayedWithoutChangingSiblingRows(string action, int rpcCode, string rpcMessage, string expectedError)
    {
        var ct = TestContext.Current.CancellationToken;
        var disconnected = new FixtureDesktopFactory { Create = () => throw new IOException("No legacy Desktop pipe.") };
        await using var desktop = new DesktopSubscriptions(new DesktopIpcClient(disconnected, TimeProvider.System), TimeProvider.System);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop));
        native.Thread = JsonSerializer.SerializeToElement(new { id = "fixture", status = new { type = "notLoaded" } });
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop, new SeparateDesktop());
        await using var ipc = new DesktopIpcClient(disconnected, TimeProvider.System);
        var owner = new NativeMessageOwner(reads, new DesktopOwnerCommands(ipc));
        await using var catalog = new NativeComposerCatalog(native.Context, native.Clock);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        await using var messages = new NativeMessages(native.Context, native.Observations, catalog, sessions, owner, time: native.Clock);
        var retention = new NativeHistoryAttachments(native.Context, new(Path.GetTempPath()), new ObservedAttachments(), new DeviceAuthorization(new MemoryDocuments(), native.Clock), native.Clock);
        var pending = new FixedPending(JsonSerializer.SerializeToElement(Array.Empty<object>()));
        await using var queue = new NativeQueues(native.Context, native.Observations, catalog, sessions, messages, retention, owner, pending, time: native.Clock);

        const string editedText = "Edit the selected row";
        string[] order = ["native-first", RemovedQueueItemId, "native-last"];
        var edit = action == "edit";
        var expectedMethod = edit ? "thread/queue/update" : "thread/queue/reorder";
        native.ExtraSend = (stream, frame) =>
        {
            var method = frame.GetProperty("method").GetString();
            switch (method)
            {
                case "thread/turns/list":
                    stream.Reply(frame, new { data = new[] { new { id = "turn", status = "inProgress" } } });
                    break;
                case "thread/queue/list":
                    stream.Reply(frame, new { data = order.Select(id => new
                    {
                        id, clientUserMessageId = "original-" + id,
                        input = new[] { new { type = "text", text = "Original text for " + id, text_elements = Array.Empty<object>() } }
                    }), nextCursor = (string?)null });
                    break;
                case "thread/queue/update":
                case "thread/queue/reorder":
                    Assert.Equal(expectedMethod, method);
                    var parameters = frame.GetProperty("params");
                    Assert.Equal("fixture", parameters.GetProperty("threadId").GetString());
                    if (edit)
                    {
                        Assert.Equal(RemovedQueueItemId, parameters.GetProperty("queuedSubmissionId").GetString());
                        Assert.Equal(editedText, parameters.GetProperty("input")[0].GetProperty("text").GetString());
                    }
                    else
                    {
                        Assert.Equal(new[] { "native-first", "native-last", RemovedQueueItemId },
                            parameters.GetProperty("queuedSubmissionIds").EnumerateArray().Select(id => id.GetString()));
                    }
                    // The other client removes the selected row after the adapter's final queue read.
                    Assert.Contains(RemovedQueueItemId, order);
                    order = order.Where(id => id != RemovedQueueItemId).ToArray();
                    stream.Error(frame, rpcCode, rpcMessage);
                    break;
                default:
                    throw new InvalidOperationException("Unexpected native operation: " + method);
            }
        };

        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, messages: messages, queues: queue);
        using var keyRing = new TestDirectory();
        await using var http = new ServerFixture
        {
            OverrideSource = source,
            ConfigureServices = services => services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keyRing.Root))
        };
        var (phone, _) = await http.Phone();
        using var client = phone;
        const string route = "/v1/threads/fixture/queue";
        var before = (await client.GetFromJsonAsync<QueuePage>(route, ApiJson.Wire, ct))!;
        Assert.Equal(order, before.Items.Select(item => item.Id));
        var mutation = new QueueMutationRequest(Guid.NewGuid().ToString(), action, before.Revision, RemovedQueueItemId,
            Text: edit ? editedText : null, Index: edit ? null : 2);

        using var refused = await client.PostAsJsonAsync(route, mutation, ApiJson.Wire, ct);
        using var replayed = await client.PostAsJsonAsync(route, mutation, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, replayed.StatusCode);
        var failure = (await refused.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!;
        Assert.Equal(failure, await replayed.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct));
        Assert.Single(native.Requests, frame => frame.GetProperty("method").GetString() == expectedMethod);

        var after = (await client.GetFromJsonAsync<QueuePage>(route, ApiJson.Wire, ct))!;
        Assert.Equal(new[] { "native-first", "native-last" }, after.Items.Select(item => item.Id));
        Assert.Equal(JsonSerializer.Serialize(before.Items.Where(item => item.Id != RemovedQueueItemId), ApiJson.Wire),
            JsonSerializer.Serialize(after.Items, ApiJson.Wire));

        var documents = http.Services.GetRequiredService<IPrivateDocuments>();
        using var journal = JsonDocument.Parse((await documents.ReadAsync("operations.json", 131072, ct))!);
        var receipt = Assert.Single(journal.RootElement.GetProperty("rows").EnumerateObject()).Value;
        Assert.Equal(mutation.OperationId, receipt.GetProperty("result").GetProperty("operationId").GetString());
        var stored = receipt.GetProperty("failure");
        Assert.Equal((int)HttpStatusCode.Conflict, stored.GetProperty("status").GetInt32());
        Assert.Equal(failure.Error, stored.GetProperty("code").GetString());
        Assert.Equal(expectedError, failure.Error);
    }

    private sealed class QueuePeer(DesktopPeerFixture desktop) : IAsyncDisposable
    {
        private readonly string directory = Directory.CreateTempSubdirectory("codex-mobile-queue-admission-").FullName;
        public DesktopPeerFixture Desktop { get; } = desktop;
        public NativeSourcePeer Native { get; private set; } = null!;
        public NativeMessages Messages { get; private set; } = null!;
        public NativeQueues Queues { get; private set; } = null!;
        public string StateFile => Path.Combine(directory, ".codex-global-state.json");
        public string Epoch { get; private set; } = "";
        public CommandContext Authority => new(Epoch, "synthetic-device", () => Task.CompletedTask, () => { });
        public static async Task<QueuePeer> Create(CancellationToken ct)
        {
            var peer = new QueuePeer(await DesktopPeerFixture.CreateAsync());
            peer.Desktop.StreamVersion = 13;
            var snapshot = peer.Desktop.Snapshot();
            snapshot["turns"] = new JsonArray();
            snapshot["latestCollaborationMode"] = new JsonObject
            {
                ["mode"] = "default", ["settings"] = new JsonObject
                { ["model"] = "model", ["reasoning_effort"] = "low", ["developer_instructions"] = "Synthetic queue instructions." }
            };
            peer.Desktop.SetSnapshot(snapshot, 1);
            peer.Native = new(_ => new DesktopThreadObservations(peer.Desktop.Subscriptions));
            peer.Native.ExtraSend = (stream, request) =>
            {
                switch (request.GetProperty("method").GetString())
                {
                    case "model/list": stream.Reply(request, new { data = new[] { new { model = "model", supportedReasoningEfforts = new[] { new { reasoningEffort = "low" } }, defaultReasoningEffort = "low" } } }); break;
                    case "plugin/installed": stream.Reply(request, new { marketplaces = Array.Empty<object>() }); break;
                    case "thread/turns/list": stream.Reply(request, new { data = new[] { new { id = "turn", status = "inProgress" } } }); break;
                    case "thread/queue/list": stream.Reply(request, new { data = Array.Empty<object>(), nextCursor = (string?)null }); break;
                    default: throw new InvalidOperationException("Desktop queue admission must not mutate a direct session.");
                }
            };
            var catalog = new NativeComposerCatalog(peer.Native.Context, peer.Native.Clock);
            var sessions = new NativeSessionConnection(peer.Native.Context, peer.Native.Rpc, peer.Native.Observations);
            var reads = new NativeDesktopReadOwner(peer.Native.Context, peer.Native.Observations, peer.Desktop.Subscriptions);
            var owner = new NativeMessageOwner(reads, peer.Desktop.Commands);
            peer.Messages = new(peer.Native.Context, peer.Native.Observations, catalog, sessions, owner, time: peer.Native.Clock);
            var retention = new NativeHistoryAttachments(peer.Native.Context, new(peer.directory), new ObservedAttachments(), new DeviceAuthorization(new MemoryDocuments(), peer.Native.Clock), peer.Native.Clock);
            peer.Queues = new(peer.Native.Context, peer.Native.Observations, catalog, sessions, peer.Messages, retention, owner, new DesktopPendingQueue(peer.StateFile), time: peer.Native.Clock);
            await peer.PersistPending([], ct);
            peer.Epoch = await peer.Native.Context.IdentityAsync(ct);
            return peer;
        }
        public Task PersistPending(JsonArray rows, CancellationToken ct) => File.WriteAllBytesAsync(StateFile, NativeJson.Serialize(new JsonObject { ["queued-follow-ups"] = new JsonObject { ["fixture"] = rows.DeepClone() } }), ct);
        public async ValueTask DisposeAsync()
        {
            await Queues.DisposeAsync(); await Messages.DisposeAsync(); await Native.DisposeAsync(); await Desktop.DisposeAsync();
            File.Delete(StateFile); Directory.Delete(directory);
        }
    }

    [Theory(Timeout = 30000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DesktopPendingSteerDeliveryUsesNativeClientIdentityInsteadOfTheHistoryItemIdOrText(bool sameClient)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = await QueuePeer.Create(ct);
        const string originalClient = "original-pending-client";
        const string prompt = "Matching synthetic text";
        var original = JsonSerializer.SerializeToElement(new
        {
            id = originalClient,
            clientUserMessageId = originalClient,
            input = new[] { new { type = "text", text = prompt } }
        });
        var originalHandler = peer.Native.ExtraSend!;
        peer.Native.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() != "thread/items/list")
            {
                originalHandler(stream, request);
                return;
            }
            stream.Reply(request, new
            {
                data = new[]
                {
                    new { turnId = "turn", item = new { type = "userMessage", id = "canonical-history-item",
                        clientId = sameClient ? originalClient : "different-client", content = new[] { new { type = "text", text = prompt } } } }
                },
                nextCursor = (string?)null
            });
        };

        var evidence = await peer.Queues.InspectAsync("fixture", [original], peer.Epoch, () => Task.CompletedTask, ct);

        Assert.Equal(sameClient ? QueueEvidence.Delivered : QueueEvidence.Absent, evidence);
        Assert.False(peer.Desktop.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task VersionThirteenOwnerEnqueueConfirmsTheActualFramedAdmissionThroughTheProfilePendingReader()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = await QueuePeer.Create(ct);
        var operationId = Guid.NewGuid().ToString();
        var sending = peer.Queues.EnqueueAsync("fixture", new(operationId, "Synthetic queued message", null, null, [], [], Delivery: "queue"), [], peer.Authority, ct);
        var request = await peer.Desktop.Operations.Reader.ReadAsync(ct);
        Assert.Equal("thread-follower-set-queued-follow-ups-state", request["method"]!.GetValue<string>());
        Assert.Equal(3, request["version"]!.GetValue<int>()); Assert.Equal("owner", request["targetClientId"]!.GetValue<string>());
        var staged = request["params"]!["state"]!["fixture"]!.AsArray(); var row = Assert.Single(staged)!;
        Assert.Equal(operationId, row["id"]!.GetValue<string>());
        Assert.Equal("Synthetic queue instructions.", row["submissionOptions"]!["collaborationMode"]!["settings"]!["developer_instructions"]!.GetValue<string>());
        var pending = (JsonArray)staged.DeepClone(); pending[0]!["submission"]!["status"] = "queued";
        await peer.PersistPending(pending, ct); peer.Desktop.Stream.Reply(request, new { ok = true });
        Assert.Equal(CommandAction.Queue, await sending);
        var page = await peer.Queues.ReadAsync("fixture", peer.Epoch, ct);
        var item = Assert.Single(page.Items); Assert.Equal(operationId, item.Id);
        Assert.Equal("queued", item.State); Assert.Equal("Synthetic queued message", item.Message.Text);
        Assert.Single(peer.Desktop.Stream.Methods, method => method == "thread-follower-set-queued-follow-ups-state");
        Assert.False(peer.Desktop.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task DesktopQueueSlotSaturationIsRetryableBeforeAnyQueueFrameIsDispatched()
    {
        var ct = TestContext.Current.CancellationToken; await using var desktop = await DesktopPeerFixture.CreateAsync();
        desktop.StreamVersion = 13; await desktop.TrackAsync(); var owner = await desktop.Subscriptions.OwnerSettingsAsync("fixture", ct);
        desktop.HoldSettings = true;
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reads = Enumerable.Range(0, 16).Select(_ => desktop.Client.RequestAsync(DesktopOperation.ReadModelSettings, new { conversationId = "fixture" }, owner.Owner, canceled.Token)).ToArray();
        try
        {
            for (var index = 0; index < reads.Length; index++) await desktop.HeldSettings.Reader.ReadAsync(ct);
            var headers = desktop.Stream.HeaderWrites;
            var fault = await Assert.ThrowsAsync<ApiFault>(() => desktop.Commands.SetQueuedAsync(owner, [], [], ct));
            Assert.Equal(422, fault.Status); Assert.Equal("command_rejected", fault.Code); Assert.True(fault.Retryable); Assert.Null(fault.OwnerDiagnostic);
            Assert.Equal(headers, desktop.Stream.HeaderWrites); Assert.True(desktop.Client.Available);
            Assert.DoesNotContain("thread-follower-set-queued-follow-ups-state", desktop.Stream.Methods);
            Assert.False(desktop.Operations.Reader.TryRead(out _));
        }
        finally
        {
            canceled.Cancel();
            foreach (var read in reads) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        }
    }

    [Theory(Timeout = 30000)]
    [InlineData("transport", "owner_transport")]
    [InlineData("error", "owner_error")]
    [InlineData("ack", "owner_ack_invalid")]
    public async Task AdmittedDesktopQueueFailuresKeepFiniteDiagnosticsWithoutReplaying(string outcome, string diagnostic)
    {
        var ct = TestContext.Current.CancellationToken; await using var desktop = await DesktopPeerFixture.CreateAsync();
        desktop.StreamVersion = 13; await desktop.TrackAsync(); var owner = await desktop.Subscriptions.OwnerSettingsAsync("fixture", ct);
        var sending = desktop.Commands.SetQueuedAsync(owner, [], [], ct);
        var request = await desktop.Operations.Reader.ReadAsync(ct);
        Assert.Equal("thread-follower-set-queued-follow-ups-state", request["method"]!.GetValue<string>());
        if (outcome == "transport") desktop.Stream.Disconnect();
        else if (outcome == "error") desktop.Stream.Feed(JsonSerializer.Serialize(new
        {
            type = "response", requestId = request["requestId"]!.GetValue<string>(), method = "thread-follower-set-queued-follow-ups-state",
            resultType = "error", error = "Synthetic queue handler error."
        }, ApiJson.Wire));
        else desktop.Stream.Reply(request, new { ok = false });
        var fault = await Assert.ThrowsAsync<ApiFault>(() => sending);
        Assert.Equal(504, fault.Status); Assert.Equal("command_outcome_unknown", fault.Code); Assert.Equal(diagnostic, fault.OwnerDiagnostic);
        Assert.DoesNotContain("Synthetic queue handler error.", fault.Message, StringComparison.Ordinal);
        Assert.Single(desktop.Stream.Methods, method => method == "thread-follower-set-queued-follow-ups-state");
        Assert.False(desktop.Operations.Reader.TryRead(out _));
    }

    private static string BrokerReply(JsonObject request, string outcome)
    {
        var requestId = JsonSerializer.Serialize(request["requestId"]!.GetValue<string>());
        var prefix = "{\"type\":\"response\",\"requestId\":" + requestId;
        return prefix + (outcome switch
        {
            "success" => ",\"resultType\":\"success\",\"result\":{\"ok\":true}}",
            "lookalike" => ",\"resultType\":\"error\",\"error\":\"no-client-found \"}",
            "unknown-field" => ",\"resultType\":\"error\",\"error\":\"no-client-found\",\"future\":{\"accepted\":true}}",
            "duplicate" => ",\"resultType\":\"error\",\"error\":\"no-client-found\",\"error\":\"no-client-found\"}",
            "mismatched-method" => ",\"resultType\":\"error\",\"error\":\"no-client-found\",\"method\":\"other-command\"}",
            "owner-error" => ",\"resultType\":\"error\",\"error\":\"no-client-found\",\"method\":\"thread-follower-set-queued-follow-ups-state\"}",
            "result-null" => ",\"resultType\":\"error\",\"error\":\"no-client-found\",\"result\":null}",
            "handler" => ",\"resultType\":\"error\",\"error\":\"no-client-found\",\"handledByClientId\":\"owner\"}",
            _ => ",\"resultType\":\"error\",\"error\":\"no-client-found\"}"
        });
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandlerDriftRequiresTheSameOwnerToRemainReadable(bool ownerReplaced)
    {
        var ct = TestContext.Current.CancellationToken; await using var desktop = await DesktopPeerFixture.CreateAsync();
        desktop.StreamVersion = 13; await desktop.TrackAsync(); var owner = await desktop.Subscriptions.OwnerSettingsAsync("fixture", ct);
        var sending = desktop.Commands.SetQueuedAsync(owner, [], [], ct);
        var request = await desktop.Operations.Reader.ReadAsync(ct);
        if (ownerReplaced) desktop.Owner = "replacement";
        desktop.Stream.Feed(BrokerReply(request, "exact"));
        var fault = await Assert.ThrowsAsync<DesktopQueueHandlerUnavailable>(() => sending);
        Assert.Equal(422, fault.Status); Assert.Equal("command_rejected", fault.Code);
        Assert.Equal(ownerReplaced ? null : "adapt_pc_server", fault.RequiredAction);
        if (!ownerReplaced) Assert.Contains("PC server changes are required", fault.Message);
        Assert.Single(desktop.Stream.Methods, method => method == "thread-follower-set-queued-follow-ups-state");
        Assert.False(desktop.Operations.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellingReadOnlyHandlerVerificationCannotEraseProvenQueueNonDelivery(bool afterRead)
    {
        var ct = TestContext.Current.CancellationToken; using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await using var desktop = await DesktopPeerFixture.CreateAsync(); desktop.StreamVersion = 13;
        await desktop.TrackAsync(); var owner = await desktop.Subscriptions.OwnerSettingsAsync("fixture", ct);
        var stopAfterRead = false;
        var sending = desktop.Commands.SetQueuedAsync(owner, [], [], cancelled.Token, () =>
        { if (stopAfterRead) { cancelled.Cancel(); cancelled.Token.ThrowIfCancellationRequested(); } });
        var request = await desktop.Operations.Reader.ReadAsync(ct); desktop.HoldSettings = true;
        desktop.Stream.Feed(BrokerReply(request, "exact"));
        var settings = await desktop.HeldSettings.Reader.ReadAsync(ct);
        if (afterRead) { stopAfterRead = true; desktop.ReplySettings(settings); }
        else cancelled.Cancel();
        var failure = await Assert.ThrowsAsync<DesktopQueueHandlerUnavailable>(() => sending);
        Assert.Equal(422, failure.Status); Assert.Equal("command_rejected", failure.Code);
        Assert.Null(failure.RequiredAction);
        Assert.Single(desktop.Stream.Methods, method => method == "thread-follower-set-queued-follow-ups-state");
        Assert.False(desktop.Operations.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmedUnsupportedStreamRefusesInitialMessageAdmissionWithoutAnUnknownReceipt(bool queued)
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = await QueuePeer.Create(ct);
        await peer.Desktop.TrackAsync(); await peer.Desktop.Subscriptions.OwnerSettingsAsync("fixture", ct);
        peer.Desktop.AutoSnapshot = false; peer.Desktop.StreamVersion = 14; peer.Desktop.EmitSnapshot();
        var read = await Assert.ThrowsAnyAsync<ApiFault>(() => peer.Desktop.Subscriptions.OwnerSettingsAsync("fixture", ct));
        Assert.Equal("desktop_incompatible", read.Code);
        var before = await File.ReadAllBytesAsync(peer.StateFile, ct);
        var request = new MessageRequest(Guid.NewGuid().ToString(), "Synthetic retained draft", null, null, [], [], Delivery: queued ? "queue" : "now");
        var failure = await Assert.ThrowsAnyAsync<ApiFault>(async () =>
        {
            if (queued) await peer.Queues.EnqueueAsync("fixture", request, [], peer.Authority, ct);
            else await peer.Messages.SendAsync("fixture", request, [], peer.Authority, false, ct);
        });
        Assert.Equal(422, failure.Status); Assert.Equal("desktop_incompatible", failure.Code);
        Assert.Equal("adapt_pc_server", failure.RequiredAction); Assert.False(failure.Retryable);
        Assert.Equal(before, await File.ReadAllBytesAsync(peer.StateFile, ct));
        Assert.False(peer.Desktop.Operations.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData("exact", true)]
    [InlineData("success", false)]
    [InlineData("lookalike", false)]
    [InlineData("unknown-field", false)]
    [InlineData("duplicate", false)]
    [InlineData("mismatched-method", false)]
    [InlineData("owner-error", false)]
    [InlineData("result-null", false)]
    [InlineData("handler", false)]
    public async Task OnlyTheExactRawBrokerNoHandlerEnvelopeProvesQueueNonDelivery(string outcome, bool knownRefusal)
    {
        var ct = TestContext.Current.CancellationToken; await using var desktop = await DesktopPeerFixture.CreateAsync();
        desktop.StreamVersion = 13; await desktop.TrackAsync(); var owner = await desktop.Subscriptions.OwnerSettingsAsync("fixture", ct);
        var sending = desktop.Commands.SetQueuedAsync(owner, [], [], ct);
        var request = await desktop.Operations.Reader.ReadAsync(ct); Assert.True(owner.IsCurrent);
        desktop.Stream.Feed(BrokerReply(request, outcome));
        var fault = await Assert.ThrowsAnyAsync<ApiFault>(() => sending);
        if (knownRefusal) Assert.IsType<DesktopQueueHandlerUnavailable>(fault); else Assert.IsType<ApiFault>(fault);
        Assert.Equal(knownRefusal ? 422 : 504, fault.Status);
        Assert.Equal(knownRefusal ? "command_rejected" : "command_outcome_unknown", fault.Code);
        Assert.Equal(knownRefusal, fault.Retryable); Assert.True(owner.IsCurrent);
        Assert.Single(desktop.Stream.Methods, method => method == "thread-follower-set-queued-follow-ups-state");
        Assert.False(desktop.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task QueueNoHandlerProofCannotAuthorizeAnotherDesktopWriter()
    {
        var ct = TestContext.Current.CancellationToken; await using var desktop = await DesktopPeerFixture.CreateAsync();
        await desktop.TrackAsync(); var owner = await desktop.Subscriptions.OwnerSettingsAsync("fixture", ct);
        var sending = desktop.Commands.StartTurnAsync(owner, new JsonObject(), ct);
        var request = await desktop.Operations.Reader.ReadAsync(ct); desktop.Stream.Feed(BrokerReply(request, "exact"));
        var fault = await Assert.ThrowsAsync<ApiFault>(() => sending);
        Assert.Equal("command_outcome_unknown", fault.Code); Assert.Equal(504, fault.Status);
        Assert.Single(desktop.Stream.Methods, method => method == "thread-follower-start-turn");
        Assert.DoesNotContain("thread-follower-set-queued-follow-ups-state", desktop.Stream.Methods);
    }

    [Fact]
    public void RawNoHandlerProofWaitsForTheEntireValidatedFrameAndAddsNoProjectedMetadata()
    {
        var noHandler = new List<string>(); var received = new List<JsonObject>();
        var decoder = new DesktopStatusFrames(received.Add) { NoClientFound = noHandler.Add };
        var request = new JsonObject { ["requestId"] = "synthetic-request" }; var body = BrokerReply(request, "exact");
        var frame = DesktopFrameTests.Frame(body);
        for (var index = 0; index < frame.Length - 1; index++) decoder.Feed(frame.AsSpan(index, 1));
        Assert.Empty(noHandler); Assert.Empty(received);
        decoder.Feed(frame.AsSpan(frame.Length - 1)); decoder.Complete();
        Assert.Equal("synthetic-request", Assert.Single(noHandler)); Assert.Equal(4, Assert.Single(received).Count);
        noHandler.Clear(); received.Clear(); decoder = new(received.Add) { NoClientFound = noHandler.Add };
        Assert.Throws<ApiFault>(() => decoder.Feed(DesktopFrameTests.Frame(body + " trailing")));
        Assert.Empty(noHandler); Assert.Empty(received);
    }

    [Theory(Timeout = 30000)]
    [InlineData(11, 1)]
    [InlineData(13, 3)]
    public async Task QueueHandlerVersionComesFromTheAdmittedOwnerStream(int streamVersion, int queueVersion)
    {
        var ct = TestContext.Current.CancellationToken; await using var desktop = await DesktopPeerFixture.CreateAsync();
        desktop.StreamVersion = streamVersion; await desktop.TrackAsync(); var owner = await desktop.Subscriptions.OwnerSettingsAsync("fixture", ct);
        Assert.Equal(streamVersion, owner.StreamVersion); Assert.True(owner.IsQueueProtocolCurrent);
        Assert.Equal("{}", JsonSerializer.Serialize(owner, ApiJson.Wire));
        var sending = desktop.Commands.SetQueuedAsync(owner, [], [], ct);
        var request = await desktop.Operations.Reader.ReadAsync(ct);
        Assert.Equal(queueVersion, request["version"]!.GetValue<int>());
        desktop.Stream.Reply(request, new { ok = true }); await sending;
        Assert.Single(desktop.Stream.Methods, method => method == "thread-follower-set-queued-follow-ups-state");
    }

    [Theory(Timeout = 30000)]
    [InlineData(0)]
    [InlineData(12)]
    [InlineData(14)]
    public async Task MissingOrUnknownQueueProtocolNeverGuessesTheLegacyHandler(int streamVersion)
    {
        var ct = TestContext.Current.CancellationToken; await using var desktop = await DesktopPeerFixture.CreateAsync();
        await desktop.TrackAsync(); var actual = await desktop.Subscriptions.OwnerSettingsAsync("fixture", ct);
        var owner = new DesktopOwnerObservation(actual.ThreadId, actual.Owner, actual.Settings, actual.Mode, actual.ActiveTurnId, actual.Generation, () => actual.IsCurrent, streamVersion);
        var fault = await Assert.ThrowsAsync<ApiFault>(() => desktop.Commands.SetQueuedAsync(owner, [], [], ct));
        Assert.Equal(422, fault.Status); Assert.Equal("command_rejected", fault.Code);
        Assert.DoesNotContain("thread-follower-set-queued-follow-ups-state", desktop.Stream.Methods);
        Assert.False(desktop.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task AnActualOwnerWithoutAnAdmittedSummaryHasAKnownQueueRefusalBeforeAnyFrame()
    {
        var ct = TestContext.Current.CancellationToken; await using var desktop = await DesktopPeerFixture.CreateAsync();
        desktop.AutoSnapshot = false;
        var owner = await desktop.Subscriptions.OwnerSettingsAsync("fixture", ct);
        Assert.Equal(0, owner.StreamVersion); Assert.True(owner.IsCurrent); Assert.False(owner.IsQueueProtocolCurrent);
        var fault = await Assert.ThrowsAsync<ApiFault>(() => desktop.Commands.SetQueuedAsync(owner, [], [], ct));
        Assert.Equal(422, fault.Status); Assert.Equal("command_rejected", fault.Code);
        Assert.DoesNotContain("thread-follower-set-queued-follow-ups-state", desktop.Stream.Methods);
        Assert.False(desktop.Operations.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData("progress")]
    [InlineData("protocol-change")]
    [InlineData("invalidation")]
    [InlineData("owner-change")]
    public async Task QueuedQueueWriterRetainsSameProtocolProgressButRefusesAChangedProtocol(string change)
    {
        var ct = TestContext.Current.CancellationToken; await using var desktop = await DesktopPeerFixture.CreateAsync();
        desktop.StreamVersion = 13; await desktop.TrackAsync(); var owner = await desktop.Subscriptions.OwnerSettingsAsync("fixture", ct);
        desktop.Stream.BlockBodyWrites = true; desktop.Stream.BodyWriteRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocker = desktop.Client.RequestAsync(DesktopOperation.ReadModelSettings, new { conversationId = "fixture" }, owner.Owner, ct);
        await desktop.Stream.BodyWriteStarted.Task.WaitAsync(ct);
        var sending = desktop.Commands.SetQueuedAsync(owner, [], [], ct); var headers = desktop.Stream.HeaderWrites;
        try
        {
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            desktop.Client.Broadcast += _ => changed.TrySetResult();
            var ordinaryProgress = change == "progress"; var ownerChanged = change == "owner-change";
            if (ordinaryProgress) desktop.EmitPatches(JsonNode.Parse("[{\"op\":\"replace\",\"path\":[\"threadRuntimeStatus\",\"type\"],\"value\":\"active\"}]")!.AsArray());
            else if (ownerChanged) { desktop.Owner = "replacement-owner"; desktop.HoldDiscovery = _ => true; desktop.EmitSnapshot(); }
            else if (change == "invalidation") { desktop.AutoSnapshot = false; desktop.StreamVersion = 14; desktop.EmitSnapshot(); }
            else { desktop.StreamVersion = 11; desktop.EmitSnapshot(); }
            await changed.Task.WaitAsync(ct);
            Assert.Equal(!ownerChanged, owner.IsCurrent); Assert.Equal(ordinaryProgress, owner.IsQueueProtocolCurrent);
            desktop.Stream.BodyWriteRelease.TrySetResult(); await blocker;
            if (ordinaryProgress)
            {
                var request = await desktop.Operations.Reader.ReadAsync(ct); Assert.Equal(3, request["version"]!.GetValue<int>());
                desktop.Stream.Reply(request, new { ok = true }); await sending;
                Assert.Single(desktop.Stream.Methods, method => method == "thread-follower-set-queued-follow-ups-state");
            }
            else
            {
                var fault = await Assert.ThrowsAsync<ApiFault>(() => sending);
                Assert.Equal(ownerChanged ? 409 : 422, fault.Status);
                Assert.Equal(ownerChanged ? "source_changed" : "command_rejected", fault.Code);
                // Invalidation/owner replacement can legitimately refollow with
                // read-only frames after the blocked writer is released.
                if (change == "protocol-change") Assert.Equal(headers, desktop.Stream.HeaderWrites);
                Assert.True(desktop.Client.Available); Assert.False(desktop.Stream.Closed);
                Assert.DoesNotContain("thread-follower-set-queued-follow-ups-state", desktop.Stream.Methods);
                Assert.False(desktop.Operations.Reader.TryRead(out _));
            }
        }
        finally { desktop.Stream.BodyWriteRelease.TrySetResult(); }
    }
}
