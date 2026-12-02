using System.Net;
using System.Net.Http.Json;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Codex;
using CodexMobile.Core.History;
using CodexMobile.Core.Storage;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Server.Hosting;
using CodexMobile.Server.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace CodexMobile.Tests;

public sealed class DiagnosticsTests
{
    private sealed class HoldingReader(StorageIndexes value) : IStorageIndexesReader
    {
        internal TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<StorageIndexes> ReadAsync(CancellationToken ct = default) { Entered.TrySetResult(); await Release.Task; return value; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class Space : IStorageSpaceProbe
    { public Task<BigInteger> AvailableBytesAsync(CancellationToken ct = default) => Task.FromResult(BigInteger.One << 60); }
    private sealed class Source(LazyHistoryPeer peer, Capabilities capabilities, SourceMetrics metrics) : ICodexSource, ISourceSnapshotProvider, ISourceDiagnostics, IHistorySource, ITimelineSource
    {
        internal TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Available = true;
        internal Func<CancellationToken, Task<string>>? Identity { get; set; }
        public Capabilities Capabilities => capabilities;
        public SourceMetrics Metrics => metrics;
        public SourceHealth Health => new(Available ? "ready" : "waiting", Available ? null : "codex_unavailable");
        public Task<string> IdentityAsync(CancellationToken ct) => !Available ? Task.FromException<string>(new ApiFault(503, "codex_unavailable", "Synthetic outage")) : Identity?.Invoke(ct) ?? peer.IdentityAsync(ct);
        public SourceSnapshot CaptureSnapshot(string epoch) => peer.CaptureSnapshot(epoch);
        public Task<HistoryPage> HistoryAsync(string id, string epoch, string? cursor, bool summaryOnly, CancellationToken ct) => peer.HistoryAsync(id, epoch, cursor, summaryOnly, ct);
        public Task<TimelinePage> EventsAsync(string id, string turn, string epoch, string? cursor, CancellationToken ct) => peer.EventsAsync(id, turn, epoch, cursor, ct);
        public ValueTask DisposeAsync() { Stopped.TrySetResult(); return ValueTask.CompletedTask; }
    }
    private static async Task<JsonDocument> Corpus(CancellationToken ct) => JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!, "diagnostics-cases.json"), ct));
    private static void Configure(IServiceCollection services, TimeProvider clock)
    { services.RemoveAll<TimeProvider>(); services.AddSingleton(clock); services.RemoveAll<StorageCapacity>(); services.AddSingleton(new StorageCapacity(new Space(), 0)); }
    private static async Task Seed(JsonElement corpus, string home, CancellationToken ct)
    { Directory.CreateDirectory(home); foreach (var row in corpus.GetProperty("states").EnumerateObject()) await File.WriteAllBytesAsync(Path.Combine(home, row.Name), Convert.FromBase64String(row.Value.GetString()!), ct); }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DiagnosticsRechecksRevocationAndSameAccountReconnectAfterStorageObservation(bool revoke)
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct);
        var storage = JsonSerializer.Deserialize<StorageSnapshot>(corpus.RootElement.GetProperty("diagnostics").GetProperty("body").GetProperty("storage"), ApiJson.Wire)!;
        var reader = new HoldingReader(new(storage.ObservedAt, storage.Journals, storage.Uploads, storage.QueueClaims));
        var peer = new LazyHistoryPeer(); var source = new Source(peer, new(), new(0, 0, 0, 0));
        await using var fixture = new ServerFixture { OverrideSource = source, ConfigureServices = services => { Configure(services, peer.Clock); services.RemoveAll<IStorageIndexesReader>(); services.AddSingleton<IStorageIndexesReader>(reader); } };
        try
        {
            var (phone, session) = await fixture.Phone(); using var client = phone;
            var response = client.GetAsync("/v1/diagnostics", ct); await reader.Entered.Task.WaitAsync(ct);
            if (revoke) await fixture.Services.GetRequiredService<CodexMobile.Core.Authorization.DeviceAuthorization>().RevokeAsync(session.DeviceId, ct); else peer.Version++;
            reader.Release.TrySetResult(); using var rejected = await response;
            Assert.Equal(revoke ? HttpStatusCode.Unauthorized : HttpStatusCode.Conflict, rejected.StatusCode);
            using var body = JsonDocument.Parse(await rejected.Content.ReadAsByteArrayAsync(ct));
            Assert.Equal(revoke ? "device_revoked" : "source_changed", body.RootElement.GetProperty("error").GetString());
            Assert.False(body.RootElement.TryGetProperty("storage", out _)); Assert.False(body.RootElement.TryGetProperty("source", out _));
        }
        finally { reader.Release.TrySetResult(); }
    }

    [Fact(Timeout = 30000)]
    public async Task ShutdownClosesReadinessAdmissionAndKeepsItsSourceAndStateLeaseUntilTheOwnedProbeFinishes()
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer(); var source = new Source(peer, new(), new(0, 0, 0, 0));
        using var home = new TestDirectory();
        await using var fixture = new ServerFixture { OverrideSource = source, StateDirectory = home.Root, ConfigureServices = services => Configure(services, peer.Clock) };
        var (phone, _) = await fixture.Phone(); phone.Dispose(); using var pc = fixture.Pc();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration registration = default;
        source.Identity = token => { registration = token.Register(() => stopping.TrySetResult()); entered.TrySetResult(); return release.Task; };
        try
        {
            using var waiter = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var first = pc.GetAsync("/internal/readiness", waiter.Token); await entered.Task.WaitAsync(ct); waiter.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            var stop = fixture.Services.GetRequiredService<ServerLifetime>().StopAsync(ct);
            await Task.WhenAny(stop, stopping.Task).WaitAsync(ct);
            Assert.True(stopping.Task.IsCompleted); Assert.False(stop.IsCompleted); Assert.False(source.Stopped.Task.IsCompleted);
            await Assert.ThrowsAsync<ApiFault>(() => fixture.Services.GetRequiredService<ReadinessProbe>().ReadAsync(ct));
            await Assert.ThrowsAsync<IOException>(() => StateLease.AcquireAsync(home.Root, 17901, ct));
            release.TrySetResult(peer.Epoch); await stop.WaitAsync(ct); Assert.True(source.Stopped.Task.IsCompleted);
        }
        finally { release.TrySetResult(peer.Epoch); registration.Dispose(); }
    }

    [Fact(Timeout = 30000)]
    public async Task ReadinessSharesItsProbeAfterAnHttpWaiterCancelsWithoutCancellingTheUnderlyingSourceRead()
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer(); var source = new Source(peer, new(), new(0, 0, 0, 0));
        await using var fixture = new ServerFixture { OverrideSource = source, ConfigureServices = services => Configure(services, peer.Clock) };
        var (phone, _) = await fixture.Phone(); phone.Dispose(); using var pc = fixture.Pc();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0; CancellationToken ownedToken = default;
        source.Identity = token => { ownedToken = token; Interlocked.Increment(ref calls); entered.TrySetResult(); return release.Task; };
        try
        {
            using var waiter = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var first = pc.GetAsync("/internal/readiness", waiter.Token); await entered.Task.WaitAsync(ct);
            waiter.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            Assert.False(ownedToken.IsCancellationRequested);
            var second = fixture.Services.GetRequiredService<ReadinessProbe>().ReadAsync(ct); Assert.Equal(1, calls);
            release.TrySetResult(peer.Epoch); var page = await second;
            Assert.Equal("ready", page.Source); Assert.False(page.Ready); Assert.Equal(1, calls);
        }
        finally { release.TrySetResult(peer.Epoch); }
    }

    [Fact(Timeout = 30000)]
    public async Task DiagnosticsExposeRealGroupCacheAndConditionalHttpCountersWithoutLoadingClosedBodies()
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer();
        var source = new Source(peer, new() { Timeline = true }, new(0, 0, 0, 0));
        await using var fixture = new ServerFixture { OverrideSource = source, ConfigureServices = services => Configure(services, peer.Clock) };
        var (phone, _) = await fixture.Phone(); using var client = phone;
        using var first = await client.GetAsync("/v1/threads/chat/turns?view=desktop", ct); first.EnsureSuccessStatusCode();
        var page = (await first.Content.ReadFromJsonAsync<HistoryPage>(ApiJson.Wire, ct))!;
        Assert.DoesNotContain("Private tool detail", await first.Content.ReadAsStringAsync(ct));
        using var conditional = new HttpRequestMessage(HttpMethod.Get, "/v1/threads/chat/turns?view=desktop"); conditional.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var unchanged = await client.SendAsync(conditional, ct); Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode); Assert.Empty(await unchanged.Content.ReadAsByteArrayAsync(ct));
        var group = page.Turns[0].Outline!.Events.First(row => row.Kind == "group").Id;
        using var details = await client.GetAsync("/v1/threads/chat/turns/turn/groups/" + group, ct); details.EnsureSuccessStatusCode();
        await fixture.Services.GetRequiredService<LazyHistoryIndex>().TailAsync("chat", peer.Epoch, ct);
        var before = fixture.Services.GetRequiredService<HttpMetrics>().Snapshot;
        var diagnostics = (await client.GetFromJsonAsync<DiagnosticsPage>("/v1/diagnostics", ApiJson.Wire, ct))!;
        Assert.Equal(new GroupedHistoryMetrics(1, 1, 1, 2), diagnostics.GroupedHistory);
        Assert.Equal(1, diagnostics.Cache.Entries); Assert.True(diagnostics.Cache.Bytes > 0); Assert.Equal(1, peer.EventCalls);
        Assert.Equal(1, diagnostics.Mobile.NotModified); Assert.Equal(before.Requests + 1, diagnostics.Mobile.Requests); Assert.Equal(before.ResponseBytes, diagnostics.Mobile.ResponseBytes);
    }

    [Fact]
    public async Task HttpMetricsCountIncrementalStreamAndPipeWritesWithoutDisposingOrBufferingTheBorrowedResponse()
    {
        var ct = TestContext.Current.CancellationToken; using var destination = new MemoryStream();
        var http = new DefaultHttpContext(); http.Response.Body = destination; var metrics = new HttpMetrics();
        var payload = new byte[16384];
        var middleware = new HttpMetricsMiddleware(async context =>
        {
            for (var n = 0; n < 16; n++)
            {
                await context.Response.Body.WriteAsync(payload.AsMemory(), ct);
                Assert.Equal((n + 1L) * payload.Length, metrics.Snapshot.ResponseBytes);
            }
            await context.Response.BodyWriter.WriteAsync(payload, ct); await context.Response.CompleteAsync();
        });
        await middleware.InvokeAsync(http, metrics);
        Assert.Same(destination, http.Response.Body); Assert.True(destination.CanWrite);
        Assert.Equal(17L * payload.Length, destination.Length); Assert.Equal(destination.Length, metrics.Snapshot.ResponseBytes); Assert.Equal(1, metrics.Snapshot.Requests);
        await new HttpMetricsMiddleware(context => { context.Response.StatusCode = 304; return Task.CompletedTask; }).InvokeAsync(http, metrics);
        Assert.Equal(1, metrics.Snapshot.NotModified); Assert.Equal(2, metrics.Snapshot.Requests);
    }

    [Fact(Timeout = 30000)]
    public async Task DiagnosticsEnvelopeMatchesActualLegacyWithoutChangingPrivateIndexes()
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); var expected = corpus.RootElement.GetProperty("diagnostics");
        using var home = new TestDirectory(); await Seed(corpus.RootElement, home.Root, ct); var peer = new LazyHistoryPeer();
        // The legacy metadata worker has its own clock. Replay its observation
        // instant through the C# provider rather than dropping timestamp checks.
        peer.Clock.Elapsed = expected.GetProperty("body").GetProperty("storage").GetProperty("observedAt").GetInt64() - peer.Clock.GetUtcNow().ToUnixTimeMilliseconds();
        var source = new Source(peer, JsonSerializer.Deserialize<Capabilities>(expected.GetProperty("body").GetProperty("capabilities"), ApiJson.Wire)!, JsonSerializer.Deserialize<SourceMetrics>(expected.GetProperty("body").GetProperty("source"), ApiJson.Wire)!);
        await using var fixture = new ServerFixture { OverrideSource = source, StateDirectory = home.Root, ConfigureServices = services => Configure(services, peer.Clock) };
        fixture.UseRealHttp();
        var (phone, _) = await fixture.Phone(); using var client = phone;
        var metrics = fixture.Services.GetRequiredService<HttpMetrics>(); var before = metrics.Snapshot;
        using var response = await client.GetAsync("/v1/diagnostics", ct); Assert.Equal(expected.GetProperty("status").GetInt32(), (int)response.StatusCode);
        var bytes = await response.Content.ReadAsByteArrayAsync(ct); var page = JsonSerializer.Deserialize<DiagnosticsPage>(bytes, ApiJson.Wire)!;
        var normalized = page with { Mobile = new(page.Mobile.Requests - before.Requests, page.Mobile.ResponseBytes - before.ResponseBytes, page.Mobile.NotModified - before.NotModified) };
        var expectedBody = JsonNode.Parse(expected.GetProperty("body").GetRawText())!.AsObject();
        var expectedCapabilities = expectedBody["capabilities"]!.AsObject();
        foreach (var retired in new[] { "voice", "historyGroups", "activeHistoryGroups", "ownerModeInheritance", "sharedQueue", "historyPaging", "passkeys", "events", "liveActivity", "queueEditing", "activityCoverage" }) expectedCapabilities.Remove(retired);
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(expectedBody, ApiJson.Wire), JsonSerializer.SerializeToElement(normalized, ApiJson.Wire)), JsonSerializer.Serialize(normalized, ApiJson.Wire));
        Assert.Equal(before.ResponseBytes + bytes.Length, metrics.Snapshot.ResponseBytes); Assert.Equal(0, peer.HistoryCalls); Assert.Equal(0, peer.EventCalls);
        using var retiredEvents = await client.GetAsync("/v1/events", ct); Assert.Equal(HttpStatusCode.NotFound, retiredEvents.StatusCode);
        foreach (var row in corpus.RootElement.GetProperty("states").EnumerateObject()) Assert.Equal(Convert.FromBase64String(row.Value.GetString()!), await File.ReadAllBytesAsync(Path.Combine(home.Root, row.Name), ct));
        using var anonymous = fixture.CreateClient(); Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/v1/diagnostics", ct)).StatusCode);
    }

    [Fact(Timeout = 30000)]
    public async Task ProductionReadinessCannotReportReadyAfterCommandAuthorityClosesBeforeProbeDisposal()
    {
        var ct = TestContext.Current.CancellationToken; using var home = new TestDirectory(); using var other = new TestDirectory();
        var peer = new LazyHistoryPeer(); var source = new Source(peer, new(), new(0, 0, 0, 0));
        var settings = new ServerSettings { DeploymentMode = ServerDeploymentMode.Production, ProductionTarget = new(home.Root, 17900),
            StateDirectory = home.Root, Port = 17900, Maintenance = false, ProtectedStateDirectories = [home.Root, other.Root] }; settings.Validate();
        await using var fixture = new ServerFixture { OverrideSource = source, StateDirectory = home.Root, ConfigureServices = services =>
        { Configure(services, peer.Clock); services.RemoveAll<ServerSettings>(); services.AddSingleton(settings); } };
        var (phone, _) = await fixture.Phone(); phone.Dispose(); using var pc = fixture.Pc();
        Assert.Equal(HttpStatusCode.OK, (await pc.GetAsync("/internal/readiness", ct)).StatusCode);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.Identity = _ => { entered.TrySetResult(); return release.Task; };
        try
        {
            var pending = pc.GetAsync("/internal/readiness", ct); await entered.Task.WaitAsync(ct);
            var runtime = fixture.Services.GetRequiredService<CodexMobile.Core.Commands.CommandRuntime>(); runtime.Close();
            Assert.Equal("server_closing", Assert.Throws<ApiFault>(runtime.RequireOpen).Code);
            release.TrySetResult(peer.Epoch); using var response = await pending;
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var result = (await response.Content.ReadFromJsonAsync<ReadinessReport>(ApiJson.Wire, ct))!;
            Assert.False(result.Ready); Assert.Equal("ready", result.Source); Assert.Equal("ready", result.Storage);
        }
        finally { release.TrySetResult(peer.Epoch); }
    }

    [Fact(Timeout = 30000)]
    public async Task ProductionReadinessMatchesActualLegacyStatusAndBodyWithoutClaimingMigrationCompletion()
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); using var home = new TestDirectory(); using var other = new TestDirectory();
        await Seed(corpus.RootElement, home.Root, ct);
        var peer = new LazyHistoryPeer(); var source = new Source(peer, new(), new(0, 0, 0, 0));
        var settings = new ServerSettings { DeploymentMode = ServerDeploymentMode.Production, ProductionTarget = new(home.Root, 17900),
            StateDirectory = home.Root, Port = 17900, Maintenance = false, ProtectedStateDirectories = [home.Root, other.Root] }; settings.Validate();
        await using var fixture = new ServerFixture { OverrideSource = source, StateDirectory = home.Root, ConfigureServices = services =>
        { Configure(services, peer.Clock); services.RemoveAll<ServerSettings>(); services.AddSingleton(settings); } };
        fixture.UseRealHttp(); var (phone, _) = await fixture.Phone(); phone.Dispose(); using var pc = fixture.Pc();
        foreach (var row in corpus.RootElement.GetProperty("readiness").EnumerateArray())
        {
            var condition = row.GetProperty("condition").GetString(); source.Available = condition != "unavailable"; peer.Epoch = condition == "changed" ? "changed-source" : "synthetic-source";
            if (condition == "corrupt-index") await File.WriteAllTextAsync(Path.Combine(home.Root, "operations.json"), "[]", ct);
            using var response = await pc.GetAsync("/internal/readiness", ct);
            Assert.Equal(row.GetProperty("status").GetInt32(), (int)response.StatusCode);
            using var actual = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            Assert.False(actual.RootElement.TryGetProperty("migration", out _));
            Assert.True(JsonElement.DeepEquals(row.GetProperty("body"), actual.RootElement), actual.RootElement.GetRawText());
        }
    }

    [Fact(Timeout = 30000)]
    public async Task PcReadinessMatchesActualSourceAndIndexFailuresWhilePreservingTheIncompleteMigrationGate()
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); using var home = new TestDirectory(); await Seed(corpus.RootElement, home.Root, ct);
        var peer = new LazyHistoryPeer(); var source = new Source(peer, new(), new(0, 0, 0, 0));
        await using var fixture = new ServerFixture { OverrideSource = source, StateDirectory = home.Root, ConfigureServices = services => Configure(services, peer.Clock) };
        fixture.UseRealHttp();
        var (phone, _) = await fixture.Phone(); phone.Dispose(); using var pc = fixture.Pc();
        foreach (var row in corpus.RootElement.GetProperty("readiness").EnumerateArray())
        {
            var condition = row.GetProperty("condition").GetString(); source.Available = condition != "unavailable"; peer.Epoch = condition == "changed" ? "changed-source" : "synthetic-source";
            if (condition == "corrupt-index") await File.WriteAllTextAsync(Path.Combine(home.Root, "operations.json"), "[]", ct);
            using var response = await pc.GetAsync("/internal/readiness", ct); Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            var result = (await response.Content.ReadFromJsonAsync<ReadinessReport>(ApiJson.Wire, ct))!; var expected = row.GetProperty("body");
            Assert.False(result.Ready); Assert.Equal("incomplete", result.Migration); Assert.Equal(expected.GetProperty("source").GetString(), result.Source); Assert.Equal(expected.GetProperty("storage").GetString(), result.Storage);
            Assert.Equal(expected.GetProperty("storageScope").GetString(), result.StorageScope); Assert.Equal(expected.GetProperty("connection").GetProperty("phase").GetString(), result.Connection.Phase);
            Assert.All(result.BackgroundFailures.Values, count => Assert.Equal(0, count));
        }
        using var anonymous = fixture.CreateClient(); Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/internal/readiness", ct)).StatusCode);
    }

    [Fact(Timeout = 30000)]
    public async Task IpcMetricsCountActualFramedBytesWhileSelectiveProjectionDoesNotRetainPrivatePayloads()
    {
        var ct = TestContext.Current.CancellationToken; var stream = new FixtureDesktopStream { AutoInitialize = false };
        var factory = new FixtureDesktopFactory { Create = () => stream };
        await using var client = new DesktopIpcClient(factory, new AccountClock());
        var starting = client.StartAsync(ct); var request = await stream.Next("initialize", ct);
        var reply = JsonSerializer.Serialize(new { type = "response", requestId = request["requestId"]!.GetValue<string>(), method = "initialize", resultType = "success", result = new { clientId = "metric-observer" }, privateOpaquePayload = new string('x', 600000) }, ApiJson.Wire);
        stream.Feed(reply); await starting;
        while (client.Traffic.ProjectionPeakBytes == 0) { ct.ThrowIfCancellationRequested(); await Task.Yield(); }
        Assert.Equal(4L + Encoding.UTF8.GetByteCount(reply), client.Traffic.Bytes);
        Assert.InRange(client.Traffic.ProjectionPeakBytes, 1, 4096);
    }

    [Fact(Timeout = 30000)]
    public async Task RpcMetricsCountOnlyAdmittedRequestsAndOneMatchedReplyIncludingItsMeasuredTime()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new NativeSourcePeer(); await peer.Source.IdentityAsync(ct);
        var before = peer.Rpc.Metrics; var replyBytes = 0;
        peer.ExtraSend = (stream, request) =>
        {
            var body = new { data = Array.Empty<object>(), nextCursor = (string?)null };
            replyBytes = JsonSerializer.SerializeToUtf8Bytes(new { id = request.GetProperty("id").GetInt64(), result = body }, ApiJson.Wire).Length;
            peer.Clock.Now += TimeSpan.FromMilliseconds(200);
            stream.Feed("{\"method\":\"thread/tokenUsage/updated\",\"params\":{\"threadId\":\"PRIVATE_METRIC_SENTINEL\"}}");
            stream.Feed("{\"id\":999999,\"result\":{\"PRIVATE_METRIC_SENTINEL\":true}}");
            stream.Reply(request, body); stream.Reply(request, body);
        };
        await peer.Rpc.ReadAsync("thread/list", new { }, ct); var after = peer.Rpc.Metrics;
        Assert.Equal(before.Reads + 1, after.Reads); Assert.Equal(before.RpcBytes + replyBytes, after.RpcBytes); Assert.Equal(before.RpcMs + 200, after.RpcMs);
        await Assert.ThrowsAsync<ApiFault>(() => peer.Rpc.ReadAsync("turn/start", new { }, ct)); Assert.Equal(after, peer.Rpc.Metrics);
        var wire = JsonSerializer.Serialize(peer.Source.Metrics, ApiJson.Wire); Assert.DoesNotContain("PRIVATE_METRIC_SENTINEL", wire); Assert.Equal(0, peer.Source.Metrics.IpcBytes);
    }
}
