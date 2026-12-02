using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.History;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Attachments;
using CodexMobile.Infrastructure.Persistence;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class TimelineClock : TimeProvider
{
    public long Elapsed;
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => Elapsed;
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(1767225600000 + Elapsed);
}
internal sealed class ObservedAttachments : IObservedAttachmentRetention
{
    public List<string[]> Paths { get; } = [];
    public List<string> Scopes { get; } = [];
    public Task RetainObservedAsync(string epoch, string[] paths) { Scopes.Add(epoch); Paths.Add(paths); return Task.CompletedTask; }
}
internal sealed class TimelinePeer : IAsyncDisposable
{
    public CatalogObservations Observations { get; } = new();
    public NativeSourcePeer Native { get; }
    public TimelineClock Clock { get; } = new();
    public DeviceAuthorization Authorization { get; }
    public ObservedAttachments Retained { get; } = new();
    public NativeHistoryAttachments Attachments { get; }
    public NativeTimeline Feature { get; }
    public NativeCodexSource Source { get; }
    public JsonElement Response { get; set; } = JsonSerializer.SerializeToElement(new { data = new[] { new { turnId = "turn", item = new { id = "answer", type = "agentMessage", text = "Published" } } } });
    public bool Hold;
    public Channel<JsonElement> Held { get; } = Channel.CreateUnbounded<JsonElement>();
    public TimelinePeer(string uploads, string home)
    {
        Native = new(_ => Observations); Authorization = new(new MemoryDocuments(), Clock);
        Attachments = new(Native.Context, new(uploads, home), Retained, Authorization, Clock); Feature = new(Native.Context, Observations, Clock, Attachments);
        Source = new(Native.Context, Observations, Native.Clock, timeline: Feature);
        Native.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() != "thread/items/list") throw new InvalidOperationException("Unexpected timeline method.");
            if (Hold) Held.Writer.TryWrite(request); else stream.Feed("{\"id\":" + request.GetProperty("id").GetRawText() + ",\"result\":" + LegacyJson.Stringify(Response) + "}");
        };
    }
    public async Task<string> Start(CancellationToken ct)
    { var epoch = await Source.IdentityAsync(ct); await Authorization.InitializeAsync(epoch, ct); return epoch; }
    public int Calls => Native.Requests.Count(request => request.GetProperty("method").GetString() == "thread/items/list");
    public async ValueTask DisposeAsync() { await Source.DisposeAsync(); await Native.DisposeAsync(); }
}
public sealed class NativeTimelineTests
{
    private sealed class Space : IStorageSpaceProbe { public Task<System.Numerics.BigInteger> AvailableBytesAsync(CancellationToken ct = default) => Task.FromResult(System.Numerics.BigInteger.One << 60); }
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for actual legacy event acquisition fixtures.");
    private static void Equal(string json, object value, string name)
    {
        using var expected = JsonDocument.Parse(json); var left = LegacyJson.Stringify(expected.RootElement); var right = LegacyJson.Stringify(JsonSerializer.SerializeToElement(value, ApiJson.Wire));
        Assert.True(left == right, name + ": expected " + left[..Math.Min(left.Length, 500)] + "; actual " + right[..Math.Min(right.Length, 500)]);
    }
    [Fact(Timeout = 60000)]
    public async Task NativeTimelineAcquisitionCachesParticipantsCursorsAndRetentionMatchActualLegacyAdapter()
    {
        var ct = TestContext.Current.CancellationToken; using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "native-events-cases.json"), ct), new JsonDocumentOptions { MaxDepth = 128 }); Assert.Equal(24, fixtures.RootElement.GetArrayLength()); var failures = new List<string>();
        foreach (var row in fixtures.RootElement.EnumerateArray())
        {
            var roots = row.GetProperty("roots"); await using var peer = new TimelinePeer(roots.GetProperty("uploads").GetString()!, Path.Combine(roots.GetProperty("cwd").GetString()!, "synthetic-home")) { Response = row.GetProperty("response").Clone() };
            var epoch = await peer.Start(ct); var children = row.GetProperty("children"); peer.Native.ThreadForId = id => children.TryGetProperty(id, out var child) ? child : JsonSerializer.SerializeToElement(new { id = "unavailable" }); peer.Observations.Rows = row.GetProperty("observed").Deserialize<ThreadSummary[]>(ApiJson.Wire)!;
            var cursor = row.TryGetProperty("cursor", out var input) ? input.GetString() : null;
            try
            {
                foreach (var step in row.GetProperty("steps").EnumerateArray())
                {
                    peer.Clock.Elapsed = step.GetProperty("elapsed").GetInt64();
                    if (step.TryGetProperty("error", out var failure))
                    {
                        var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Source.EventsAsync("chat", "turn", epoch, cursor, ct)); Assert.Equal(failure.GetProperty("status").GetInt32(), error.Status); Assert.Equal(failure.GetProperty("code").GetString(), error.Code);
                    }
                    else Equal(step.GetProperty("expectedJson").GetString()!, await peer.Source.EventsAsync("chat", "turn", epoch, cursor, ct), row.GetProperty("name").GetString()!);
                    var calls = peer.Native.Requests.Where(request => request.GetProperty("method").GetString() is "thread/items/list" or "thread/read").Select(request => "{\"method\":" + LegacyJson.Stringify(request.GetProperty("method")) + ",\"params\":" + LegacyJson.Stringify(request.GetProperty("params")) + "}");
                    using var requestJson = JsonDocument.Parse("[" + string.Join(",", calls) + "]"); Assert.Equal(LegacyJson.Stringify(step.GetProperty("calls")), LegacyJson.Stringify(requestJson.RootElement)); Equal(step.GetProperty("retained").GetRawText(), peer.Retained.Paths, "observed paths"); Assert.All(peer.Retained.Scopes, scope => Assert.Equal(peer.Authorization.Identity.AccountEpoch, scope));
                }
                Assert.All(peer.Native.Requests, request => Assert.Contains(request.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/items/list", "thread/read" })); Assert.Empty(peer.Observations.Tracked);
            }
            catch (Exception error) { failures.Add(row.GetProperty("name").GetString() + ": " + error.GetType().Name + " " + error.Message[..Math.Min(error.Message.Length, 1000)] + "\n" + string.Join("\n", (error.StackTrace ?? "").Split('\n').Take(6))); }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
    [Fact(Timeout = 30000)]
    public async Task TimelineCoalescesCancellationAndNeverLendsItsCachedNestedGraph()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); await using var peer = new TimelinePeer(Path.Combine(directory.Root, "uploads"), directory.Root); var epoch = await peer.Start(ct); peer.Hold = true;
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct); var first = peer.Source.EventsAsync("chat", "turn", epoch, null, canceled.Token); var held = await peer.Held.Reader.ReadAsync(ct); var second = peer.Source.EventsAsync("chat", "turn", epoch, null, ct);
        canceled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first); peer.Native.Stream.Reply(held, peer.Response); var original = await second; Assert.Equal(1, peer.Calls); original.Events[0] = new("poisoned", "activity");
        var cached = await peer.Source.EventsAsync("chat", "turn", epoch, null, ct); Assert.Equal("answer", cached.Events[0].Id); Assert.Equal(1, peer.Calls);
        peer.Clock.Elapsed += 2100; peer.Hold = false; peer.Response = JsonSerializer.SerializeToElement(new { data = new[] { new { turnId = "turn", item = new { id = "user", type = "userMessage", content = new object[] { new { type = "image", url = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=" } } } } } });
        var media = await peer.Source.EventsAsync("chat", "turn", epoch, null, ct); var name = media.Events[0].Message!.Attachments![0].Name; media.Events[0].Message!.Attachments![0] = media.Events[0].Message!.Attachments![0] with { Name = "poisoned" };
        Assert.Equal(name, (await peer.Source.EventsAsync("chat", "turn", epoch, null, ct)).Events[0].Message!.Attachments![0].Name);
    }
    [Fact(Timeout = 30000)]
    public async Task TimelineSourceChangesRejectOldRepliesAndDropBothPageAndChildCaches()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); await using var peer = new TimelinePeer(Path.Combine(directory.Root, "uploads"), directory.Root); var epoch = await peer.Start(ct); peer.Hold = true;
        peer.Response = JsonSerializer.SerializeToElement(new { data = new[] { new { turnId = "seed", item = new { id = "spawn", type = "collabAgentToolCall", tool = "spawnAgent", receiverThreadIds = new[] { "child" } } } } });
        var childName = "Old workspace child"; peer.Native.ThreadForId = id => JsonSerializer.SerializeToElement(new { id, parentThreadId = "chat", agentNickname = childName, name = "Published task", updatedAt = 1767225600, source = new { subAgent = new { thread_spawn = new { parent_thread_id = "chat", agent_path = "/root/check_io" } } } }); peer.Hold = false;
        var seeded = await peer.Source.EventsAsync("chat", "seed", epoch, null, ct); Assert.Equal(childName, seeded.Events[0].Participant!.Agent.Nickname); var metadataReads = peer.Native.Requests.Count(request => request.GetProperty("method").GetString() == "thread/read");
        peer.Hold = true; var old = peer.Source.EventsAsync("chat", "turn", epoch, null, ct); var held = await peer.Held.Reader.ReadAsync(ct); peer.Native.AccountId = "workspace-two"; var nextEpoch = await peer.Source.IdentityAsync(ct); Assert.NotEqual(epoch, nextEpoch); childName = "New workspace child";
        peer.Response = JsonSerializer.SerializeToElement(new { data = new[] { new { turnId = "seed", item = new { id = "spawn", type = "collabAgentToolCall", tool = "spawnAgent", receiverThreadIds = new[] { "child" } } } } });
        var freshSeed = peer.Source.EventsAsync("chat", "seed", nextEpoch, null, ct); var heldSeed = await peer.Held.Reader.ReadAsync(ct); peer.Native.Stream.Reply(heldSeed, peer.Response);
        Assert.Equal(childName, (await freshSeed).Events[0].Participant!.Agent.Nickname); Assert.Equal(metadataReads + 1, peer.Native.Requests.Count(request => request.GetProperty("method").GetString() == "thread/read"));
        peer.Response = JsonSerializer.SerializeToElement(new { data = new[] { new { turnId = "turn", item = new { id = "answer", type = "agentMessage", text = "Published" } } } });
        var fresh = peer.Source.EventsAsync("chat", "turn", nextEpoch, null, ct); var next = await peer.Held.Reader.ReadAsync(ct); peer.Native.Stream.Reply(next, peer.Response); Assert.Equal("answer", (await fresh).Events[0].Id);
        peer.Native.Stream.Reply(held, new { data = Array.Empty<object>() }); var stale = await Assert.ThrowsAsync<ApiFault>(() => old); Assert.Equal("source_changed", stale.Code); Assert.Equal("answer", (await peer.Source.EventsAsync("chat", "turn", nextEpoch, null, ct)).Events[0].Id);
        Assert.Equal(childName, (await peer.Source.EventsAsync("chat", "seed", nextEpoch, null, ct)).Events[0].Participant!.Agent.Nickname);
    }
    [Fact(Timeout = 30000)]
    public async Task NativeRpcFailedParameterSerializationCannotExhaustTheReadSlots()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new NativeSourcePeer(); await peer.Source.IdentityAsync(ct);
        for (var index = 0; index < 16; index++) await Assert.ThrowsAsync<NotSupportedException>(() => peer.Rpc.ReadAsync("thread/read", new { threadId = (Action)(() => { }) }, ct));
        var page = await peer.Rpc.ReadAsync("thread/read", new { threadId = "chat", includeTurns = false }, ct); Assert.True(page.TryGetProperty("thread", out _));
        Assert.Single(peer.Requests, request => request.GetProperty("method").GetString() == "thread/read");
    }
    [Fact(Timeout = 30000)]
    public async Task InvalidTimelineTurnCannotRetainAnObservedUploadBeforeScopeValidation()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); var uploads = Path.Combine(directory.Root, "uploads"); await using var peer = new TimelinePeer(uploads, directory.Root); var epoch = await peer.Start(ct);
        var path = Path.Combine(uploads, "00000000-0000-4000-8000-000000000001-known.txt");
        peer.Response = JsonSerializer.SerializeToElement(new { data = new[] { new { turnId = "wrong-turn", item = new { id = "user", type = "userMessage", content = new object[] { new { type = "mention", path, name = "known.txt" }, new { type = "text", text = "Attached file: known.txt\n" + path } } } } } });
        var fault = await Assert.ThrowsAsync<ApiFault>(() => peer.Source.EventsAsync("chat", "turn", epoch, null, ct)); Assert.Equal("timeline_source_invalid", fault.Code); Assert.Empty(peer.Retained.Paths);
    }
    [Fact(Timeout = 30000)]
    public async Task WrongTurnReplyCannotChangeRealUploadRetentionOrPreventItsExpiry()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); var clock = new TimelineClock(); var documents = new PrivateDocuments(directory.Root); var auth = new DeviceAuthorization(documents, clock); await auth.InitializeAsync(cancellationToken: ct);
        await using var store = new AttachmentStore(documents, new PrivateAttachmentFiles(directory.Root), new(new Space(), 0), clock); var scope = auth.Identity.AccountEpoch + ":synthetic-phone";
        var uploaded = await AttachmentStoreFixture.UploadAsync(store, scope, "known.txt", "text/plain", [1, 2, 3, 4], ct); var file = Assert.Single(await store.ResolveAsync(scope, [uploaded.Id]));
        await using var native = new NativeSourcePeer(); var epoch = await native.Source.IdentityAsync(ct); var attachments = new NativeHistoryAttachments(native.Context, new(Path.Combine(directory.Root, "uploads"), directory.Root), store, auth, clock); await using var feature = new NativeTimeline(native.Context, native.Observations, clock, attachments);
        native.ExtraSend = (stream, request) => stream.Reply(request, new { data = new[] { new { turnId = "other", item = new { id = "user", type = "userMessage", content = new object[] { new { type = "mention", path = file.Path, name = "known.txt" }, new { type = "text", text = "Attached file: known.txt\n" + file.Path } } } } } });
        var before = await documents.ReadAsync("uploads.json", 64 * 1024 * 1024, ct); Assert.Equal("timeline_source_invalid", (await Assert.ThrowsAsync<ApiFault>(() => feature.EventsAsync("chat", "turn", epoch, null, ct))).Code);
        Assert.Equal(before, await documents.ReadAsync("uploads.json", 64 * 1024 * 1024, ct)); clock.Elapsed += 86400001; await store.ExpireAsync(); Assert.Empty(Directory.GetFiles(Path.Combine(directory.Root, "uploads")));
        Assert.Equal("attachment_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => store.ResolveAsync(scope, [uploaded.Id]))).Code);
    }
    [Fact]
    public void NativeJsonCombinesEnvelopeDepthWithEmptyContainerAndScalarLeaves()
    {
        foreach (var leaf in new[] { "[]", "{}" })
        {
            var boundary = new string('[', 127) + leaf + new string(']', 127); using var element = JsonDocument.Parse(boundary, new JsonDocumentOptions { MaxDepth = 128 }); var node = JsonNode.Parse(boundary, documentOptions: new() { MaxDepth = 128 });
            Assert.Throws<InvalidDataException>(() => NativeJson.Serialize(new { payload = element.RootElement })); Assert.Throws<InvalidDataException>(() => NativeJson.Serialize(new { payload = node }));
            var accepted = new string('[', 126) + leaf + new string(']', 126); using var valid = JsonDocument.Parse(accepted, new JsonDocumentOptions { MaxDepth = 128 });
            using var parsed = JsonDocument.Parse(NativeJson.Serialize(new { payload = valid.RootElement }), new JsonDocumentOptions { MaxDepth = 128 }); Assert.Equal(JsonValueKind.Object, parsed.RootElement.ValueKind);
        }
        using var scalar = JsonDocument.Parse(new string('[', 127) + "0" + new string(']', 127), new JsonDocumentOptions { MaxDepth = 128 }); using var output = JsonDocument.Parse(NativeJson.Serialize(new { payload = scalar.RootElement }), new JsonDocumentOptions { MaxDepth = 128 }); Assert.Equal(JsonValueKind.Object, output.RootElement.ValueKind);
    }
    [Fact(Timeout = 30000)]
    public async Task TimelineWorkerAdmissionAndDisposalDrainEveryOwnedReadWithoutReplay()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); await using var peer = new TimelinePeer(Path.Combine(directory.Root, "uploads"), directory.Root); var epoch = await peer.Start(ct); peer.Hold = true; var reads = new List<Task>();
        for (var index = 0; index < 16; index++) { reads.Add(peer.Source.EventsAsync("chat", "turn" + index, epoch, null, ct)); await peer.Held.Reader.ReadAsync(ct); }
        var full = await Assert.ThrowsAsync<ApiFault>(() => peer.Source.EventsAsync("chat", "extra", epoch, null, ct)); Assert.Equal("source_busy", full.Code);
        var dispose = peer.Source.DisposeAsync().AsTask(); var again = peer.Source.DisposeAsync().AsTask(); Assert.Same(dispose, again); await dispose;
        foreach (var read in reads) await Assert.ThrowsAnyAsync<Exception>(() => read); Assert.Equal(16, peer.Calls); Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => peer.Source.EventsAsync("chat", "turn", epoch, null, ct))).Code);
    }
    [Fact(Timeout = 30000)]
    public async Task TimelineWorkspaceContextCacheCannotBorrowPathsFromAnotherAccount()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); await using var peer = new TimelinePeer(Path.Combine(directory.Root, "uploads"), directory.Root); var epoch = await peer.Start(ct);
        peer.Response = JsonSerializer.SerializeToElement(new { data = new[] { new { turnId = "turn", item = new { id = "file", type = "agentMessage", text = "[result](docs/result.txt)" } } } }); var cwd = Path.Combine(directory.Root, "old-workspace"); peer.Native.ThreadForId = id => JsonSerializer.SerializeToElement(new { id, cwd });
        var old = await peer.Source.EventsAsync("chat", "turn", epoch, null, ct); Assert.True(old.Events[0].Message!.Attachments![0].CanOpen); Assert.Equal(Path.Combine(cwd, "docs", "result.txt"), Assert.Single(peer.Retained.Paths.Last()));
        peer.Clock.Elapsed += 2100; await peer.Source.EventsAsync("chat", "turn", epoch, null, ct); Assert.Single(peer.Native.Requests, request => request.GetProperty("method").GetString() == "thread/read");
        peer.Native.AccountId = "workspace-two"; var current = await peer.Source.IdentityAsync(ct); Assert.NotEqual(epoch, current); cwd = Path.Combine(directory.Root, "new-workspace");
        var fresh = await peer.Source.EventsAsync("chat", "turn", current, null, ct); Assert.True(fresh.Events[0].Message!.Attachments![0].CanOpen); Assert.Equal(Path.Combine(cwd, "docs", "result.txt"), Assert.Single(peer.Retained.Paths.Last()));
        Assert.Equal(2, peer.Native.Requests.Count(request => request.GetProperty("method").GetString() == "thread/read")); Assert.All(peer.Retained.Scopes, value => Assert.Equal(peer.Authorization.Identity.AccountEpoch, value));
    }
    [Fact]
    public async Task TimelineQueryRejectsWrongIdentityAndOversizedResponses()
    {
        var valid = LazyHistoryPeer.EventPage();
        var large = new TimelineEvent("large", "message") { Message = new("large", "assistant", new string('x', HistoryReadLimits.ResponseBytes), false) };
        var ct = TestContext.Current.CancellationToken;
        foreach (var page in new[] { valid with { ThreadId = "other" }, valid with { TurnId = "other" }, valid with { Events = [large] } })
        {
            var peer = new LazyHistoryPeer { Events = (_, _, _, _) => Task.FromResult(page) };
            await using var index = peer.CreateIndex();
            Assert.Equal("history_index_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => index.OutlineAsync("chat", "turn", peer.Epoch, null, ct))).Code);
        }
    }
}
