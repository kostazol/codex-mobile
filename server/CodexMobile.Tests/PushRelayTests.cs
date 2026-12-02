using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Push;
using CodexMobile.Infrastructure.Push;
using CodexMobile.Server.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CodexMobile.Tests;

public sealed class PushRelayTests
{
    private sealed class Clock(long now) : TimeProvider { internal long Now = now; public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(Now); }
    private sealed class Home : IDisposable
    {
        internal readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "codex-mobile-relay-test-" + Guid.NewGuid());
        public Home() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, true);
    }
    private sealed class Sender : IPushTransport
    {
        internal readonly List<(string Token, IReadOnlyDictionary<string, string> Data)> Sent = [];
        internal PushDelivery Result = PushDelivery.Accepted;
        internal bool Unknown;
        internal Func<Task>? Wait;
        public async Task<PushDelivery> SendAsync(string token, IReadOnlyDictionary<string, string> data, CancellationToken ct)
        {
            lock (Sent) Sent.Add((token, data.ToDictionary()));
            if (Wait is not null) await Wait();
            if (Unknown) throw new IOException("SYNTHETIC_PRIVATE_UPSTREAM_ERROR");
            return Result;
        }
    }
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request); }
    private sealed class TimeoutClock : TimeProvider
    {
        internal readonly TaskCompletionSource<ITimer> Created = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal sealed class Timer(TimerCallback callback, object? state) : ITimer
        {
            internal void Fire() => callback(state);
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        { Assert.Equal(TimeSpan.FromSeconds(10), dueTime); var timer = new Timer(callback, state); Created.TrySetResult(timer); return timer; }
    }
    private sealed class WaitingBody(TaskCompletionSource entered) : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { entered.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, ct); return 0; }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException(); public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException(); public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
    private sealed class HeldSweep : IRelayStore
    {
        internal readonly TaskCompletionSource Entered = Signal();
        public async Task SweepAsync(long now, CancellationToken ct) { Entered.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
        public Task<long> IncrementRateAsync(string id, long expires, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> ReserveRequestAsync(string id, long expires, CancellationToken ct) => throw new NotSupportedException();
        public Task<RelayBinding?> BindingAsync(string id, string host, long cutoff, CancellationToken ct) => throw new NotSupportedException();
        public Task<long> BindingCountAsync(string host, CancellationToken ct) => throw new NotSupportedException();
        public Task SetChallengeAsync(string id, string host, string token, string proof, long expires, CancellationToken ct) => throw new NotSupportedException();
        public Task<RelayChallenge?> ChallengeAsync(string id, string host, long now, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> ConfirmAsync(string id, string host, string proof, long now, CancellationToken ct) => throw new NotSupportedException();
        public Task RemoveChallengeAsync(string id, string proof, CancellationToken ct) => throw new NotSupportedException();
        public Task RevokeAsync(string id, string host, CancellationToken ct) => throw new NotSupportedException();
        public Task<RelayDelivery?> DeliveryAsync(string id, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> ReserveDeliveryAsync(string id, string digest, long expires, CancellationToken ct) => throw new NotSupportedException();
        public Task RemoveBindingTokenAsync(string id, string token, CancellationToken ct) => throw new NotSupportedException();
        public Task RemoveDeliveryAsync(string id, CancellationToken ct) => throw new NotSupportedException();
        public Task AcceptDeliveryAsync(string id, CancellationToken ct) => throw new NotSupportedException();
        public Task TouchBindingAsync(string id, string token, long now, CancellationToken ct) => throw new NotSupportedException();
    }
    private static string CorpusDirectory => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
    private static Task<JsonDocument> Corpus() => ReadCorpus();
    private static async Task<JsonDocument> ReadCorpus() => JsonDocument.Parse(await File.ReadAllBytesAsync(System.IO.Path.Combine(CorpusDirectory, "push-cases.json"), TestContext.Current.CancellationToken), new JsonDocumentOptions { MaxDepth = 4096 });
    private static ECDsa Key(JsonElement root) { var key = ECDsa.Create(); key.ImportFromPem(root.GetProperty("key").GetString()!); return key; }
    private static JsonNode? Node(JsonElement value) => LegacyJson.Own(value);
    private static Task<RelayResponse> Call(PushRelay relay, ECDsa key, Clock clock, string action, JsonNode? payload, string? request = null) =>
        Raw(relay, LegacyJson.Stringify(PushProtocol.Sign(key, action, payload, clock.Now, request)));
    private static Task<RelayResponse> Raw(PushRelay relay, string text, string method = "POST", string path = "/v1/push", bool origin = false, string? peer = "synthetic-peer", long? length = null) =>
        relay.HandleAsync(new(method, path, peer, origin, length, new MemoryStream(Encoding.UTF8.GetBytes(text))), TestContext.Current.CancellationToken);
    private static void Matches(JsonElement expected, JsonElement actual) => Assert.Equal(LegacyJson.Stringify(expected), LegacyJson.Stringify(actual));
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Theory]
    [InlineData("oauth-unavailable", false)]
    [InlineData("oauth-network", false)]
    [InlineData("oauth-malformed", false)]
    [InlineData("rejected-malformed", false)]
    [InlineData("rejected-config", false)]
    [InlineData("delivery-network", true)]
    [InlineData("delivery-malformed-success", true)]
    public async Task RelayRetriesKnownFcmNonDeliveryAndRetainsUnknownDispatch(string failure, bool uncertain)
    {
        using var home = new Home(); var clock = new Clock(1800000000000); using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var rsa = RSA.Create(2048);
        var account = JsonSerializer.Serialize(new { project_id = "test-project", client_email = "push@test-project.iam.gserviceaccount.com", private_key = rsa.ExportPkcs8PrivateKeyPem() });
        var failed = false; var deliveries = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.Host == "oauth2.googleapis.com")
            {
                if (!failed && failure.StartsWith("oauth-", StringComparison.Ordinal))
                {
                    failed = true;
                    if (failure == "oauth-network") throw new HttpRequestException("Synthetic private authorization connection loss.");
                    return Task.FromResult(new HttpResponseMessage(failure == "oauth-malformed" ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable) { Content = new StringContent(failure == "oauth-malformed" ? "not JSON" : "{}") });
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"access_token\":\"synthetic\",\"expires_in\":3600}") });
            }
            deliveries++;
            if (!failed)
            {
                failed = true;
                if (failure == "delivery-network") throw new HttpRequestException("Synthetic private dispatch connection loss.");
                var status = failure == "rejected-malformed" ? HttpStatusCode.ServiceUnavailable : failure == "rejected-config" ? HttpStatusCode.Forbidden : HttpStatusCode.OK;
                return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(failure == "rejected-config" ? "{}" : "not JSON") });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"name\":\"synthetic-message\"}") });
        }));
        using var sender = new FcmTransport(account, http, clock);
        await using var store = new SqliteRelayStore(home.Path); await using var relay = new PushRelay(store, sender, clock);
        var host = PushProtocol.Identity(PushProtocol.PublicKey(key)); var id = PushProtocol.Digest(host + ":phone");
        await store.SetChallengeAsync(id, host, new string('a', 100), "proof", clock.Now + 600000, TestContext.Current.CancellationToken);
        Assert.True(await store.ConfirmAsync(id, host, "proof", clock.Now, TestContext.Current.CancellationToken));
        var payload = new JsonObject { ["bindingId"] = id, ["eventId"] = "event", ["sealed"] = new string('A', 64) };
        Assert.Equal(503, (await Call(relay, key, clock, "send", payload)).Status);
        var retried = await Call(relay, key, clock, "send", payload);
        Assert.Equal(uncertain ? 202 : 200, retried.Status);
        Assert.Equal(uncertain ? "uncertain" : "accepted", retried.Body.GetProperty("delivery").GetString());
        var expectedDeliveries = failure.StartsWith("oauth-", StringComparison.Ordinal) || uncertain ? 1 : 2;
        Assert.Equal(expectedDeliveries, deliveries);
        Assert.Equal(uncertain ? "uncertain" : "accepted", (await Call(relay, key, clock, "send", payload)).Body.GetProperty("delivery").GetString());
        Assert.Equal(expectedDeliveries, deliveries);
    }

    [Fact]
    public async Task RelayExplicitUnregisteredTokenCanRenewAndDeliverTheSameRejectedEventOnce()
    {
        using var home = new Home(); var clock = new Clock(1800000000000); using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var sender = new Sender(); await using var store = new SqliteRelayStore(home.Path); await using var relay = new PushRelay(store, sender, clock);
        var registered = await Call(relay, key, clock, "register", new JsonObject { ["deviceId"] = "phone", ["token"] = new string('a', 100) });
        var id = registered.Body.GetProperty("bindingId").GetString()!;
        Assert.Equal(200, (await Call(relay, key, clock, "confirm", new JsonObject { ["bindingId"] = id, ["challenge"] = sender.Sent[^1].Data["challenge"] })).Status);
        var payload = new JsonObject { ["bindingId"] = id, ["eventId"] = "same-event", ["sealed"] = new string('A', 64) };
        sender.Result = PushDelivery.Invalid; Assert.Equal(410, (await Call(relay, key, clock, "send", payload)).Status);
        sender.Result = PushDelivery.Accepted;
        Assert.Equal(202, (await Call(relay, key, clock, "register", new JsonObject { ["deviceId"] = "phone", ["token"] = new string('b', 100) })).Status);
        Assert.Equal(200, (await Call(relay, key, clock, "confirm", new JsonObject { ["bindingId"] = id, ["challenge"] = sender.Sent[^1].Data["challenge"] })).Status);
        Assert.Equal(200, (await Call(relay, key, clock, "send", payload)).Status);
        Assert.Equal("accepted", (await Call(relay, key, clock, "send", payload)).Body.GetProperty("delivery").GetString());
        Assert.Equal(2, sender.Sent.Count(row => row.Data.GetValueOrDefault("kind") == "event"));
        Assert.Equal(new string('b', 100), sender.Sent[^1].Token);
    }

    [Fact]
    public async Task RelayTransferredFrozenLegacyDatabaseRetainsProofsRatesAndEveryDeliveryOutcomeWithoutDispatch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var store = new SqliteRelayStore(System.IO.Path.Combine(CorpusDirectory, "relay-transfer"));
        Assert.Equal("synthetic-token", (await store.BindingAsync("binding", "host", 0, ct))!.Token);
        var proof = await store.ChallengeAsync("challenge", "host", 1800000000000, ct);
        Assert.Equal("proof", proof!.Proof); Assert.Equal("synthetic-next-token", proof.Token);
        Assert.False(await store.ReserveRequestAsync("request", 1800000060000, ct));
        foreach (var (id, digest, state) in new[] { ("accepted", "digest-a", "accepted"), ("unknown", "digest-u", "uncertain"), ("future", "digest-f", "future-outcome") })
        {
            var receipt = await store.DeliveryAsync(id, ct); Assert.Equal(digest, receipt!.Digest); Assert.Equal(state, receipt.State);
            Assert.False(await store.ReserveDeliveryAsync(id, "must-not-replace", 1800000060000, ct));
        }
        Assert.Equal(9007199254740994L, await store.IncrementRateAsync("limit", long.MaxValue, ct));
        await store.SweepAsync(1800000000000, ct);
        Assert.Equal("uncertain", (await store.DeliveryAsync("unknown", ct))!.State);
    }
    [Fact]
    public async Task PublicPushSignaturesMatchActualLegacyWebCryptoIncludingJsJsonAndNestedPayloads()
    {
        using var corpus = await Corpus(); var root = corpus.RootElement; var now = root.GetProperty("now").GetInt64();
        foreach (var row in root.GetProperty("protocol").EnumerateArray())
        {
            using var input = JsonDocument.Parse(row.GetProperty("raw").GetString()!, new JsonDocumentOptions { MaxDepth = 4096 });
            Assert.Equal(row.GetProperty("host").ValueKind == JsonValueKind.Null ? null : row.GetProperty("host").GetString(), PushProtocol.Verify(input.RootElement, now)?.Host);
        }
        using var key = Key(root); Assert.Equal(root.GetProperty("host").GetString(), PushProtocol.Identity(PushProtocol.PublicKey(key)));
    }

    [Theory]
    [InlineData("lifecycle")]
    [InlineData("replay-expiry")]
    [InlineData("outcomes")]
    [InlineData("flood")]
    [InlineData("proof-replacement")]
    public async Task PublicRelayMatchesActualLegacyEnrollmentRotationReplayExpiryAndDeliveryReceipts(string name)
    {
        using var corpus = await Corpus(); var root = corpus.RootElement; using var key = Key(root); using var home = new Home();
        var clock = new Clock(root.GetProperty("now").GetInt64()); var sender = new Sender();
        await using var store = new SqliteRelayStore(home.Path); await using var relay = new PushRelay(store, sender, clock);
        var scenario = root.GetProperty("scenarios").EnumerateArray().Single(row => row.GetProperty("name").GetString() == name);
        string? proof = null, oldProof = null;
        foreach (var step in scenario.GetProperty("steps").EnumerateArray())
        {
            var action = step.GetProperty("action").GetString()!; var payload = (JsonObject)Node(step.GetProperty("payload"))!;
            if (payload["challenge"]?.GetValue<string>() == "$challenge") payload["challenge"] = proof;
            if (payload["challenge"]?.GetValue<string>() == "$oldChallenge") payload["challenge"] = oldProof;
            if (step.TryGetProperty("advance", out var advance)) clock.Now += advance.GetInt64();
            var outcome = step.TryGetProperty("outcome", out var result) ? result.GetString() : "accepted";
            sender.Unknown = outcome == "unknown"; sender.Result = outcome == "retry" ? PushDelivery.Retry : outcome == "invalid" ? PushDelivery.Invalid : PushDelivery.Accepted;
            var before = sender.Sent.Count;
            var response = await Call(relay, key, clock, action, payload, step.GetProperty("requestId").GetString());
            var expected = step.GetProperty("expected"); Assert.Equal(expected.GetProperty("status").GetInt32(), response.Status); Matches(expected.GetProperty("body"), response.Body);
            if (action == "register" && response.Status == 202) { oldProof = proof; proof = sender.Sent[^1].Data["challenge"]; }
            var sent = sender.Sent.Skip(before).Select(row => new { token = row.Token, data = row.Data.ToDictionary(pair => pair.Key, pair => pair.Key == "challenge" ? "$challenge" : pair.Value) }).ToArray();
            Matches(expected.GetProperty("sent"), JsonSerializer.SerializeToElement(sent, ApiJson.Wire));
        }
    }

    [Theory]
    [InlineData("accepted")]
    [InlineData("deep-auth")]
    [InlineData("deep-delivery")]
    [InlineData("authorization-redirect")]
    [InlineData("delivery-redirect")]
    [InlineData("authorization-refused")]
    [InlineData("explicit-retry")]
    [InlineData("invalid-token")]
    [InlineData("generic-not-invalid")]
    [InlineData("oversized")]
    [InlineData("malformed")]
    public async Task FcmFixedOriginsNarrowSignedJwtDataOnlyAndFailuresMatchActualLegacyTransport(string name)
    {
        using var corpus = await Corpus(); var root = corpus.RootElement; var row = root.GetProperty("fcm").EnumerateArray().Single(item => item.GetProperty("name").GetString() == name);
        var replies = row.GetProperty("replies").EnumerateArray().ToArray(); var calls = 0;
        using var rsa = RSA.Create(); rsa.ImportFromPem(root.GetProperty("account").GetProperty("private_key").GetString()!);
        using var http = new HttpClient(new Handler(async request =>
        {
            if (calls == 0)
            {
                Assert.Equal("https://oauth2.googleapis.com/token", request.RequestUri!.AbsoluteUri);
                var form = await request.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken);
                var fields = form.Split('&').Select(pair => pair.Split('=', 2)).ToDictionary(pair => Uri.UnescapeDataString(pair[0]), pair => Uri.UnescapeDataString(pair[1]));
                Assert.Equal("urn:ietf:params:oauth:grant-type:jwt-bearer", fields["grant_type"]);
                var jwt = fields["assertion"].Split('.'); Assert.True(rsa.VerifyData(Encoding.UTF8.GetBytes(jwt[0] + "." + jwt[1]), PushProtocol.Decode(jwt[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
                using var claim = JsonDocument.Parse(PushProtocol.Decode(jwt[1]));
                Assert.Equal("https://www.googleapis.com/auth/firebase.messaging", claim.RootElement.GetProperty("scope").GetString());
                Assert.Equal("https://oauth2.googleapis.com/token", claim.RootElement.GetProperty("aud").GetString());
                Assert.Equal(root.GetProperty("now").GetInt64() / 1000, claim.RootElement.GetProperty("iat").GetInt64());
                Assert.Equal(3600, claim.RootElement.GetProperty("exp").GetInt64() - claim.RootElement.GetProperty("iat").GetInt64());
            }
            else
            {
                Assert.Equal("https://fcm.googleapis.com/v1/projects/synthetic-project/messages:send", request.RequestUri!.AbsoluteUri);
                Assert.Equal("Bearer synthetic-access", request.Headers.Authorization!.ToString());
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken)); var message = body.RootElement.GetProperty("message");
                Assert.False(message.TryGetProperty("notification", out _)); Assert.Equal("3600s", message.GetProperty("android").GetProperty("ttl").GetString());
                Assert.Equal("HIGH", message.GetProperty("android").GetProperty("priority").GetString()); Assert.Equal("opaque", message.GetProperty("data").GetProperty("sealed").GetString());
            }
            var response = replies[calls++];
            var content = response.TryGetProperty("raw", out var raw) ? raw.GetString()! : new JsonObject(response.EnumerateObject().Where(pair => pair.Name != "status").Select(pair => new KeyValuePair<string, JsonNode?>(pair.Name, Node(pair.Value)))) .ToJsonString();
            return new((HttpStatusCode)(response.TryGetProperty("status", out var status) ? status.GetInt32() : 200)) { Content = new StringContent(content) };
        }));
        using var sender = new FcmTransport(root.GetProperty("account").GetRawText(), http, new Clock(root.GetProperty("now").GetInt64()));
        JsonElement actual;
        try { var result = await sender.SendAsync("synthetic-phone-token", new Dictionary<string, string> { ["kind"] = "event", ["sealed"] = "opaque" }, TestContext.Current.CancellationToken); actual = JsonSerializer.SerializeToElement(new { result = result.ToString().ToLowerInvariant() }); }
        catch (FcmFailure error)
        {
            if (name == "malformed") { Assert.Equal("authorization", error.Stage); Assert.Equal(0, error.Status); Assert.True(error.Rejected); Assert.IsAssignableFrom<JsonException>(error.InnerException); }
            actual = JsonSerializer.SerializeToElement(new { error = new { stage = error.Stage, status = error.Status } });
        }
        catch (Exception error) when (error is JsonException or InvalidDataException) { actual = JsonSerializer.SerializeToElement(new { error = "bounded_failure" }); }
        Matches(row.GetProperty("expected"), actual); Assert.Equal(row.GetProperty("calls").GetInt32(), calls);
    }

    [Fact]
    public async Task FcmCoalescesAuthorizationHonorsTokenExpiryAnd401AndTimesOutDuringBodyRead()
    {
        using var corpus = await Corpus(); var root = corpus.RootElement; var clock = new Clock(root.GetProperty("now").GetInt64());
        var entered = Signal(); var release = Signal(); var authorizations = 0; var deliveries = 0; var status = 200;
        using var http = new HttpClient(new Handler(async request =>
        {
            if (request.RequestUri!.Host == "oauth2.googleapis.com") { Interlocked.Increment(ref authorizations); entered.TrySetResult(); await release.Task; return new(HttpStatusCode.OK) { Content = new StringContent("{\"access_token\":\"synthetic-access\",\"expires_in\":3600}") }; }
            Interlocked.Increment(ref deliveries); return new((HttpStatusCode)status) { Content = new StringContent(status == 200 ? "{\"name\":\"synthetic\"}" : "{}") };
        }));
        using var sender = new FcmTransport(root.GetProperty("account").GetRawText(), http, clock);
        var data = new Dictionary<string, string> { ["kind"] = "enrollment" };
        var first = sender.SendAsync("synthetic", data, TestContext.Current.CancellationToken); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var second = sender.SendAsync("synthetic", data, TestContext.Current.CancellationToken); release.TrySetResult();
        Assert.All(await Task.WhenAll(first, second), value => Assert.Equal(PushDelivery.Accepted, value)); Assert.Equal(1, authorizations); Assert.Equal(2, deliveries);
        await sender.SendAsync("synthetic", data, TestContext.Current.CancellationToken); Assert.Equal(1, authorizations);
        clock.Now += 3540000; await sender.SendAsync("synthetic", data, TestContext.Current.CancellationToken); Assert.Equal(2, authorizations);
        status = 401; Assert.Equal(PushDelivery.Retry, await sender.SendAsync("synthetic", data, TestContext.Current.CancellationToken));
        status = 200; await sender.SendAsync("synthetic", data, TestContext.Current.CancellationToken); Assert.Equal(3, authorizations);
        var timeoutClock = new TimeoutClock(); var reading = Signal(); using var slowHttp = new HttpClient(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new WaitingBody(reading)) })));
        using var slow = new FcmTransport(root.GetProperty("account").GetRawText(), slowHttp, timeoutClock);
        var blocked = slow.SendAsync("synthetic", data, TestContext.Current.CancellationToken); var timer = (TimeoutClock.Timer)await timeoutClock.Created.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await reading.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken); timer.Fire();
        var timedOut = await Assert.ThrowsAsync<FcmFailure>(() => blocked); Assert.Equal("authorization", timedOut.Stage); Assert.Equal(0, timedOut.Status); Assert.True(timedOut.Rejected); Assert.IsAssignableFrom<OperationCanceledException>(timedOut.InnerException);
    }

    [Fact]
    public async Task RelayPreservesMaximumTokenAndCiphertextLengthsAndNestedInvalidPayloadResponse()
    {
        using var home = new Home(); var clock = new Clock(1800000000000); using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var store = new SqliteRelayStore(home.Path); var sender = new Sender(); await using var relay = new PushRelay(store, sender, clock);
        var registered = await Call(relay, key, clock, "register", new JsonObject { ["deviceId"] = "phone", ["token"] = new string('a', 2048) }); Assert.Equal(202, registered.Status);
        var id = registered.Body.GetProperty("bindingId").GetString()!;
        Assert.Equal(200, (await Call(relay, key, clock, "confirm", new JsonObject { ["bindingId"] = id, ["challenge"] = sender.Sent[^1].Data["challenge"] })).Status);
        Assert.Equal(200, (await Call(relay, key, clock, "send", new JsonObject { ["bindingId"] = id, ["eventId"] = "event", ["sealed"] = new string('A', 3000) })).Status);
        using var corpus = await Corpus(); var row = corpus.RootElement.GetProperty("protocol")[5]; clock.Now = corpus.RootElement.GetProperty("now").GetInt64();
        foreach (var index in new[] { 4, 5 })
        {
            var nested = await Raw(relay, corpus.RootElement.GetProperty("protocol")[index].GetProperty("raw").GetString()!); Assert.Equal(400, nested.Status); Assert.Equal("invalid_payload", nested.Body.GetProperty("error").GetString());
        }
    }

    [Fact]
    public async Task RelayReadsLegacySqliteAndLegacyReaderAcceptsCSharpSignaturesAndUncertainReceipts()
    {
        using var corpus = await Corpus(); var root = corpus.RootElement; using var key = Key(root); var now = root.GetProperty("now").GetInt64(); var host = root.GetProperty("host").GetString()!;
        using var home = new Home(); File.Copy(System.IO.Path.Combine(CorpusDirectory, "legacy-relay-proof-replacement", "push-relay.sqlite"), System.IO.Path.Combine(home.Path, "push-relay.sqlite"));
        var bindingId = PushProtocol.Digest(host + ":phone");
        await using (var legacy = new SqliteRelayStore(home.Path)) { var old = await legacy.BindingAsync(bindingId, host, now - 1, TestContext.Current.CancellationToken); Assert.NotNull(old); Assert.Equal(new string('b', 100), old.Token); }
        var destination = System.IO.Path.Combine(CorpusDirectory, "csharp-relay-state"); Directory.CreateDirectory(destination);
        await using (var store = new SqliteRelayStore(destination))
        {
            await store.SetChallengeAsync(bindingId, host, new string('a', 100), PushProtocol.Digest("proof"), now + 600000, TestContext.Current.CancellationToken);
            Assert.True(await store.ConfirmAsync(bindingId, host, PushProtocol.Digest("proof"), now, TestContext.Current.CancellationToken));
            Assert.True(await store.ReserveDeliveryAsync(PushProtocol.Digest(bindingId + ":uncertain"), PushProtocol.Digest(new string('A', 64)), now + 172800000, TestContext.Current.CancellationToken));
        }
        var envelopes = new[] { PushProtocol.Sign(key, "status", new JsonObject { ["bindingId"] = bindingId }, now), PushProtocol.Sign(key, "send", new JsonObject { ["bindingId"] = bindingId, ["eventId"] = "synthetic", ["sealed"] = new string('A', 64) }, now) };
        await File.WriteAllTextAsync(System.IO.Path.Combine(CorpusDirectory, "csharp-push.json"), JsonSerializer.Serialize(new { now, host, key = root.GetProperty("key").GetString(), bindingId, envelopes }, ApiJson.Wire), TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentRelayClaimsNeverDispatchDuplicatesOrAcceptConflictingCiphertext(bool conflict)
    {
        using var home = new Home(); var clock = new Clock(1800000000000); using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); var host = PushProtocol.Identity(PushProtocol.PublicKey(key)); var id = PushProtocol.Digest(host + ":phone");
        await using var store = new SqliteRelayStore(home.Path); var entered = Signal(); var release = Signal(); var sender = new Sender { Wait = async () => { entered.TrySetResult(); await release.Task; } }; await using var relay = new PushRelay(store, sender, clock);
        await store.SetChallengeAsync(id, host, new string('a', 100), "proof", clock.Now + 600000, TestContext.Current.CancellationToken); Assert.True(await store.ConfirmAsync(id, host, "proof", clock.Now, TestContext.Current.CancellationToken));
        var payload = new JsonObject { ["bindingId"] = id, ["eventId"] = "event", ["sealed"] = new string('A', 64) };
        var first = Call(relay, key, clock, "send", payload); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        payload["sealed"] = new string(conflict ? 'B' : 'A', 64); var second = await Call(relay, key, clock, "send", payload);
        Assert.Equal(conflict ? 409 : 202, second.Status); release.TrySetResult(); Assert.Equal(200, (await first).Status); Assert.Single(sender.Sent);
    }

    [Fact]
    public async Task RelayDrainRetainsUnknownReceiptAcrossReopenAndLateInvalidCannotRemoveReplacementToken()
    {
        using var home = new Home(); var clock = new Clock(1800000000000); using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); var host = PushProtocol.Identity(PushProtocol.PublicKey(key)); var id = PushProtocol.Digest(host + ":phone");
        var store = new SqliteRelayStore(home.Path); var entered = Signal(); var release = Signal(); var sender = new Sender { Unknown = true, Wait = async () => { entered.TrySetResult(); await release.Task; } }; var relay = new PushRelay(store, sender, clock);
        await store.SetChallengeAsync(id, host, new string('a', 100), "proof", clock.Now + 600000, TestContext.Current.CancellationToken); await store.ConfirmAsync(id, host, "proof", clock.Now, TestContext.Current.CancellationToken);
        var payload = new JsonObject { ["bindingId"] = id, ["eventId"] = "event", ["sealed"] = new string('A', 64) };
        var first = Call(relay, key, clock, "send", payload); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var drain = relay.DisposeAsync().AsTask(); Assert.False(drain.IsCompleted); Assert.Equal(503, (await Call(relay, key, clock, "status", new JsonObject { ["bindingId"] = id })).Status);
        release.TrySetResult(); Assert.Equal(503, (await first).Status); await drain; await store.DisposeAsync();
        await using var reopened = new SqliteRelayStore(home.Path); var nextSender = new Sender(); await using var next = new PushRelay(reopened, nextSender, clock);
        Assert.Equal("uncertain", (await Call(next, key, clock, "send", payload)).Body.GetProperty("delivery").GetString()); Assert.Empty(nextSender.Sent);
        var held = Signal(); var finished = Signal(); nextSender.Result = PushDelivery.Invalid; nextSender.Wait = async () => { held.TrySetResult(); await finished.Task; };
        payload["eventId"] = "replacement"; var invalid = Call(next, key, clock, "send", payload); await held.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await reopened.SetChallengeAsync(id, host, new string('b', 100), "new-proof", clock.Now + 600000, TestContext.Current.CancellationToken); await reopened.ConfirmAsync(id, host, "new-proof", clock.Now, TestContext.Current.CancellationToken);
        finished.TrySetResult(); Assert.Equal(410, (await invalid).Status); Assert.Equal(new string('b', 100), (await reopened.BindingAsync(id, host, clock.Now - 1, TestContext.Current.CancellationToken))!.Token);
    }

    [Fact]
    public async Task RelayHttpRejectsSpoofedIngressBrowserAndOversizedBodiesWithPrivateErrors()
    {
        using var home = new Home(); var port = FreePort(); var sender = new Sender();
        // The61-request assertion belongs to one fixed minute; a real clock can
        // cross a window boundary while SQLite/HTTP is still doing valid work.
        var clock = new Clock(1800000000000);
        await using var app = PushRelayHost.Build(["--Relay:Enabled=true", "--Relay:Port=" + port, "--Relay:StateDirectory=" + home.Path, "--Relay:CredentialFile=" + System.IO.Path.Combine(home.Path, "unused.json"), "--Relay:ProtectedStateDirectories:0=" + home.Path + "-production", "--Relay:ProtectedStateDirectories:1=" + home.Path + "-tray"], builder => { builder.Services.AddSingleton<IPushTransport>(sender); builder.Services.AddSingleton<TimeProvider>(clock); });
        await app.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + port), Timeout = TimeSpan.FromSeconds(10) };
            using var health = await http.GetAsync("/healthz", TestContext.Current.CancellationToken); Assert.Equal(HttpStatusCode.OK, health.StatusCode); Assert.Equal("no-store", health.Headers.CacheControl!.ToString()); Assert.True(health.Headers.Contains("x-content-type-options"));
            for (var i = 0; i < 61; i++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/push") { Content = new StringContent("{}") }; request.Headers.Add("CF-Connecting-IP", "different-peer-" + i); request.Headers.Add("X-Forwarded-For", "different-peer-" + i);
                using var response = await http.SendAsync(request, TestContext.Current.CancellationToken); Assert.Equal(i < 60 ? HttpStatusCode.Unauthorized : HttpStatusCode.TooManyRequests, response.StatusCode);
            }
            using var browser = new HttpRequestMessage(HttpMethod.Post, "/v1/push") { Content = new StringContent("{}") }; browser.Headers.Add("Origin", "https://synthetic.invalid"); using var rejected = await http.SendAsync(browser, TestContext.Current.CancellationToken); Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
            Assert.Empty(sender.Sent);
        }
        finally { await app.StopAsync(TestContext.Current.CancellationToken); }
        Assert.False(File.Exists(System.IO.Path.Combine(home.Path, "instance.lock")));
        await using var store = new SqliteRelayStore(home.Path); await using var relay = new PushRelay(store, sender, TimeProvider.System);
        Assert.Equal(413, (await Raw(relay, new string('a', 8193), peer: "size-peer")).Status); Assert.Equal(413, (await Raw(relay, "{}", peer: "length-peer", length: 8193)).Status);
        Assert.Equal(403, (await Raw(relay, "{}", peer: null)).Status);
    }

    [Fact]
    public async Task RelayRateWindowsRetentionAndUnconfiguredHostRemainFailClosed()
    {
        using var home = new Home(); var clock = new Clock(1800000000000); using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); var host = PushProtocol.Identity(PushProtocol.PublicKey(key)); var id = PushProtocol.Digest(host + ":phone");
        await using var store = new SqliteRelayStore(home.Path); var sender = new Sender(); await using var relay = new PushRelay(store, sender, clock);
        await store.SetChallengeAsync(id, host, "token", "proof", clock.Now + 1, TestContext.Current.CancellationToken); await store.ConfirmAsync(id, host, "proof", clock.Now, TestContext.Current.CancellationToken);
        clock.Now += 90L * 86400000; await relay.SweepAsync(TestContext.Current.CancellationToken); Assert.Equal(0, await store.BindingCountAsync(host, TestContext.Current.CancellationToken));
        for (var i = 0; i < 60; i++) Assert.Equal(401, (await Raw(relay, "{}")).Status); Assert.Equal(429, (await Raw(relay, "{}")).Status);
        clock.Now += 60000; Assert.Equal(401, (await Raw(relay, "{}")).Status);
        await using var app = PushRelayHost.Build(["--Relay:Port=" + FreePort()]); await app.StartAsync(TestContext.Current.CancellationToken);
        try { using var http = new HttpClient(); using var response = await http.GetAsync(app.Urls.Single() + "/healthz", TestContext.Current.CancellationToken); Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode); Assert.Contains("push_unconfigured", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)); }
        finally { await app.StopAsync(TestContext.Current.CancellationToken); }
    }
    [Fact]
    public async Task RelayRevokeAtomicallyPreventsConcurrentConfirmationFromRestoringBinding()
    {
        using var home = new Home(); var ct = TestContext.Current.CancellationToken;
        await using var store = new SqliteRelayStore(home.Path);
        await store.SetChallengeAsync("binding", "host", "token", "proof", 2000, ct); Assert.True(await store.ConfirmAsync("binding", "host", "proof", 1000, ct));
        using var barrier = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = System.IO.Path.Combine(home.Path, "push-relay.sqlite"), Pooling = false }.ToString()); barrier.Open();
        using var transaction = barrier.BeginTransaction();
        // The revoke holds the store gate and blocks at its first durable write.
        // Confirm is the queued waiter before revoke could request a second gate.
        var revoking = store.RevokeAsync("binding", "host", ct); var confirming = store.ConfirmAsync("binding", "host", "proof", 1000, ct);
        transaction.Rollback(); await revoking; Assert.False(await confirming); Assert.Null(await store.BindingAsync("binding", "host", 0, ct));
    }
    [Fact]
    public async Task RelayInterruptedEmptyDatabaseInitializationRecoversWithoutReplacingExistingData()
    {
        using var home = new Home(); var file = System.IO.Path.Combine(home.Path, "push-relay.sqlite"); await File.WriteAllBytesAsync(file, [], TestContext.Current.CancellationToken);
        await using (var store = new SqliteRelayStore(home.Path)) Assert.True(await store.ReserveDeliveryAsync("uncertain", "digest", 2000, TestContext.Current.CancellationToken));
        await using var reopened = new SqliteRelayStore(home.Path); Assert.Equal("uncertain", (await reopened.DeliveryAsync("uncertain", TestContext.Current.CancellationToken))!.State);
    }
    [Theory]
    [InlineData("sqliteXdata")]
    [InlineData("ordinary")]
    [InlineData("view")]
    public async Task RelayEmptySchemaRecoveryCannotAddTablesToAnExistingForeignDatabase(string kind)
    {
        using var home = new Home(); var file = System.IO.Path.Combine(home.Path, "push-relay.sqlite"); var ct = TestContext.Current.CancellationToken;
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString()))
        {
            db.Open(); using var command = db.CreateCommand(); command.CommandText = kind == "view" ? "CREATE VIEW sentinel AS SELECT 42 AS value" : $"CREATE TABLE {kind}(value TEXT); INSERT INTO {kind} VALUES ('unchanged')"; command.ExecuteNonQuery();
        }
        var before = await File.ReadAllBytesAsync(file, ct);
        await using (var store = new SqliteRelayStore(home.Path)) await Assert.ThrowsAsync<RelayStorageFailure>(() => store.ReserveDeliveryAsync("id", "digest", 2000, ct));
        Assert.Equal(before, await File.ReadAllBytesAsync(file, ct));
    }
    [Fact]
    public async Task RelayShutdownCancelsHeldRetentionDrainsAndReleasesOnlyItsStateLease()
    {
        using var home = new Home(); var held = new HeldSweep();
        await using var app = PushRelayHost.Build(["--Relay:Enabled=true", "--Relay:Port=" + FreePort(), "--Relay:StateDirectory=" + home.Path, "--Relay:CredentialFile=" + System.IO.Path.Combine(home.Path, "unused.json"), "--Relay:ProtectedStateDirectories:0=" + home.Path + "-production", "--Relay:ProtectedStateDirectories:1=" + home.Path + "-tray"], builder => { builder.Services.AddSingleton<IPushTransport>(new Sender()); builder.Services.AddSingleton<IRelayStore>(held); });
        await app.StartAsync(TestContext.Current.CancellationToken); await held.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Exception? failure = null; try { await app.StopAsync(TestContext.Current.CancellationToken); } catch (Exception error) { failure = error; }
        Assert.False(File.Exists(System.IO.Path.Combine(home.Path, "instance.lock"))); Assert.Null(failure);
    }
    private static int FreePort() { using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); return ((IPEndPoint)listener.LocalEndpoint).Port; }
}
