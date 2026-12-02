using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Subagents;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Subagents;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class SubagentPeer : IAsyncDisposable
{
    public CatalogObservations Observations { get; } = new();
    public NativeSourcePeer Native { get; }
    public NativeSubagents Feature { get; }
    public NativeCodexSource Source { get; }
    public bool FailList { get; set; }
    public static JsonElement Parent(string id) => JsonSerializer.SerializeToElement(new { id, source = "vscode", privateNative = "private-native-only" });
    public SubagentPeer()
    {
        Native = new(_ => Observations); Native.ThreadForId = Parent;
        Feature = new(Native.Context, Observations, Native.Clock); Source = new(Native.Context, Observations, Native.Clock, subagents: Feature);
        Native.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() != "thread/list") throw new InvalidOperationException("Unexpected subagent discovery operation.");
            if (FailList) { stream.Error(request, -32000, "private-native-only"); return; }
            var input = request.GetProperty("params"); var parent = input.GetProperty("parentThreadId").GetString()!; var hasCursor = input.TryGetProperty("cursor", out _);
            stream.Reply(request, new { data = new[] { Child(hasCursor ? "child-next" : "child", parent, Native.Clock.Now == new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) ? "Initial" : "Changed") }, nextCursor = hasCursor ? null : "next" });
        };
    }
    public static JsonElement Child(string id, string parent, string name) => JsonSerializer.SerializeToElement(new { id, parentThreadId = parent, source = new { subAgent = new { thread_spawn = new { parent_thread_id = parent, agent_path = "/root/" + id, agent_nickname = "Синтетический Ω🙂", agent_role = "Review" } } }, name, preview = "Preview", updatedAt = 1700000000, status = new { type = "idle" }, privateNative = "private-native-only" });
    public int Calls(string method) => Native.Requests.Count(request => request.GetProperty("method").GetString() == method);
    public async ValueTask DisposeAsync() { await Source.DisposeAsync(); await Native.DisposeAsync(); }
}

