using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Queues;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class ChatFixtureSource : ICodexSource, IChatMessageSource, IChatQueueSource, IChatStopSource, ISourceSnapshotProvider
{
    internal const long Now = 1793836800000;
    internal bool QueueEnabled = true, Hold;
    internal QueueEvidence Evidence = QueueEvidence.Unknown;
    internal string Epoch = "epoch", Revision = "native";
    internal long Generation;
    internal string? Error, EnqueueAction;
    internal Action? AfterDispatch, BeforeQueueRead;
    internal TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal ConcurrentQueue<JsonNode> Calls = new();
    public Capabilities Capabilities => new() { Commands = true, MessageQueue = QueueEnabled, Attachments = true, SessionConnect = true };
    public SourceHealth Health => new("ready", null);
    public Task<string> IdentityAsync(CancellationToken ct) => Task.FromResult(Epoch);
    public SourceSnapshot CaptureSnapshot(string epoch)
    {
        var generation = Generation;
        return new(epoch, generation, () => { if (epoch != Epoch || generation != Generation) throw ApiFault.SourceChanged(); });
    }
    internal static JsonNode? Node<T>(T value) => LegacyJson.Own(JsonSerializer.SerializeToElement(value, ApiJson.Wire));
    internal static JsonElement Element(JsonNode? value) { using var doc = JsonDocument.Parse(LegacyJson.Stringify(value)); return doc.RootElement.Clone(); }
    private void Failure()
    { if (Error is null) return; if (Error == "generic") throw new IOException("Synthetic peer failure"); throw new ApiFault(Error == "unknown" ? 504 : 409, Error == "unknown" ? "command_outcome_unknown" : Error == "waiting" ? "queue_waiting" : "command_rejected", "Synthetic peer refusal"); }
    private async Task Admit(CommandContext authority) { await authority.Admit(); authority.Check(); Entered.TrySetResult(); if (Hold) await Release.Task; authority.Check(); }
    public async Task<CommandAction> SendAsync(string id, MessageRequest message, ResolvedUpload[] files, CommandContext authority, bool idleOnly, CancellationToken ct)
    { await Admit(authority); Calls.Enqueue(new JsonObject { ["method"] = "send", ["id"] = id, ["request"] = Node(message), ["idleOnly"] = idleOnly }); Failure(); AfterDispatch?.Invoke(); return CommandAction.Send; }
    public Task<bool> QueueReadyAsync(string id, string epoch, CancellationToken ct) => Task.FromResult(false);
    public async Task StopAsync(string id, CommandContext authority, CancellationToken ct) { await Admit(authority); Calls.Enqueue(new JsonObject { ["method"] = "stop", ["id"] = id }); Failure(); }
    public Task<QueuePage> ReadQueueAsync(string id, string epoch, CancellationToken ct)
    {
        BeforeQueueRead?.Invoke();
        return Task.FromResult(new QueuePage(1, id, "codex", [new("native", new("client", "Queued", null, null, [], []), [], "queued", null, Now - 1000, true, true)], false, Revision, Now));
    }
    public async Task<CommandAction> EnqueueAsync(string id, MessageRequest message, ResolvedUpload[] files, CommandContext authority, CancellationToken ct)
    { await Admit(authority); Calls.Enqueue(new JsonObject { ["method"] = "enqueue", ["id"] = id, ["request"] = Node(message) }); Failure(); AfterDispatch?.Invoke(); return Enum.Parse<CommandAction>(EnqueueAction ?? "queue", true); }
    public async Task MutateQueueAsync(string id, QueueMutationRequest request, CommandContext authority, IQueueClaimCheckpoints? hooks, CancellationToken ct)
    {
        await Admit(authority); var raw = Node(request)!.AsObject(); if (request.Text is null) raw.Remove("text"); if (request.Index is null) raw.Remove("index"); if (request.ItemId is null) raw.Remove("itemId");
        Calls.Enqueue(new JsonObject { ["method"] = "mutate", ["id"] = id, ["request"] = raw.DeepClone() }); Failure(); Revision = "mutated";
    }
    public async Task ClaimQueueAsync(string id, string itemId, string expectedRevision, CommandContext authority, IQueueClaimCheckpoints hooks, CancellationToken ct)
    { await Admit(authority); Assert.Equal(Revision, expectedRevision); Calls.Enqueue(new JsonObject { ["method"] = "claim", ["id"] = id, ["itemId"] = itemId }); Failure(); Revision = "claimed"; }
    public async Task RecoverQueueAsync(string id, JsonElement original, bool immediate, CommandContext authority, CancellationToken ct)
    { await Admit(authority); Calls.Enqueue(new JsonObject { ["method"] = "recover", ["id"] = id, ["original"] = LegacyJson.Own(original), ["immediate"] = immediate }); Failure(); }
    public Task<QueueEvidence> InspectQueueAsync(string id, JsonElement[] originals, string epoch, Func<Task> authorize, CancellationToken ct) => Task.FromResult(Evidence);
    public ValueTask DisposeAsync() { Release.TrySetResult(); return ValueTask.CompletedTask; }
}

