using System.Net;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Push;
using CodexMobile.Server.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

public sealed class PushDiagnosticsTests
{
    [Fact]
    public void PushDiagnosticHistoryIsBoundedHashedAndDetachedFromReaders()
    {
        var clock = new TestClock(); var diagnostics = new PushDiagnostics(clock);
        for (var index = 0; index < 140; index++)
            diagnostics.Record(PushDiagnosticStage.Admission, PushDiagnosticReason.ProofRefused, "PRIVATE_EVENT_" + index);
        var snapshot = diagnostics.Snapshot();
        Assert.Equal(128, snapshot.Capacity); Assert.Equal(128, snapshot.Events.Length);
        Assert.Equal(140, snapshot.Counters["admission.proofRefused"]);
        Assert.Equal(PushProtocol.Digest("PRIVATE_EVENT_12"), snapshot.Events[0].EventHash);
        Assert.Equal(PushProtocol.Digest("PRIVATE_EVENT_139"), snapshot.Events[^1].EventHash);
        var serialized = JsonSerializer.Serialize(snapshot, ApiJson.Wire);
        Assert.DoesNotContain("PRIVATE_EVENT", serialized, StringComparison.Ordinal);
        Assert.All(snapshot.Events, row => Assert.Matches("^[a-f0-9]{64}$", row.EventHash!));
        snapshot.Events[0] = new(0, null, "modified", "modified");
        ((Dictionary<string, long>)snapshot.Counters)["admission.proofRefused"] = 0;
        diagnostics.Record((PushDiagnosticStage)999, PushDiagnosticReason.Admitted, "PRIVATE_INVALID");
        diagnostics.Record(PushDiagnosticStage.Admission, (PushDiagnosticReason)999, "PRIVATE_INVALID");
        var fresh = diagnostics.Snapshot();
        Assert.Equal(140, fresh.Counters["admission.proofRefused"]);
        Assert.Equal(PushProtocol.Digest("PRIVATE_EVENT_12"), fresh.Events[0].EventHash);
    }

    [Fact]
    public async Task ConcurrentPushDiagnosticsKeepExactCountersAndBoundedSnapshots()
    {
        var diagnostics = new PushDiagnostics(TimeProvider.System);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (var index = 0; index < 1000; index++)
            {
                diagnostics.Record(PushDiagnosticStage.Relay, PushDiagnosticReason.Retry, "PRIVATE_EVENT_" + worker + "_" + index);
                Assert.InRange(diagnostics.Snapshot().Events.Length, 1, PushDiagnostics.Capacity);
            }
        }, TestContext.Current.CancellationToken)));
        var snapshot = diagnostics.Snapshot();
        Assert.Equal(8000, snapshot.Counters["relay.retry"]); Assert.Equal(128, snapshot.Events.Length);
    }

    private sealed class Source : ICodexSource
    {
        internal bool Available = true;
        internal int Reads;
        public Capabilities Capabilities => new();
        public SourceHealth Health => new(Available ? "ready" : "waiting", Available ? null : "codex_unavailable");
        public Task<string> IdentityAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref Reads);
            if (!Available) throw new ApiFault(503, "codex_unavailable", "Synthetic source unavailable.", true);
            return Task.FromResult("synthetic-source");
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact(Timeout = 30000)]
    public async Task PushDiagnosticsRequireLoopbackPcAuthorityAndRemainAvailableWithoutSourceReads()
    {
        var ct = TestContext.Current.CancellationToken; var source = new Source();
        await using var server = new ServerFixture { OverrideSource = source,
            MobileListener = new() { Address = "192.0.2.11", AllowedPeers = ["192.0.2.1"] } };
        server.UseRealHttp(); using var pc = server.Pc(); using var anonymous = server.CreateClient();
        var (paired, _) = await server.Phone(); using var phone = paired;
        var diagnostics = server.Services.GetRequiredService<PushDiagnostics>();
        diagnostics.Record(PushDiagnosticStage.Admission, PushDiagnosticReason.Admitted, "PRIVATE_EVENT_FOR_DIAGNOSTICS");
        source.Available = false; var before = source.Reads;
        using var denied = await anonymous.GetAsync("/internal/push", ct); Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var phoneDenied = await phone.GetAsync("/internal/push", ct); Assert.Equal(HttpStatusCode.Unauthorized, phoneDenied.StatusCode);
        using var remote = server.Pc(); remote.DefaultRequestHeaders.Add("x-fixture-remote", "true"); remote.DefaultRequestHeaders.Add("x-forwarded-for", "127.0.0.1");
        using var forged = await remote.GetAsync("/internal/push", ct); Assert.Equal(HttpStatusCode.Unauthorized, forged.StatusCode);
        using var lan = server.Pc(); lan.DefaultRequestHeaders.Add("x-fixture-lan", "true"); lan.DefaultRequestHeaders.Add("x-fixture-remote", "true");
        using var hidden = await lan.GetAsync("/internal/push", ct); Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var duplicated = server.Pc(); duplicated.DefaultRequestHeaders.Add("x-pc-admin", server.Services.GetRequiredService<ServerLifetime>().AdminToken);
        using var duplicateDenied = await duplicated.GetAsync("/internal/push", ct); Assert.Equal(HttpStatusCode.Unauthorized, duplicateDenied.StatusCode);
        pc.DefaultRequestHeaders.Authorization = new("Bearer", "synthetic-stale-access");
        using var response = await pc.GetAsync("/internal/push", ct); response.EnsureSuccessStatusCode();
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var text = await response.Content.ReadAsStringAsync(ct); using var body = JsonDocument.Parse(text);
        Assert.Equal(1, body.RootElement.GetProperty("apiVersion").GetInt32());
        var push = body.RootElement.GetProperty("push"); Assert.Equal(128, push.GetProperty("capacity").GetInt32());
        Assert.Equal(PushProtocol.Digest("PRIVATE_EVENT_FOR_DIAGNOSTICS"), push.GetProperty("events")[0].GetProperty("eventHash").GetString());
        Assert.DoesNotContain("PRIVATE_EVENT_FOR_DIAGNOSTICS", text, StringComparison.Ordinal);
        Assert.Equal(before, source.Reads);
    }
}
