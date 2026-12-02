using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.History;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.History;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class DetailPeer : IAsyncDisposable
{
    public NativeSourcePeer Native { get; } = new();
    public NativeActivityDetails Feature { get; }
    public NativeCodexSource Source { get; }
    public Channel<JsonElement> Held { get; } = Channel.CreateUnbounded<JsonElement>();
    public bool Hold { get; set; }
    public JsonElement Response { get; set; } = JsonSerializer.SerializeToElement(new { data = new[] { new { turnId = "turn", item = new { id = "item", type = "commandExecution", command = "echo synthetic", aggregatedOutput = "Synthetic result", exitCode = 0, status = "completed", privateNative = "private-native-only" } } } });
    public DetailPeer()
    {
        Feature = new(Native.Context, Native.Clock); Source = new(Native.Context, Native.Observations, Native.Clock, details: Feature);
        Native.ExtraSend = (stream, request) => { if (request.GetProperty("method").GetString() != "thread/items/read") throw new InvalidOperationException("Unexpected native detail method."); if (Hold) Held.Writer.TryWrite(request); else stream.Reply(request, Response); };
    }
    public int Reads => Native.Requests.Count(request => request.GetProperty("method").GetString() == "thread/items/read");
    public async ValueTask DisposeAsync() { await Source.DisposeAsync(); await Native.DisposeAsync(); }
}

