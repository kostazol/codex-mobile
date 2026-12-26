using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Status;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class FailedContextObservations(IThreadObservations inner) : IThreadObservations
{
    public (long Bytes, int ProjectionPeakBytes) Traffic => inner.Traffic;
    public Task ConnectAsync(CancellationToken ct) => inner.ConnectAsync(ct);
    public void Reset(long version) => inner.Reset(version);
    public void Track(ThreadSummary thread, long version) => inner.Track(thread, version);
    public void Unwatch(string id, long version) => inner.Unwatch(id, version);
    public ThreadSummary[] Observed() => inner.Observed();
    public Task<ContextMeasurement?> ContextAsync(ThreadSummary thread, long version, CancellationToken ct) => Task.FromException<ContextMeasurement?>(new IOException("Synthetic observation outage."));
    public ValueTask DisposeAsync() => inner.DisposeAsync();
}

internal sealed class NativeSourcePeer : IAsyncDisposable
{
    public AccountClock Clock { get; } = new();
    public FixtureRpcFactory Factory { get; } = new();
    public NativeRpc Rpc { get; }
    public IThreadObservations Observations { get; }
    public NativeSourceContext Context { get; }
    public NativeCodexSource Source { get; }
    public ConcurrentQueue<JsonElement> Requests { get; } = new();
    public Channel<JsonElement> HeldThreads { get; } = Channel.CreateUnbounded<JsonElement>();
    public string AccountId { get; set; } = "workspace-one";
    public bool RateFailure { get; set; }
    public bool HoldThreads { get; set; }
    public bool ChangeAccountOnRate { get; set; }
    public Action<FixtureRpcTransport, JsonElement>? ExtraSend { get; set; }
    public Action? BeforeAccountRead { get; set; }
    public JsonElement? AccountOverride { get; set; }
    public Func<string, JsonElement>? ThreadForId { get; set; }
    public JsonElement Rate { get; set; } = JsonSerializer.SerializeToElement(new { accountId = "workspace-one", rateLimits = new { limitId = "codex", primary = new { usedPercent = 75, windowDurationMins = 10080, resetsAt = 1793790000 } } });
    public JsonElement Thread { get; set; } = JsonSerializer.SerializeToElement(new { id = "fixture", name = "Synthetic", status = new { type = "idle" } });
    public FixtureRpcTransport Stream => Factory.Connections.Last();
    public NativeSourcePeer(Func<NativeRpc, IThreadObservations>? observations = null, params IAsyncDisposable[] owned)
        : this(observations, null, owned) { }
    public NativeSourcePeer(Func<NativeRpc, IThreadObservations>? observations, NativeStoredContext? storedContext, params IAsyncDisposable[] owned)
    {
        Factory.Create = () =>
        {
            var transport = new FixtureRpcTransport();
            transport.OnSend = request =>
            {
                Requests.Enqueue(request);
                if (request.GetProperty("method").GetString() == "account/read" && AccountOverride is { } account)
                { BeforeAccountRead?.Invoke(); transport.Reply(request, account); return; }
                switch (request.GetProperty("method").GetString())
                {
                    case "account/read": BeforeAccountRead?.Invoke(); transport.Reply(request, new { account = new { type = "chatgpt", id = "fixture-native-user", email = "same@example.invalid" }, workspaceRouting = new { chatgptAccountId = AccountId } }); break;
                    case "thread/read": if (HoldThreads) HeldThreads.Writer.TryWrite(request); else transport.Reply(request, new { thread = ThreadForId?.Invoke(request.GetProperty("params").GetProperty("threadId").GetString()!) ?? Thread }); break;
                    case "account/rateLimits/read":
                        if (ChangeAccountOnRate) { ChangeAccountOnRate = false; AccountId = "workspace-two"; }
                        if (RateFailure) transport.Error(request, -32000, "Synthetic quota outage"); else transport.Reply(request, Rate);
                        break;
                    case "initialize": case "initialized": break;
                    default: ExtraSend?.Invoke(transport, request); break;
                }
            };
            return transport;
        };
        Rpc = new(Factory, Clock); Observations = observations?.Invoke(Rpc) ?? new SessionThreadObservations(Rpc);
        Context = new(Rpc, Observations, owned); Source = new(Context, Observations, Clock) { StoredContext = storedContext };
    }
    public async Task PublishUsageAsync(JsonElement usage, string threadId = "fixture")
    {
        Stream.Feed(JsonSerializer.Serialize(new { method = "thread/tokenUsage/updated", @params = new { threadId, tokenUsage = usage } }, ApiJson.Wire));
        await Rpc.ReadAsync("account/read", new { refreshToken = false }, TestContext.Current.CancellationToken);
    }
    public ValueTask DisposeAsync() => Source.DisposeAsync();
}

