using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.History;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.History;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class HistoryPeer : IAsyncDisposable
{
    public NativeSourcePeer Native { get; } = new();
    public TimelineClock Clock { get; } = new();
    public DeviceAuthorization Authorization { get; }
    public ObservedAttachments Retained { get; } = new();
    public NativeHistory Feature { get; }
    public NativeCodexSource Source { get; }
    public JsonElement Head = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "turn", status = "completed", startedAt = 1767225500, items = new[] { new { id = "user", type = "userMessage", content = new[] { new { type = "text", text = "Original" } } } } } } });
    public JsonElement Tail = JsonSerializer.SerializeToElement(new { data = Array.Empty<object>() });
    public bool HoldHead, HoldTail, FailTail;
    public Channel<JsonElement> Held { get; } = Channel.CreateUnbounded<JsonElement>();
    public HistoryPeer(string uploads, string home)
    {
        Authorization = new(new MemoryDocuments(), Clock); var attachments = new NativeHistoryAttachments(Native.Context, new(uploads, home), Retained, Authorization, Clock); Feature = new(Native.Context, Clock, attachments); Source = new(Native.Context, Native.Observations, Native.Clock, history: Feature);
        Native.ExtraSend = (stream, request) =>
        {
            var method = request.GetProperty("method").GetString(); if (method is not ("thread/turns/list" or "thread/items/list")) throw new InvalidOperationException("Unexpected history operation.");
            if (method == "thread/turns/list" ? HoldHead : HoldTail) Held.Writer.TryWrite(request); else Reply(request);
        };
    }
    public void Reply(JsonElement request)
    {
        var head = request.GetProperty("method").GetString() == "thread/turns/list";
        if (!head && FailTail) Native.Stream.Error(request, -32000, "private-native-only tail unavailable"); else Native.Stream.Reply(request, head ? Head : Tail);
    }
    public async Task<string> Start(CancellationToken ct) { var epoch = await Source.IdentityAsync(ct); await Authorization.InitializeAsync(epoch, ct); return epoch; }
    public int Calls(string method) => Native.Requests.Count(request => request.GetProperty("method").GetString() == method);
    public async ValueTask DisposeAsync() { await Source.DisposeAsync(); await Native.DisposeAsync(); }
}
public sealed class NativeHistoryTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for actual legacy native history fixtures.");
    private static void Equal(string json, object value, string name)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 128 }); var expected = LegacyJson.Stringify(document.RootElement); var actual = LegacyJson.Stringify(JsonSerializer.SerializeToElement(value, ApiJson.Wire));
        Assert.True(expected == actual, name + ": expected " + expected[..Math.Min(expected.Length, 700)] + "; actual " + actual[..Math.Min(actual.Length, 700)]);
    }
    [Fact(Timeout = 60000)]
    public async Task NativeHistoryPagesTailFollowupsCursorsAndRetentionMatchActualLegacyAdapter()
    {
        var ct = TestContext.Current.CancellationToken; using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "native-history-cases.json"), ct), new JsonDocumentOptions { MaxDepth = 128 }); Assert.Equal(23, fixture.RootElement.GetArrayLength()); var failures = new List<string>();
        foreach (var row in fixture.RootElement.EnumerateArray())
        {
            var roots = row.GetProperty("roots"); await using var peer = new HistoryPeer(roots.GetProperty("uploads").GetString()!, roots.GetProperty("cwd").GetString()!) { Head = row.GetProperty("response").Clone() };
            if (row.TryGetProperty("tail", out var tail)) peer.Tail = tail.Clone(); peer.FailTail = row.TryGetProperty("tailError", out var failure) && failure.GetBoolean();
            peer.Native.ThreadForId = _ => row.TryGetProperty("metadata", out var metadata) ? metadata : JsonSerializer.SerializeToElement(new { id = "unavailable" });
            var epoch = await peer.Start(ct); var cursor = row.TryGetProperty("cursor", out var input) ? input.Deserialize<string>(ApiJson.Wire) : null; var summary = row.TryGetProperty("summaryOnly", out var summaryValue) && summaryValue.GetBoolean();
            try
            {
                var page = await peer.Source.HistoryAsync("chat", epoch, cursor, summary, ct); Equal(CompleteHistoryExpectations.Read(row), page, row.GetProperty("name").GetString()!);
                var calls = peer.Native.Requests.Where(request => request.GetProperty("method").GetString() is "thread/turns/list" or "thread/items/list" or "thread/read").Select(request => "{\"method\":" + LegacyJson.Stringify(request.GetProperty("method")) + ",\"params\":" + LegacyJson.Stringify(request.GetProperty("params")) + "}");
                using var requests = JsonDocument.Parse("[" + string.Join(",", calls) + "]"); Assert.Equal(LegacyJson.Stringify(row.GetProperty("calls")), LegacyJson.Stringify(requests.RootElement)); Equal(row.GetProperty("retained").GetRawText(), peer.Retained.Paths, "observed paths"); Assert.All(peer.Retained.Scopes, scope => Assert.Equal(peer.Authorization.Identity.AccountEpoch, scope));
                Assert.All(peer.Native.Requests, request => Assert.Contains(request.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/turns/list", "thread/items/list", "thread/read" }));
            }
            catch (Exception error) { failures.Add(row.GetProperty("name").GetString() + ": " + error.GetType().Name + " " + error.Message[..Math.Min(error.Message.Length, 1500)]); }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
    [Fact(Timeout = 30000)]
    public async Task HistoryCoalescesSameViewButKeepsSummaryAndLatestTailAdmissionIndependent()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); await using var peer = new HistoryPeer(Path.Combine(directory.Root, "uploads"), directory.Root); var epoch = await peer.Start(ct); peer.HoldHead = true;
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct); var first = peer.Source.HistoryAsync("chat", epoch, null, true, canceled.Token); var head = await peer.Held.Reader.ReadAsync(ct); var second = peer.Source.HistoryAsync("chat", epoch, null, true, ct); var third = peer.Source.HistoryAsync("chat", epoch, null, true, ct); var full = peer.Source.HistoryAsync("chat", epoch, null, false, ct); var other = await peer.Held.Reader.ReadAsync(ct);
        canceled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first); peer.Reply(head); peer.Reply(other); var summary = await second; var latest = await full; var sameView = await third;
        Assert.Equal(2, peer.Calls("thread/turns/list")); Assert.Equal(1, peer.Calls("thread/items/list")); Assert.Equal("Original", summary.Turns[0].Messages[0].Text); Assert.Equal("Original", latest.Turns[0].Messages[0].Text);
        summary.Turns[0].Messages[0] = summary.Turns[0].Messages[0] with { Text = "poisoned" }; Assert.Equal("Original", sameView.Turns[0].Messages[0].Text);
    }
    [Fact(Timeout = 30000)]
    public async Task HistoryLateTailCannotCrossAnAccountChangeOrPoisonFreshSummary()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); await using var peer = new HistoryPeer(Path.Combine(directory.Root, "uploads"), directory.Root); var epoch = await peer.Start(ct); peer.HoldTail = true;
        var old = peer.Source.HistoryAsync("chat", epoch, null, false, ct); var tail = await peer.Held.Reader.ReadAsync(ct); peer.Native.AccountId = "workspace-two"; var current = await peer.Source.IdentityAsync(ct); Assert.NotEqual(epoch, current);
        peer.Head = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "fresh", status = "completed", items = new[] { new { id = "new", type = "agentMessage", text = "Fresh summary" } } } } }); var fresh = await peer.Source.HistoryAsync("chat", current, null, true, ct); Assert.Equal("Fresh summary", fresh.Turns[0].Messages[0].Text);
        peer.Reply(tail); Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => old)).Code); Assert.Equal("Fresh summary", (await peer.Source.HistoryAsync("chat", current, null, true, ct)).Turns[0].Messages[0].Text);
    }
    [Fact(Timeout = 30000)]
    public async Task ForeignTailKeepsReadableSummaryWithoutRetainingOrDisplayingForeignFiles()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); var uploads = Path.Combine(directory.Root, "uploads"); await using var peer = new HistoryPeer(uploads, directory.Root); var epoch = await peer.Start(ct); var path = Path.Combine(uploads, "00000000-0000-4000-8000-000000000001-foreign.txt");
        peer.Tail = JsonSerializer.SerializeToElement(new { data = new[] { new { turnId = "other", item = new { id = "foreign", type = "userMessage", content = new object[] { new { type = "mention", path, name = "foreign.txt" }, new { type = "text", text = "Attached file: foreign.txt\n" + path } } } } } });
        var page = await peer.Source.HistoryAsync("chat", epoch, null, false, ct); Assert.Equal("Original", page.Turns[0].Messages[0].Text); Assert.Single(page.Turns[0].Messages); Assert.True(page.Turns[0].Truncated); Assert.True(page.Turns[0].ActivityTruncated); Assert.Empty(peer.Retained.Paths);
    }
    [Fact(Timeout = 30000)]
    public async Task HistoryWorkerBoundsAndShutdownDrainAllAdmittedReadonlyCalls()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); await using var peer = new HistoryPeer(Path.Combine(directory.Root, "uploads"), directory.Root); var epoch = await peer.Start(ct); peer.HoldHead = true; var pending = new List<Task>();
        for (var index = 0; index < 16; index++) { pending.Add(peer.Source.HistoryAsync("chat", epoch, "cursor" + index, true, ct)); await peer.Held.Reader.ReadAsync(ct); }
        Assert.Equal("source_busy", (await Assert.ThrowsAsync<ApiFault>(() => peer.Source.HistoryAsync("chat", epoch, "extra", true, ct))).Code); var stop = peer.Source.DisposeAsync().AsTask(); Assert.Same(stop, peer.Source.DisposeAsync().AsTask()); await stop;
        foreach (var task in pending) await Assert.ThrowsAnyAsync<Exception>(() => task); Assert.Equal(16, peer.Calls("thread/turns/list")); Assert.Equal(0, peer.Calls("thread/items/list"));
    }
    [Fact(Timeout = 30000)]
    public async Task InvalidPrimaryHistoryShapeIsRejectedBeforeObservationRetention()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); await using var peer = new HistoryPeer(Path.Combine(directory.Root, "uploads"), directory.Root); var epoch = await peer.Start(ct);
        foreach (var response in new object[] { new { data = (object?)null }, new { data = new[] { new { id = "turn", status = "completed", items = new { unsupported = true } } } } })
        { peer.Head = JsonSerializer.SerializeToElement(response); Assert.Equal("history_source_invalid", (await Assert.ThrowsAsync<ApiFault>(() => peer.Source.HistoryAsync("chat", epoch, null, true, ct))).Code); Assert.Empty(peer.Retained.Paths); }
    }
    private sealed class OversizedHistory : IHistorySource
    {
        public int Mode;
        public Task<HistoryPage> HistoryAsync(string id, string epoch, string? cursor, bool summaryOnly, CancellationToken ct) => Task.FromResult(new HistoryPage(1, Mode == 0 ? "other" : id, Mode == 1 ? Enumerable.Range(0, 11).Select(i => new HistoryTurn("t" + i, "completed", null, [], false)).ToArray() : [new("turn", "completed", null, [new("message", "assistant", new string('x', Mode == 2 ? HistoryReadLimits.ResponseBytes : 1), false)], false)], null, "revision", 0, false));
    }
    [Fact]
    public async Task HistoryQueryEnforcesThreadTurnCountAndFullEnvelopeBudgets()
    {
        var ct = TestContext.Current.CancellationToken; var source = new OversizedHistory();
        for (var mode = 0; mode < 3; mode++)
        {
            source.Mode = mode;
            var page = await source.HistoryAsync("chat", "epoch", null, true, ct);
            Assert.Equal("source_budget_exceeded", Assert.Throws<ApiFault>(() => HistoryQuery.ValidatePage("chat", page)).Code);
        }
    }
    [Fact]
    public async Task HistoryAndTimelineCursorLimitsCountUnicodeCharactersLikeLegacyAjv()
    {
        var ct = TestContext.Current.CancellationToken; using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "history-cursor-cases.json"), ct)); Assert.Equal(7, fixtures.RootElement.GetArrayLength());
        foreach (var row in fixtures.RootElement.EnumerateArray())
        {
            var cursor = row.GetProperty("cursor").Deserialize<string>(ApiJson.Wire)!; var accepted = row.GetProperty("accepted").GetBoolean();
            foreach (var validate in new Action[] { () => HistoryQuery.Validate("chat", cursor), () => TimelineQuery.Validate("chat", "turn", cursor) })
            { if (accepted) validate(); else Assert.Equal("invalid_request", Assert.Throws<ApiFault>(validate).Code); }
        }
    }
}