public sealed class ChatHttpTests
{
    private static JsonElement Json(string value) { using var doc = JsonDocument.Parse(value, new JsonDocumentOptions { MaxDepth = 128 }); return doc.RootElement.Clone(); }
    private static void Same(JsonElement expected, JsonElement actual, string label) => Assert.True(JsonNode.DeepEquals(LegacyJson.Own(expected), LegacyJson.Own(actual)), label + ": expected " + LegacyJson.Stringify(expected)[..Math.Min(300, LegacyJson.Stringify(expected).Length)] + "; actual " + LegacyJson.Stringify(actual)[..Math.Min(300, LegacyJson.Stringify(actual).Length)]);
    [Theory(Timeout = 120000)]
    [ClassData(typeof(HttpFixtureBatches))]
    public async Task MessageQueueAndStopHttpMatchActualFastifyCoercionOrderedIntentsModesReceiptsAndPages(int batch)
    {
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = TestContext.Current.CancellationToken };
        using var cases = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!, "chat-api-cases.json"), parallel.CancellationToken), new JsonDocumentOptions { MaxDepth = 128 });
        Assert.True(cases.RootElement.GetArrayLength() >= 80);
        await Parallel.ForEachAsync(HttpFixtureBatches.Rows(cases.RootElement, batch), parallel, async (row, ct) =>
        {
            var config = row.GetProperty("config"); var name = row.GetProperty("name").GetString()!; var kind = config.GetProperty("kind").GetString();
            var source = new ChatFixtureSource { Error = config.TryGetProperty("error", out var error) ? error.GetString() : null, EnqueueAction = config.TryGetProperty("enqueueAction", out var action) ? action.GetString() : null };
            var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(ChatFixtureSource.Now) };
            await using var server = new ServerFixture { OverrideSource = source, ConfigureServices = services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock); } };
            var hasSavedRows = config.TryGetProperty("saved", out var saved) && saved.ValueKind == JsonValueKind.True;
            // Seed the saved file for an already-observed source before the first queue read.
            if (hasSavedRows) await server.Services.GetRequiredService<DeviceAuthorization>().SetSourceEpochAsync(source.Epoch, ct);
            var (phone, session) = await server.Phone(); using var client = phone;
            if (hasSavedRows)
            {
                var scope = server.Services.GetRequiredService<CommandAdmission>().Capture("epoch", session.DeviceId, session.AccessToken).Scope;
                var message = new MessageRequest("saved", "Message 🌍\ud800", null, null, [], []);
                var data = SavedQueueFixture.State(SavedQueueFixture.Row(scope, "chat", message, ChatFixtureSource.Now));
                await server.Services.GetRequiredService<IPrivateDocuments>().WriteAsync("mobile-queue.json", data, ct);
            }
            using var beforeResponse = await client.GetAsync("/v1/threads/chat/queue", ct); beforeResponse.EnsureSuccessStatusCode(); Same(row.GetProperty("before"), Json(await beforeResponse.Content.ReadAsStringAsync(ct)), name + " before");
            var path = "/v1/threads/chat/" + (kind == "message" ? "messages" : kind == "queue" ? "queue" : "stop"); var raw = row.GetProperty("raw").Deserialize<string>(ApiJson.Wire)!;
            async Task<HttpResponseMessage> Post() => await client.PostAsync(path, new StringContent(raw, Encoding.UTF8, "application/json"), ct);
            using var response = await Post(); Assert.True((int)response.StatusCode == row.GetProperty("status").GetInt32(), name + " first status " + (int)response.StatusCode);
            var actual = Json(await response.Content.ReadAsStringAsync(ct));
            if (response.IsSuccessStatusCode) Same(row.GetProperty("response"), actual, name + " response");
            else Assert.Equal(row.GetProperty("response").GetProperty("error").GetString(), actual.GetProperty("error").GetString());
            Same(row.GetProperty("firstCalls"), ChatFixtureSource.Element(new JsonArray(source.Calls.Select(call => call.DeepClone()).ToArray())), name + " first calls");
            using var replay = await Post(); Assert.Equal(row.GetProperty("replayStatus").GetInt32(), (int)replay.StatusCode);
            var replayValue = Json(await replay.Content.ReadAsStringAsync(ct)); if (replay.IsSuccessStatusCode) Same(row.GetProperty("replay"), replayValue, name + " replay"); else Assert.Equal(row.GetProperty("replay").GetProperty("error").GetString(), replayValue.GetProperty("error").GetString());
            Same(row.GetProperty("calls"), ChatFixtureSource.Element(new JsonArray(source.Calls.Select(call => call.DeepClone()).ToArray())), name + " total calls");
            using var after = await client.GetAsync("/v1/threads/chat/queue", ct); after.EnsureSuccessStatusCode(); Same(row.GetProperty("after"), Json(await after.Content.ReadAsStringAsync(ct)), name + " after");
            using var conditional = new HttpRequestMessage(HttpMethod.Get, "/v1/threads/chat/queue"); conditional.Headers.TryAddWithoutValidation("If-None-Match", after.Headers.ETag!.ToString()); using var unchanged = await client.SendAsync(conditional, ct); Assert.Equal(row.GetProperty("conditional").GetInt32(), (int)unchanged.StatusCode);
            var docs = server.Services.GetRequiredService<IPrivateDocuments>(); var bytes = await docs.ReadAsync("operations.json", 131072, ct); var hashes = Array.Empty<string>();
            if (bytes is not null) { using var journal = JsonDocument.Parse(bytes); hashes = journal.RootElement.GetProperty("rows").EnumerateObject().Select(field => field.Value.GetProperty("hash").GetString()!).ToArray(); }
            Assert.Equal(row.GetProperty("hashes").EnumerateArray().Select(value => value.GetString()), hashes);
        });
    }
    [Fact(Timeout = 30000)]
    public async Task RetiredQueuePauseAndResumeFailBeforeOpeningTheCommandJournal()
    {
        var ct = TestContext.Current.CancellationToken; var source = new ChatFixtureSource();
        await using var server = new ServerFixture { OverrideSource = source }; var (phone, _) = await server.Phone(); using var client = phone;
        var docs = server.Services.GetRequiredService<IPrivateDocuments>();
        var before = await docs.ReadAsync("operations.json", 131072, ct);
        foreach (var action in new[] { "pause", "resume" })
        foreach (var itemId in new[] { null, "native" })
        {
            var input = new QueueMutationRequest(Guid.NewGuid().ToString(), action, "native", itemId);
            using var response = await client.PostAsJsonAsync("/v1/threads/chat/queue", input, ApiJson.Wire, ct);
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("invalid_request", Json(await response.Content.ReadAsStringAsync(ct)).GetProperty("error").GetString());
        }
        Assert.Equal(before, await docs.ReadAsync("operations.json", 131072, ct)); Assert.Empty(source.Calls);
    }
    [Fact(Timeout = 30000)]
    public async Task UnavailableNativeQueueDoesNotExposeOrAddSavedRows()
    {
        var ct = TestContext.Current.CancellationToken; var source = new ChatFixtureSource { QueueEnabled = false };
        await using var server = new ServerFixture { OverrideSource = source };
        await server.Services.GetRequiredService<DeviceAuthorization>().SetSourceEpochAsync(source.Epoch, ct);
        var (phone, session) = await server.Phone(); using var client = phone;
        var authority = server.Services.GetRequiredService<CommandAdmission>().Capture("epoch", session.DeviceId, session.AccessToken);
        var saved = server.Services.GetRequiredService<LegacyMobileQueue>();
        var original = new MessageRequest(Guid.NewGuid().ToString(), "Saved original", null, null, [], []);
        var data = SavedQueueFixture.State(SavedQueueFixture.Row(authority.Scope, "chat", original));
        await server.Services.GetRequiredService<IPrivateDocuments>().WriteAsync("mobile-queue.json", data, ct);
        using var read = await client.GetAsync("/v1/threads/chat/queue", ct);
        using var send = await client.PostAsJsonAsync("/v1/threads/chat/messages", original with { OperationId = Guid.NewGuid().ToString(), Delivery = "queue" }, ApiJson.Wire, ct);
        foreach (var response in new[] { read, send })
        {
            Assert.Equal(System.Net.HttpStatusCode.NotImplemented, response.StatusCode);
            Assert.Equal("not_supported", Json(await response.Content.ReadAsStringAsync(ct)).GetProperty("error").GetString());
        }
        var item = Assert.Single((await saved.PageAsync(authority.Scope, "chat", ct)).GetProperty("items").EnumerateArray());
        Assert.Equal(original.OperationId, item.GetProperty("id").GetString()); Assert.Empty(source.Calls);
    }
    [Fact(Timeout = 30000)]
    public async Task SavedQueueRemovalWaitingOnSavedGateCannotPublishAfterItsCoordinatorCloses()
    {
        var ct = TestContext.Current.CancellationToken; var source = new ChatFixtureSource(); await using var server = new ServerFixture { OverrideSource = source };
        await server.Services.GetRequiredService<DeviceAuthorization>().SetSourceEpochAsync(source.Epoch, ct);
        var (phone, session) = await server.Phone(); using var client = phone;
        var authority = server.Services.GetRequiredService<CommandAdmission>().Capture("epoch", session.DeviceId, session.AccessToken);
        var saved = server.Services.GetRequiredService<LegacyMobileQueue>(); var coordinator = server.Services.GetRequiredService<ChatQueues>();
        var message = new MessageRequest(Guid.NewGuid().ToString(), "Original", null, null, [], []);
        var other = message with { OperationId = Guid.NewGuid().ToString() };
        var data = SavedQueueFixture.State(SavedQueueFixture.Row(authority.Scope, "chat", message), SavedQueueFixture.Row(authority.Scope, "other", other));
        await server.Services.GetRequiredService<IPrivateDocuments>().WriteAsync("mobile-queue.json", data, ct);
        var page = await coordinator.ReadAsync("chat", authority, ct);
        var otherPage = await saved.PageAsync(authority.Scope, "other", ct);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); source.BeforeQueueRead = () => read.TrySetResult();
        var holding = saved.RemoveAsync(authority.Scope, "other", SavedQueueFixture.Remove(other.OperationId, otherPage, "hold-removal"), async () => { entered.TrySetResult(); await release.Task; }, ct); Task<JsonElement>? removing = null;
        try
        {
            await entered.Task.WaitAsync(ct); var request = JsonSerializer.SerializeToElement(new { operationId = Guid.NewGuid().ToString(), action = "remove_saved", itemId = message.OperationId, expectedRevision = page.GetProperty("revision").GetString() });
            removing = coordinator.MutateAsync("chat", request, authority, ct); await read.Task.WaitAsync(ct); var stopped = coordinator.DisposeAsync().AsTask(); Assert.False(stopped.IsCompleted);
            release.TrySetResult(); await holding; Assert.Equal("queue_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => removing)).Code); await stopped;
            Assert.Equal("Original", (await saved.PageAsync(authority.Scope, "chat", ct)).GetProperty("items")[0].GetProperty("message").GetProperty("text").GetString()); Assert.Empty(source.Calls);
        }
        finally { release.TrySetResult(); await holding.ContinueWith(_ => { }, ct); if (removing is not null) await removing.ContinueWith(_ => { }, ct); }
    }
    [Fact(Timeout = 30000)]
    public async Task SharedClaimRecoveryPreservesOpaqueUnmatchedUtf16ClientIdentity()
    {
        var ct = TestContext.Current.CancellationToken; var source = new ChatFixtureSource { Evidence = QueueEvidence.Absent }; await using var server = new ServerFixture { OverrideSource = source }; var (phone, session) = await server.Phone(); using var client = phone;
        using var initial = await client.GetAsync("/v1/threads/chat/queue", ct); initial.EnsureSuccessStatusCode(); var authority = server.Services.GetRequiredService<CommandAdmission>().Capture("epoch", session.DeviceId, session.AccessToken);
        var claims = server.Services.GetRequiredService<QueueClaims>(); var original = JsonSerializer.SerializeToElement(new { id = "native", clientUserMessageId = "\ud800", input = new[] { new { type = "text", text = "Original" } } }, ApiJson.Wire); var operation = Guid.NewGuid().ToString();
        await Assert.ThrowsAsync<ApiFault>(() => claims.ExecuteAsync(authority.Scope, "chat", operation, async hooks => { await hooks.ReserveAsync(original); await hooks.ClaimedAsync(); throw new ApiFault(409, "command_rejected", "Synthetic owner refusal"); }, sourceEpoch: "epoch", ct: ct));
        var queue = server.Services.GetRequiredService<ChatQueues>(); var page = await queue.ReadAsync("chat", authority, ct); var request = JsonSerializer.SerializeToElement(new { operationId = Guid.NewGuid().ToString(), expectedRevision = page.GetProperty("revision").GetString(), action = "migrate", itemId = "claimed-" + operation });
        var result = await queue.MutateAsync("chat", request, authority, ct); Assert.Empty(result.GetProperty("legacyItems").EnumerateArray()); var call = Assert.Single(source.Calls); Assert.Equal("recover", call["method"]!.GetValue<string>()); Assert.Equal("\ud800", call["original"]!["clientUserMessageId"]!.GetValue<string>());
    }
    [Fact(Timeout = 60000)]
    public async Task NativePairingAndComposerExposeCurrentSendSupportWithoutRetiredFlags()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new NativeMessagePeer(await NativeMessageTests.Case("session", "active", ct)); await using var server = new ServerFixture { OverrideSource = peer.Source }; var (phone, session) = await server.Phone(); using var client = phone;
        // This is the real serialized DeviceSession consumed by WireJson and
        // MobileController, not a hand-built capabilities=true test double.
        Assert.True(session.Capabilities.Composer); using var identity = await client.GetAsync("/v1/session", ct); identity.EnsureSuccessStatusCode(); var body = Json(await identity.Content.ReadAsStringAsync(ct)); Assert.False(body.GetProperty("capabilities").TryGetProperty("ownerModeInheritance", out _));
        using var composer = await client.GetAsync("/v1/threads/chat/composer", ct); composer.EnsureSuccessStatusCode(); Assert.True(Json(await composer.Content.ReadAsStringAsync(ct)).GetProperty("canSend").GetBoolean());
    }
}