public sealed class NativeSourceTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for actual legacy usage/source fixtures.");
    [Fact(Timeout = 30000)]
    public async Task ContextAndQuotaProjectionMatchesActualLegacyCode()
    {
        using var data = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "usage-cases.json"), TestContext.Current.CancellationToken));
        foreach (var row in data.RootElement.GetProperty("contexts").EnumerateArray()) Equal(row.GetProperty("expected"), UsageProjection.Context(UsageProjection.Measurement(row.GetProperty("input"))));
        foreach (var row in data.RootElement.GetProperty("limits").EnumerateArray()) Equal(row.GetProperty("expected"), UsageProjection.Limits(row.GetProperty("input")));
        Assert.True(data.RootElement.GetProperty("contexts").GetArrayLength() >= 14); Assert.True(data.RootElement.GetProperty("limits").GetArrayLength() >= 13);
    }
    [Fact(Timeout = 30000)]
    public async Task NativeTransportStatusPagesMatchActualLegacySourceWithoutAnySessionMutation()
    {
        using var data = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "usage-cases.json"), TestContext.Current.CancellationToken));
        var ct = TestContext.Current.CancellationToken;
        foreach (var row in data.RootElement.GetProperty("pages").EnumerateArray())
        {
            var behavior = row.GetProperty("behavior");
            var outage = behavior.TryGetProperty("usageFailure", out var failed) && failed.GetBoolean();
            await using var peer = new NativeSourcePeer(outage ? rpc => new FailedContextObservations(new SessionThreadObservations(rpc)) : null);
            var epoch = await peer.Source.IdentityAsync(ct); await peer.PublishUsageAsync(row.GetProperty("usage")); peer.Rate = row.GetProperty("rate").Clone();
            peer.RateFailure = behavior.TryGetProperty("rateFailure", out failed) && failed.GetBoolean(); peer.ChangeAccountOnRate = behavior.TryGetProperty("changeAccount", out failed) && failed.GetBoolean();
            var query = new SessionStatusQuery(peer.Source);
            if (row.TryGetProperty("error", out var error)) Assert.Equal(error.GetString(), (await Assert.ThrowsAsync<ApiFault>(() => query.ReadAsync("fixture", epoch, ct))).Code);
            else Equal(row.GetProperty("expected"), await query.ReadAsync("fixture", epoch, ct));
            Assert.All(peer.Factory.Connections.SelectMany(stream => stream.Methods), method => Assert.Contains(method, new[] { "initialize", "initialized", "account/read", "thread/read", "account/rateLimits/read" }));
            Assert.All(peer.Requests.Where(request => request.GetProperty("method").GetString() == "thread/read"), request => Assert.False(request.GetProperty("params").GetProperty("includeTurns").GetBoolean()));
            Assert.All(peer.Requests.Where(request => request.GetProperty("method").GetString() == "account/rateLimits/read"), request => Assert.True(request.GetProperty("params").GetProperty("excludeResetCreditDetails").GetBoolean()));
        }
        Assert.True(data.RootElement.GetProperty("pages").GetArrayLength() >= 10);
    }
    private static void Equal<T>(JsonElement expected, T actual) => Assert.True(JsonElement.DeepEquals(expected, JsonSerializer.SerializeToElement(actual, ApiJson.Wire)), "Legacy projection mismatch.");

    [Fact(Timeout = 30000)]
    public async Task SourceStatusHttpUsesNativeAdapterAndPreservesPhoneAuthorizationAndPairing()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new NativeSourcePeer();
        await using var fixture = new ServerFixture { OverrideSource = peer.Source }; using var anonymous = fixture.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/v1/threads/fixture/status", ct)).StatusCode); Assert.Empty(peer.Factory.Connections);
        var (phone, session) = await fixture.Phone(); using var client = phone;
        await peer.PublishUsageAsync(JsonSerializer.SerializeToElement(new { modelContextWindow = 200000, last = new { totalTokens = 42000 }, total = new { totalTokens = 999999 } }));
        using var response = await client.GetAsync("/v1/threads/fixture/status", ct); response.EnsureSuccessStatusCode();
        var page = (await response.Content.ReadFromJsonAsync<SessionStatusPage>(cancellationToken: ct))!;
        Assert.Equal(42000, page.Context.UsedTokens); Assert.Equal(200000, page.Context.ContextWindow); Assert.Equal(25, page.Limits.Single().Primary!.RemainingPercent);
        Assert.False(response.Headers.Contains("x-pc-admin"));
        var before = peer.Requests.Count;
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/v1/threads/fixture/status?unexpected=true", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/v1/threads/invalid.id/status", ct)).StatusCode); Assert.Equal(before, peer.Requests.Count);
        peer.ChangeAccountOnRate = true;
        using var stale = await client.GetAsync("/v1/threads/fixture/status", ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode); Assert.Equal("source_changed", (await stale.Content.ReadFromJsonAsync<ApiError>(cancellationToken: ct))!.Error);
        using var refresh = await anonymous.PostAsJsonAsync("/v1/auth/refresh", new RefreshRequest(session.RefreshToken, Guid.NewGuid().ToString()), ct); refresh.EnsureSuccessStatusCode();
        var renewed = (await refresh.Content.ReadFromJsonAsync<DeviceSession>(cancellationToken: ct))!; Assert.Equal(session.RefreshToken, renewed.RefreshToken); Assert.Equal(session.ServerId, renewed.ServerId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", renewed.AccessToken);
        using var identity = await client.GetAsync("/v1/session", ct); identity.EnsureSuccessStatusCode();
        Assert.Equal(session.ServerId, (await identity.Content.ReadFromJsonAsync<Identity>(cancellationToken: ct))!.ServerId);
    }

    [Fact(Timeout = 30000)]
    public async Task AccountSwitchClearsMeasurementsAndRejectsDelayedOldMetadata()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new NativeSourcePeer(); var epoch = await peer.Source.IdentityAsync(ct);
        await peer.PublishUsageAsync(JsonSerializer.SerializeToElement(new { modelContextWindow = 1000, last = new { totalTokens = 250 } }));
        peer.HoldThreads = true; var pending = peer.Source.SessionStatusAsync("fixture", epoch, ct); var held = await peer.HeldThreads.Reader.ReadAsync(ct);
        var scope = peer.Context.Capture(epoch); peer.AccountId = "workspace-two"; var nextEpoch = await peer.Source.IdentityAsync(ct); Assert.NotEqual(epoch, nextEpoch);
        peer.Stream.Reply(held, new { thread = peer.Thread }); Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => pending)).Code);
        Assert.Equal("source_changed", Assert.Throws<ApiFault>(() => peer.Context.Check(scope)).Code);
        peer.HoldThreads = false; peer.Rate = JsonSerializer.SerializeToElement(new { accountId = "workspace-two", rateLimits = new { primary = new { usedPercent = 10 } } });
        var current = await peer.Source.SessionStatusAsync("fixture", nextEpoch, ct); Assert.Null(current.Context.UsedTokens); Assert.Equal(90, current.Limits.Single().Primary!.RemainingPercent);
    }

    [Fact(Timeout = 30000)]
    public async Task BusyAccountAdmissionRefusesTheReadWithoutRetiringTheVerifiedSnapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer { HoldThreads = true };
        var epoch = await peer.Source.IdentityAsync(ct);
        var scope = peer.Context.Capture(epoch);
        var snapshot = peer.Source.CaptureSnapshot(epoch);

        using var load = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var readers = Enumerable.Range(0, 16).Select(i => peer.Rpc.ReadAsync("thread/read",
            new { threadId = $"held-{i}", includeTurns = false }, load.Token)).ToArray();
        try
        {
            foreach (var _ in readers) await peer.HeldThreads.Reader.ReadAsync(ct);
            // Identity must still reach the source with every ordinary slot occupied.
            await peer.Context.RequireAsync(scope, ct);
            snapshot.RequireCurrent();
            Assert.Equal(0L, peer.Rpc.Load.Counters.GetValueOrDefault("identity.rejected"));

            var reply = peer.Stream.OnSend!;
            var held = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            peer.Stream.OnSend = request => held.TrySetResult(request);
            var reserved = peer.Rpc.ReadAccountAsync(load.Token);
            var accountRead = await held.Task.WaitAsync(ct);
            peer.Stream.OnSend = reply;
            Assert.Equal("account/read", accountRead.GetProperty("method").GetString());

            var fault = await Assert.ThrowsAsync<ApiFault>(() => peer.Context.RequireAsync(scope, ct));
            Assert.Equal(503, fault.Status);
            Assert.Equal("source_busy", fault.Code);
            Assert.True(fault.Retryable);
            snapshot.RequireCurrent();
            var counters = peer.Rpc.Load.Counters;
            Assert.Equal(2L, counters.GetValueOrDefault("identity.rejected"));
            Assert.Equal(1L, counters.GetValueOrDefault("identity.retry"));
            Assert.Equal(0L, counters.GetValueOrDefault("source.identityFailure"));

            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var waiting = peer.Context.RequireAsync(scope, cancel.Token);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
            snapshot.RequireCurrent();

            reply(accountRead);
            await reserved;
            await peer.Context.RequireAsync(scope, ct);
            Assert.Equal(snapshot.Version, peer.Source.CaptureSnapshot(epoch).Version);
            Assert.Single(peer.Factory.Connections);
            Assert.Equal(1L, peer.Rpc.Load.Counters.GetValueOrDefault("source.initial"));

            // A real workspace change must still invalidate the old read under the same load.
            peer.AccountId = "workspace-two";
            Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => peer.Context.RequireAsync(scope, ct))).Code);
            Assert.Equal("source_changed", Assert.Throws<ApiFault>(snapshot.RequireCurrent).Code);
            Assert.Equal(1L, peer.Rpc.Load.Counters.GetValueOrDefault("source.account"));
        }
        finally
        {
            load.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(readers));
        }
    }

    [Fact(Timeout = 30000)]
    public async Task MissingAccountStillRetiresTheVerifiedSnapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer();
        var epoch = await peer.Source.IdentityAsync(ct);
        var snapshot = peer.Source.CaptureSnapshot(epoch);
        peer.AccountOverride = JsonSerializer.SerializeToElement(new { account = (object?)null });
        var fault = await Assert.ThrowsAsync<ApiFault>(() => peer.Source.IdentityAsync(ct));
        Assert.Equal("codex_account_missing", fault.Code);
        Assert.Equal(1L, peer.Rpc.Load.Counters.GetValueOrDefault("source.identityFailure"));
        Assert.Equal(0L, peer.Rpc.Load.Counters.GetValueOrDefault("identity.retry"));
        Assert.Equal("source_changed", Assert.Throws<ApiFault>(snapshot.RequireCurrent).Code);
        peer.AccountOverride = null;
        Assert.Equal(epoch, await peer.Source.IdentityAsync(ct));
        Assert.Equal("source_changed", Assert.Throws<ApiFault>(snapshot.RequireCurrent).Code);
    }

    [Fact(Timeout = 30000)]
    public async Task DisconnectRejectsOldNativeScopeAndNeverReadsItsReplacement()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new NativeSourcePeer(); var epoch = await peer.Source.IdentityAsync(ct); var scope = peer.Context.Capture(epoch);
        peer.Stream.Disconnect();
        while (peer.Rpc.CaptureState().Available) await Task.Yield();
        peer.Clock.Now += TimeSpan.FromSeconds(31); await peer.Source.IdentityAsync(ct);
        var before = peer.Requests.Count;
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => peer.Context.ReadAsync(scope, "thread/read", new { threadId = "fixture", includeTurns = false }, ct))).Code);
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => peer.Rpc.ReadAsync("thread/read", new { threadId = "fixture", includeTurns = false }, ct, scope.Generation))).Code);
        Assert.Equal(before, peer.Requests.Count);
    }

    [Fact(Timeout = 30000)]
    public async Task DesktopSourceStatusUsesTheRealFramedObservationAndClearsItOnAccountSwitch()
    {
        var ct = TestContext.Current.CancellationToken; await using var desktop = await DesktopPeerFixture.CreateAsync();
        await using var peer = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop.Subscriptions)); var epoch = await peer.Source.IdentityAsync(ct);
        var page = await peer.Source.SessionStatusAsync("fixture", epoch, ct); Assert.Equal(42, page.Context.UsedTokens); Assert.Equal(200000, page.Context.ContextWindow);
        var oldScope = peer.Context.Capture(epoch); var snapshot = desktop.Snapshot(); snapshot["latestTokenUsageInfo"]!["last"]!["totalTokens"] = 99; desktop.SetSnapshot(snapshot, 2);
        peer.AccountId = "workspace-two"; var nextEpoch = await peer.Source.IdentityAsync(ct); Assert.Equal("source_changed", Assert.Throws<ApiFault>(() => peer.Context.Check(oldScope)).Code);
        page = await peer.Source.SessionStatusAsync("fixture", nextEpoch, ct); Assert.Equal(99, page.Context.UsedTokens); Assert.Empty(page.Limits);
        Assert.False(desktop.Operations.Reader.TryRead(out _));
    }

    private sealed class MissingDesktop : IDesktopIpcTransportFactory
    { public Task<Stream> ConnectAsync(CancellationToken ct) => Task.FromException<Stream>(new IOException("Synthetic absent Desktop.")); }
    [Fact(Timeout = 30000)]
    public async Task MissingDesktopContextDoesNotHideReadableQuotaOrResumeAThread()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer(_ => new DesktopThreadObservations(new DesktopSubscriptions(new DesktopIpcClient(new MissingDesktop(), TimeProvider.System), TimeProvider.System)));
        var epoch = await peer.Source.IdentityAsync(ct); var page = await peer.Source.SessionStatusAsync("fixture", epoch, ct);
        Assert.Null(page.Context.UsedTokens); Assert.NotNull(page.Context.UnavailableReason); Assert.Equal(25, page.Limits.Single().Primary!.RemainingPercent);
        Assert.DoesNotContain("thread/resume", peer.Stream.Methods);
    }

    [Fact(Timeout = 30000)]
    public async Task DesktopWithoutIpcReportsPersistedContextWithoutResumingTheChat()
    {
        var ct = TestContext.Current.CancellationToken;
        using var profile = new TestDirectory();
        var path = Path.Combine(profile.Root, "sessions", "2026", "11", "27", "rollout-2026-11-27T05-15-12-fixture.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllLinesAsync(path, [
            """{"timestamp":"2026-11-27T05:15:12.001Z","ordinal":1,"type":"session_meta","payload":{"id":"fixture"}}""",
            """{"timestamp":"2026-11-27T05:15:12.002Z","ordinal":2,"type":"event_msg","payload":{"type":"token_count","info":{"model_context_window":200000,"last_token_usage":{"total_tokens":42000},"total_token_usage":{"total_tokens":999999}}}}""",
            """{"timestamp":"2026-11-27T05:15:12.003Z","ordinal":3,"type":"event_msg","payload":{"type":"token_count","info":null}}"""
        ], ct);
        await using var peer = new NativeSourcePeer(_ => new DesktopThreadObservations(new DesktopSubscriptions(new DesktopIpcClient(new MissingDesktop(), TimeProvider.System), TimeProvider.System)), new NativeStoredContext(profile.Root));
        peer.Thread = JsonSerializer.SerializeToElement(new { id = "fixture", path, status = new { type = "notLoaded" } });
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone();
        using var client = phone;
        using var response = await client.GetAsync("/v1/threads/fixture/status", ct);
        response.EnsureSuccessStatusCode();
        var page = (await response.Content.ReadFromJsonAsync<SessionStatusPage>(cancellationToken: ct))!;
        Assert.Equal(42000, page.Context.UsedTokens);
        Assert.Equal(200000, page.Context.ContextWindow);
        Assert.Equal(158000, page.Context.RemainingTokens);
        Assert.Equal(DateTimeOffset.Parse("2026-11-27T05:15:12.002Z").ToUnixTimeMilliseconds(), page.Context.SavedAt);
        Assert.Equal(25, page.Limits.Single().Primary!.RemainingPercent);
        Assert.All(peer.Stream.Methods, method => Assert.Contains(method, new[] { "initialize", "initialized", "account/read", "thread/read", "account/rateLimits/read" }));
    }

    [Theory]
    [InlineData("header-mismatch")]
    [InlineData("basename-mismatch")]
    [InlineData("outside-storage")]
    [InlineData("compacted")]
    [InlineData("thread_rolled_back")]
    [InlineData("incomplete-measurement")]
    public async Task StoredContextRejectsUnrelatedOrInvalidatedMeasurements(string change)
    {
        var ct = TestContext.Current.CancellationToken;
        using var profile = new TestDirectory();
        var root = Path.Combine(profile.Root, change == "outside-storage" ? "outside" : "archived_sessions");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, change == "basename-mismatch" ? "rollout-other.jsonl" : "rollout-fixture.jsonl");
        var headerId = change == "header-mismatch" ? "other" : "fixture";
        var terminator = change switch
        {
            "compacted" => """{"type":"compacted","payload":{}}""",
            "thread_rolled_back" => """{"type":"event_msg","payload":{"type":"thread_rolled_back"}}""",
            "incomplete-measurement" => """{"type":"event_msg","payload":{"type":"token_count","info":{"model_context_window":200000}}}""",
            _ => """{"type":"event_msg","payload":{"type":"task_complete"}}"""
        };
        await File.WriteAllLinesAsync(path, [
            "{\"type\":\"session_meta\",\"payload\":{\"id\":\"" + headerId + "\"}}",
            """{"timestamp":"2026-11-27T05:15:12.002Z","type":"event_msg","payload":{"type":"token_count","info":{"model_context_window":200000,"last_token_usage":{"total_tokens":42000}}}}""",
            terminator
        ], ct);
        var thread = JsonSerializer.SerializeToElement(new { id = "fixture", path });
        Assert.Null(await new NativeStoredContext(profile.Root).ReadAsync("fixture", thread, ct));
    }

    [Fact(Timeout = 30000)]
    public async Task SessionObservationCachesAreBoundedAndOldSourceAdmissionIsRejected()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new NativeSourcePeer(); var epoch = await peer.Source.IdentityAsync(ct); var scope = peer.Context.Capture(epoch);
        for (var index = 0; index < 64; index++)
        {
            var id = "fixture_" + index; peer.Observations.Track(new(id, "Synthetic", 1, "unknown", false, null), scope.Version);
            await peer.PublishUsageAsync(JsonSerializer.SerializeToElement(new { modelContextWindow = 1000, last = new { totalTokens = index } }), id);
        }
        Assert.Equal(32, peer.Observations.Observed().Length);
        Assert.Null(await peer.Observations.ContextAsync(new("fixture_63", "Synthetic", 1, "unknown", false, null), scope.Version, ct));
        peer.AccountId = "workspace-two"; await peer.Source.IdentityAsync(ct); Assert.Empty(peer.Observations.Observed());
        Assert.Equal("source_changed", Assert.Throws<ApiFault>(() => peer.Observations.Track(new("old", "Stale", 1, "unknown", false, null), scope.Version)).Code);
        await peer.Rpc.ReadAsync("account/read", new { refreshToken = false }, ct); Assert.Empty(peer.Observations.Observed());
    }

    [Fact(Timeout = 30000)]
    public async Task StatusRejectsInvalidOrOversizedMetadataAndExcludesPrivateNativeFields()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new NativeSourcePeer(); var epoch = await peer.Source.IdentityAsync(ct);
        foreach (var thread in new[] { new { id = "other", privateNative = "private-native-only" }, new { id = "fixture", privateNative = new string('x', 1048576) } })
        {
            peer.Thread = JsonSerializer.SerializeToElement(thread);
            Assert.Equal("subagent_source_invalid", (await Assert.ThrowsAsync<ApiFault>(() => peer.Source.SessionStatusAsync("fixture", epoch, ct))).Code);
        }
        peer.Thread = JsonSerializer.SerializeToElement(new { id = "fixture", privateNative = "private-native-only" });
        peer.Rate = JsonSerializer.SerializeToElement(new { accountId = "workspace-one", privateNative = "private-native-only", rateLimits = new { primary = new { usedPercent = 25 } } });
        var page = await peer.Source.SessionStatusAsync("fixture", epoch, ct); var json = JsonSerializer.Serialize(page, ApiJson.Wire);
        Assert.DoesNotContain("private-native-only", json); Assert.DoesNotContain("workspace-one", json); Assert.Equal(75, page.Limits.Single().Primary!.RemainingPercent);
    }

    private sealed class InvalidStatusSource(bool oversize) : ISessionStatusSource
    {
        public Task<SessionStatusPage> SessionStatusAsync(string id, string epoch, CancellationToken ct) => Task.FromResult(new SessionStatusPage(1, oversize ? id : "another",
            new(null, null, null, null, null), [new("quota", oversize ? new string('x', 16384) : "Quota", null, null)], null, false, 1));
    }
    [Fact]
    public async Task StatusUseCaseEnforcesThreadIdentityAndTheBoundedResponseContract()
    {
        foreach (var oversize in new[] { false, true }) Assert.Equal("source_budget_exceeded", (await Assert.ThrowsAsync<ApiFault>(() => new SessionStatusQuery(new InvalidStatusSource(oversize)).ReadAsync("fixture", "synthetic", TestContext.Current.CancellationToken))).Code);
    }
}