public sealed class TimelineProjectionTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for actual legacy timeline fixtures.");
    private static JsonElement[] Array(JsonElement value) => value.EnumerateArray().ToArray();
    private static void Equal(string expected, object? value, string name)
    {
        using var document = JsonDocument.Parse(expected); var left = LegacyJson.Stringify(document.RootElement); var right = LegacyJson.Stringify(JsonSerializer.SerializeToElement(value, ApiJson.Wire));
        Assert.True(left == right, name + ":\nExpected " + left[..Math.Min(left.Length, 650)] + "\nActual " + right[..Math.Min(right.Length, 650)]);
    }
    private static async Task Fault(string code, Func<Task> action) { var actual = await Assert.ThrowsAsync<ApiFault>(action); Assert.Equal(code, actual.Code); }
    [Fact(Timeout = 30000)]
    public async Task DetailProgressParticipantAndTimelineProjectionsMatchActualLegacyCode()
    {
        using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "timeline-cases.json"), TestContext.Current.CancellationToken)); var rows = fixture.RootElement.GetProperty("rows"); Assert.True(rows.GetArrayLength() >= 60); var failures = new List<string>();
        foreach (var row in rows.EnumerateArray())
        {
            var input = row.GetProperty("input"); var kind = row.GetProperty("kind").GetString(); var name = row.GetProperty("name").GetString()!;
            object? Project() => kind switch
            {
                "detail" => ActivityDetailProjection.Project("chat", "turn", "item", input.TryGetProperty("entry", out var entry) ? entry : default, null, 1767225600000),
                "progress" => LiveActivityProjection.Progress(Array(input.GetProperty("rows"))),
                "label" => TimelineProjection.TaskLabel(input.GetProperty("value")),
                "participants" => LiveActivityProjection.Participants(Array(input.GetProperty("rows")), JsonSerializer.Deserialize<SubagentSummary[]>(input.GetProperty("agents"), ApiJson.Wire)!, "chat"),
                "participant-events" => Events(input),
                "timeline" => TimelineProjection.Project("chat", "turn", Array(input.GetProperty("rows")), input.GetProperty("cursor"), JsonSerializer.Deserialize<SubagentSummary[]>(input.GetProperty("agents"), ApiJson.Wire)!, null, 1767225600000),
                "cursor" => TimelineProjection.Cursor("chat", "turn", input.GetProperty("cursor").ValueKind == JsonValueKind.Null ? null : input.GetProperty("cursor").GetString()),
                _ => throw new InvalidOperationException("Unknown timeline fixture.")
            };
            try
            {
                if (row.TryGetProperty("error", out var error)) { var fault = Assert.Throws<ApiFault>(Project); Assert.Equal(error.GetProperty("code").GetString(), fault.Code); Assert.Equal(error.GetProperty("status").GetInt32(), fault.Status); }
                else Equal(CompleteHistoryExpectations.Read(row), Project(), name);
            }
            catch (Exception error) { failures.Add(name + ": " + error.Message); }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(8)) + "\nTotal differences: " + failures.Count);
    }
    private static object Events(JsonElement input)
    { var value = LiveActivityProjection.Events(Array(input.GetProperty("rows"))); return new { events = value.Events.Select(pair => new object[] { pair.Key, pair.Value }).ToArray(), value.Truncated }; }
    [Fact(Timeout = 30000)]
    public async Task NativeDetailReadMatchesActualLegacyAdapterWithoutUnrelatedReadsOrCommands()
    {
        var ct = TestContext.Current.CancellationToken; using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "timeline-cases.json"), ct));
        foreach (var row in fixture.RootElement.GetProperty("native").EnumerateArray())
        {
            await using var peer = new DetailPeer { Response = row.GetProperty("response").Clone() }; var epoch = await peer.Source.IdentityAsync(ct);
            var read = () => peer.Source.ActivityDetailAsync("chat", "turn", "item", epoch, ct);
            if (row.TryGetProperty("error", out var error)) await Fault(error.GetProperty("code").GetString()!, read); else Equal(CompleteHistoryExpectations.Read(row), await read(), row.GetProperty("name").GetString()!);
            var requests = peer.Native.Requests.Where(request => request.GetProperty("method").GetString() == "thread/items/read").Select(request => new { method = request.GetProperty("method").GetString(), @params = request.GetProperty("params") }).ToArray();
            Equal(row.GetProperty("calls").GetRawText(), requests, "native reads"); Assert.Equal(1, peer.Reads);
            Assert.All(peer.Native.Requests, request => Assert.Contains(request.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/items/read" }));
        }
    }
    [Fact(Timeout = 30000)]
    public async Task DetailHttpValidatesQueriesAuthorizesPhoneAndFencesEmpty304OnAccountChange()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new DetailPeer(); await using var fixture = new ServerFixture { OverrideSource = peer.Source }; using var anonymous = fixture.CreateClient(); const string path = "/v1/threads/chat/activity/detail?turnId=turn&itemId=item";
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path, ct)).StatusCode); Assert.Empty(peer.Native.Factory.Connections);
        var (phone, session) = await fixture.Phone(); using var client = phone; Assert.True(session.Capabilities.ActivityDetails);
        using var response = await client.GetAsync(path, ct); response.EnsureSuccessStatusCode(); var body = await response.Content.ReadAsStringAsync(ct); Assert.DoesNotContain("private-native-only", body); Assert.Contains("echo synthetic", body); Assert.Contains("Synthetic result", body);
        using var conditional = new HttpRequestMessage(HttpMethod.Get, path); conditional.Headers.IfNoneMatch.Add(response.Headers.ETag!); Assert.Equal(HttpStatusCode.NotModified, (await client.SendAsync(conditional, ct)).StatusCode);
        var before = peer.Native.Requests.Count;
        foreach (var invalid in new[] { "/v1/threads/invalid.id/activity/detail?turnId=turn&itemId=item", "/v1/threads/chat/activity/detail?turnId=bad.id&itemId=item", "/v1/threads/chat/activity/detail?turnId=turn", path + "&extra=1", path + "&itemId=duplicate", "/v1/threads/chat/activity/detail?TurnId=turn&itemId=item" }) Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(invalid, ct)).StatusCode);
        Assert.Equal(before, peer.Native.Requests.Count);
        using var stale = new HttpRequestMessage(HttpMethod.Get, path); stale.Headers.IfNoneMatch.Add(response.Headers.ETag!); var accountReads = 0; peer.Native.BeforeAccountRead = () => { if (++accountReads == 3) peer.Native.AccountId = "workspace-two"; };
        using var rejected = await client.SendAsync(stale, ct); Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode); Assert.Equal("source_changed", (await rejected.Content.ReadFromJsonAsync<ApiError>(cancellationToken: ct))!.Error);
    }
    [Fact(Timeout = 30000)]
    public async Task CoalescedDetailReadSurvivesCallerCancellationAndSourceChangesRejectOldReplies()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new DetailPeer { Hold = true }; var epoch = await peer.Source.IdentityAsync(ct); using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var canceled = peer.Source.ActivityDetailAsync("chat", "turn", "item", epoch, cancellation.Token); var held = await peer.Held.Reader.ReadAsync(ct); var surviving = peer.Source.ActivityDetailAsync("chat", "turn", "item", epoch, ct);
        await cancellation.CancelAsync(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled); peer.Native.Stream.Reply(held, peer.Response); Assert.True((await surviving).Available); Assert.Equal(1, peer.Reads);
        var old = peer.Source.ActivityDetailAsync("chat", "turn", "item", epoch, ct); held = await peer.Held.Reader.ReadAsync(ct); peer.Native.AccountId = "workspace-two"; var next = await peer.Source.IdentityAsync(ct); peer.Hold = false;
        Assert.True((await peer.Source.ActivityDetailAsync("chat", "turn", "item", next, ct)).Available); peer.Native.Stream.Reply(held, peer.Response); await Fault("source_changed", () => old);
        await Fault("source_changed", () => peer.Source.ActivityDetailAsync("chat", "turn", "item", epoch, ct));
    }
    [Fact(Timeout = 30000)]
    public async Task DetailAdmissionBoundsWorkersAndShutdownDrainsEveryOwnedRead()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new DetailPeer { Hold = true }; var epoch = await peer.Source.IdentityAsync(ct);
        var reads = Enumerable.Range(0, 16).Select(index => peer.Source.ActivityDetailAsync("chat", "turn", "item_" + index, epoch, ct)).ToArray(); for (var index = 0; index < 16; index++) await peer.Held.Reader.ReadAsync(ct);
        await Fault("source_busy", () => peer.Source.ActivityDetailAsync("chat", "turn", "extra", epoch, ct)); Assert.Equal(16, peer.Reads);
        var first = peer.Feature.DisposeAsync().AsTask(); var second = peer.Feature.DisposeAsync().AsTask(); Assert.Same(first, second); await first;
        foreach (var read in reads) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read); await Fault("source_changed", () => peer.Source.ActivityDetailAsync("chat", "turn", "item", epoch, ct));
    }
    private sealed class InvalidDetailSource(int kind) : IActivityDetailSource
    {
        public Task<ActivityDetail> ActivityDetailAsync(string id, string turn, string item, string epoch, CancellationToken ct) => Task.FromResult(new ActivityDetail(1, kind == 0 ? "other" : id, turn, item, "tool", "Title", "completed", "command", kind == 1 ? new string('x', 65536) : null, 0, false, true, null, "revision", 0));
    }
    [Fact]
    public async Task DetailUseCaseRejectsWrongScopeAndOversizedResponsesAndAcceptsUnicodeItemIdentity()
    {
        ActivityDetailQuery.Validate("chat", "turn", "🙂" + new string('a', 511));
        Assert.Throws<ApiFault>(() => ActivityDetailQuery.Validate("chat", "turn", "🙂" + new string('a', 512)));
        foreach (var kind in new[] { 0, 1 }) await Fault("source_budget_exceeded", () => new ActivityDetailQuery(new InvalidDetailSource(kind)).ReadAsync("chat", "turn", "item", "epoch", TestContext.Current.CancellationToken));
    }
}