public sealed class NativeSubagentTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for actual legacy subagent fixtures.");
    private static void Equal(JsonElement expected, object? actual, string name)
    {
        var observed = JsonSerializer.SerializeToElement(actual, ApiJson.Wire);
        Assert.True(JsonElement.DeepEquals(expected, observed), name + ":\nExpected: " + expected.GetRawText() + "\nActual: " + observed.GetRawText());
    }
    private static async Task Fault(string code, Func<Task> action) { var error = await Assert.ThrowsAsync<ApiFault>(action); Assert.Equal(code, error.Code); }
    [Fact(Timeout = 30000)]
    public async Task SubagentProjectionMatchesActualLegacyRelationshipsStatusesLimitsAndRevisions()
    {
        using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "subagent-cases.json"), TestContext.Current.CancellationToken));
        var cases = fixture.RootElement.GetProperty("cases"); Assert.True(cases.GetArrayLength() >= 40);
        foreach (var row in cases.EnumerateArray())
        {
            var input = row.GetProperty("input"); var observed = input.GetProperty("observed").EnumerateArray().Select(value => new ThreadSummary(value.GetProperty("id").GetString()!, "Observed", 0, value.GetProperty("phase").GetString()!, false, null)).ToArray();
            SubagentPage Project() => SubagentProjection.Project(input.GetProperty("id").GetString()!, input.GetProperty("parent"), input.GetProperty("source"), observed, 1767225600000);
            if (row.TryGetProperty("error", out var error)) { var actual = Assert.Throws<ApiFault>(Project); Assert.Equal(error.GetProperty("code").GetString(), actual.Code); Assert.Equal(error.GetProperty("status").GetInt32(), actual.Status); }
            else Equal(row.GetProperty("expected"), Project(), row.GetProperty("name").GetString()!);
        }
        foreach (var row in fixture.RootElement.GetProperty("cursors").EnumerateArray())
        {
            string? Parse() => SubagentProjection.Cursor("parent", row.GetProperty("cursor").ValueKind == JsonValueKind.Null ? null : row.GetProperty("cursor").GetString());
            if (row.TryGetProperty("error", out var error)) Assert.Equal(error.GetProperty("code").GetString(), Assert.Throws<ApiFault>(Parse).Code); else Equal(row.GetProperty("expected"), Parse(), "cursor");
        }
        foreach (var row in fixture.RootElement.GetProperty("topology").EnumerateArray())
        {
            var input = row.GetProperty("input");
            object Read()
            {
                var parent = SubagentProjection.Parent(input); var isSubagent = SubagentProjection.IsSubagent(input); object writable;
                try { SubagentProjection.RequireWritable(input); writable = new { expected = true }; } catch (ApiFault fault) { writable = new { error = new { code = fault.Code, status = fault.Status } }; }
                return new { parent, isSubagent, writable };
            }
            if (row.TryGetProperty("error", out var error)) Assert.Equal(error.GetProperty("code").GetString(), Assert.Throws<ApiFault>(Read).Code); else Equal(row.GetProperty("expected"), Read(), "topology");
        }
    }
    [Fact(Timeout = 30000)]
    public async Task NativeSubagentPagesAndCacheOverlaysMatchActualLegacyAdapterWithoutChildReads()
    {
        var ct = TestContext.Current.CancellationToken; using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "subagent-cases.json"), ct));
        await using var peer = new SubagentPeer(); var epoch = await peer.Source.IdentityAsync(ct);
        foreach (var row in fixture.RootElement.GetProperty("pages").EnumerateArray())
        {
            var action = row.GetProperty("action"); if (action.TryGetProperty("advanceMs", out var advance)) peer.Native.Clock.Now += TimeSpan.FromMilliseconds(advance.GetInt64());
            if (action.TryGetProperty("observed", out var observed)) peer.Observations.Rows = observed.EnumerateArray().Select(value => new ThreadSummary(value.GetProperty("id").GetString()!, "Observed", 0, value.GetProperty("phase").GetString()!, false, null)).ToArray();
            var id = action.TryGetProperty("id", out var parent) ? parent.GetString()! : "parent"; var cursor = action.TryGetProperty("cursor", out var token) ? token.GetString() : null;
            var run = () => peer.Source.SubagentsAsync(id, epoch, cursor, ct);
            if (row.TryGetProperty("error", out var error)) await Fault(error.GetProperty("code").GetString()!, run); else Equal(row.GetProperty("expected"), await run(), "native page");
        }
        var reads = peer.Native.Requests.Where(request => request.GetProperty("method").GetString() is "thread/read" or "thread/list").Select(request => new { method = request.GetProperty("method").GetString(), @params = request.GetProperty("params") }).ToArray();
        Equal(fixture.RootElement.GetProperty("reads"), reads, "native read parameters"); Assert.Empty(peer.Observations.Tracked);
        Assert.All(peer.Native.Requests, request => Assert.Contains(request.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/read", "thread/list" }));
    }
    [Fact(Timeout = 30000)]
    public async Task SubagentHttpPreservesPhoneAuthorizationEtagsAndTheFinalSourceFence()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new SubagentPeer(); await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        using var anonymous = fixture.CreateClient(); Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/v1/threads/parent/subagents", ct)).StatusCode); Assert.Empty(peer.Native.Factory.Connections);
        var (phone, session) = await fixture.Phone(); using var client = phone; Assert.True(session.Capabilities.Subagents);
        using var response = await client.GetAsync("/v1/threads/parent/subagents", ct); response.EnsureSuccessStatusCode(); var page = (await response.Content.ReadFromJsonAsync<SubagentPage>(cancellationToken: ct))!;
        Assert.True(page.Agents.Single().ReadOnly); Assert.Equal("parent", page.Agents.Single().ParentThreadId); Assert.DoesNotContain("private-native-only", await response.Content.ReadAsStringAsync(ct));
        using var cached = new HttpRequestMessage(HttpMethod.Get, "/v1/threads/parent/subagents"); cached.Headers.IfNoneMatch.Add(response.Headers.ETag!);
        Assert.Equal(HttpStatusCode.NotModified, (await client.SendAsync(cached, ct)).StatusCode);
        var before = peer.Native.Requests.Count;
        foreach (var path in new[] { "/v1/threads/invalid.id/subagents", "/v1/threads/parent/subagents?other=1", "/v1/threads/parent/subagents?Cursor=abc", "/v1/threads/parent/subagents?cursor=", "/v1/threads/parent/subagents?cursor=a&cursor=b" }) Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path, ct)).StatusCode);
        Assert.Equal(before, peer.Native.Requests.Count);
        using var changed = new HttpRequestMessage(HttpMethod.Get, "/v1/threads/parent/subagents"); changed.Headers.IfNoneMatch.Add(response.Headers.ETag!);
        var reads = 0; peer.Native.BeforeAccountRead = () => { if (++reads == 3) peer.Native.AccountId = "workspace-two"; };
        using var stale = await client.SendAsync(changed, ct); Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode); Assert.Equal("source_changed", (await stale.Content.ReadFromJsonAsync<ApiError>(cancellationToken: ct))!.Error); peer.Native.BeforeAccountRead = null;
        using var refreshed = await anonymous.PostAsJsonAsync("/v1/auth/refresh", new RefreshRequest(session.RefreshToken, Guid.NewGuid().ToString()), ct); refreshed.EnsureSuccessStatusCode(); Assert.Equal(session.RefreshToken, (await refreshed.Content.ReadFromJsonAsync<DeviceSession>(cancellationToken: ct))!.RefreshToken);
    }
    [Fact(Timeout = 30000)]
    public async Task SubagentReadCoalescingAndCallerCancellationRetainAnotherWaiter()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new SubagentPeer(); var epoch = await peer.Source.IdentityAsync(ct); peer.Native.HoldThreads = true;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct); var canceled = peer.Source.SubagentsAsync("parent", epoch, null, cancellation.Token); var held = await peer.Native.HeldThreads.Reader.ReadAsync(ct);
        var surviving = peer.Source.SubagentsAsync("parent", epoch, null, ct); await cancellation.CancelAsync(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
        peer.Native.Stream.Reply(held, new { thread = SubagentPeer.Parent("parent") }); Assert.Single((await surviving).Agents); Assert.Equal(1, peer.Calls("thread/read")); Assert.Equal(1, peer.Calls("thread/list"));
        var mutable = await peer.Source.SubagentsAsync("parent", epoch, null, ct); mutable.Agents[0] = mutable.Agents[0] with { Title = "Changed by caller" };
        Assert.Equal("Initial", (await peer.Source.SubagentsAsync("parent", epoch, null, ct)).Agents.Single().Title); Assert.Empty(peer.Observations.Tracked);
    }
    [Fact(Timeout = 30000)]
    public async Task SubagentAccountSwitchRejectsLateMetadataAndClearsCachedChildren()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new SubagentPeer(); var epoch = await peer.Source.IdentityAsync(ct); await peer.Source.SubagentsAsync("parent", epoch, null, ct);
        peer.Native.HoldThreads = true; var old = peer.Source.SubagentsAsync("another-parent", epoch, null, ct); var held = await peer.Native.HeldThreads.Reader.ReadAsync(ct);
        peer.Native.AccountId = "workspace-two"; var nextEpoch = await peer.Source.IdentityAsync(ct); peer.Native.HoldThreads = false;
        Assert.Single((await peer.Source.SubagentsAsync("parent", nextEpoch, null, ct)).Agents); Assert.Equal(3, peer.Calls("thread/read"));
        peer.Native.Stream.Reply(held, new { thread = SubagentPeer.Parent("another-parent") }); await Fault("source_changed", () => old);
        var calls = peer.Calls("thread/list"); await peer.Source.SubagentsAsync("parent", nextEpoch, null, ct); Assert.Equal(calls, peer.Calls("thread/list"));
        await Fault("source_changed", () => peer.Source.SubagentsAsync("parent", epoch, null, ct));
    }
    [Fact(Timeout = 30000)]
    public async Task SubagentCacheIsBoundedExpiresAndFailedReadsCanRecover()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new SubagentPeer(); var epoch = await peer.Source.IdentityAsync(ct);
        for (var index = 0; index < 33; index++) await peer.Source.SubagentsAsync("parent_" + index, epoch, null, ct);
        await peer.Source.SubagentsAsync("parent_0", epoch, null, ct); Assert.Equal(34, peer.Calls("thread/read"));
        peer.Native.Clock.Now += TimeSpan.FromMilliseconds(5001); Assert.Equal("Changed", (await peer.Source.SubagentsAsync("parent_0", epoch, null, ct)).Agents.Single().Title); Assert.Equal(35, peer.Calls("thread/read"));
        peer.FailList = true; var failure = await Assert.ThrowsAsync<ApiFault>(() => peer.Source.SubagentsAsync("failure-parent", epoch, null, ct)); Assert.DoesNotContain("private-native-only", failure.Message);
        peer.FailList = false; Assert.Single((await peer.Source.SubagentsAsync("failure-parent", epoch, null, ct)).Agents); Assert.Equal(37, peer.Calls("thread/read"));
    }
    [Fact(Timeout = 30000)]
    public async Task SubagentAdmissionAndShutdownBoundAndDrainAllOwnedReads()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new SubagentPeer(); var epoch = await peer.Source.IdentityAsync(ct); peer.Native.HoldThreads = true;
        var reads = Enumerable.Range(0, 16).Select(index => peer.Source.SubagentsAsync("parent_" + index, epoch, null, ct)).ToArray();
        for (var index = 0; index < 16; index++) await peer.Native.HeldThreads.Reader.ReadAsync(ct);
        await Fault("source_busy", () => peer.Source.SubagentsAsync("extra-parent", epoch, null, ct)); Assert.Equal(16, peer.Calls("thread/read"));
        var first = peer.Feature.DisposeAsync().AsTask(); var second = peer.Feature.DisposeAsync().AsTask(); Assert.Same(first, second); await first;
        foreach (var read in reads) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        await Fault("source_changed", () => peer.Source.SubagentsAsync("parent_0", epoch, null, ct)); Assert.Equal(0, peer.Calls("thread/list"));
    }
    private sealed class InvalidPageSource(int kind) : ISubagentSource
    {
        public Task<SubagentPage> SubagentsAsync(string id, string epoch, string? cursor, CancellationToken ct) => Task.FromResult(new SubagentPage(1, kind == 0 ? "wrong-parent" : id, null,
            [new("child", kind == 1 ? "wrong-parent" : id, kind == 2 ? new string('x', 65536) : "Title", null, null, null, "idle", 0, kind != 3)], null, false, "revision", 0));
    }
    [Fact(Timeout = 30000)]
    public async Task NativeSubagentMetadataAndRelationshipFailuresNeverPublishAnUnrelatedOrPartialPage()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new SubagentPeer(); var epoch = await peer.Source.IdentityAsync(ct);
        foreach (var parent in new[] { JsonSerializer.SerializeToElement(new { id = "unrelated" }), JsonSerializer.SerializeToElement(new { id = "parent", privateNative = new string('x', 1048576) }) })
        {
            peer.Native.ThreadForId = _ => parent;
            await Fault("subagent_source_invalid", () => peer.Source.SubagentsAsync("parent", epoch, null, ct)); Assert.Equal(0, peer.Calls("thread/list"));
        }
        peer.Native.ThreadForId = SubagentPeer.Parent;
        peer.Native.ExtraSend = (stream, request) => stream.Reply(request, new { data = new[] { SubagentPeer.Child("unrelated-child", "another-parent", "Unrelated") } });
        await Fault("subagent_source_invalid", () => peer.Source.SubagentsAsync("parent", epoch, null, ct));
        peer.Native.ExtraSend = (stream, request) => stream.Reply(request, new { data = Enumerable.Range(0, 21).Select(index => SubagentPeer.Child("child_" + index, "parent", "Too many")).ToArray() });
        await Fault("source_budget_exceeded", () => peer.Source.SubagentsAsync("parent", epoch, null, ct));
        peer.Native.ExtraSend = (stream, request) => stream.Reply(request, new { data = new[] { SubagentPeer.Child("valid-child", "parent", "Valid") } });
        Assert.Equal("valid-child", (await peer.Source.SubagentsAsync("parent", epoch, null, ct)).Agents.Single().Id); Assert.Empty(peer.Observations.Tracked);
    }
    [Fact]
    public async Task SubagentUseCaseEnforcesIdentityReadOnlyAndBoundedResponses()
    {
        for (var kind = 0; kind < 4; kind++) await Fault("source_budget_exceeded", () => new SubagentQuery(new InvalidPageSource(kind)).ReadAsync("parent", "source", null, TestContext.Current.CancellationToken));
    }
}
