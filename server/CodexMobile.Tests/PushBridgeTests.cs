using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Push;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Infrastructure.Push;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

public sealed class PushBridgeTests
{
    private const string Relay = "https://synthetic-relay.invalid";
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct); }
    private sealed class Client(Func<JsonObject, Task<JsonElement>> call) : IPushRelayClient
    { public Task<JsonElement> CallAsync(JsonObject envelope, CancellationToken ct) => call(envelope); }
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static async Task<JsonDocument> Corpus() => JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "push-bridge-cases.json"), Ct), new JsonDocumentOptions { MaxDepth = 128 });
    private static JsonElement Json(object? value)
    {
        if (value is not JsonNode node) return JsonSerializer.SerializeToElement(value, ApiJson.Wire);
        using var json = JsonDocument.Parse(LegacyJson.Stringify(node)); return json.RootElement.Clone();
    }
    private static void Match(JsonElement expected, JsonElement actual) => Assert.Equal(LegacyJson.Stringify(expected), LegacyJson.Stringify(actual));
    private static JsonNode? Own(JsonElement value) => LegacyJson.Own(value);
    private static JsonNode? Decrypt(string key, string binding, string id, string sealedValue)
    {
        var bytes = PushProtocol.Decode(sealedValue); var plain = new byte[bytes.Length - 28]; using var cipher = new AesGcm(PushProtocol.Decode(key), 16);
        cipher.Decrypt(bytes.AsSpan(0, 12), bytes.AsSpan(12, plain.Length), bytes.AsSpan(12 + plain.Length), plain, Encoding.UTF8.GetBytes($"codex-mobile-push-v1:{binding}:{id}"));
        using var json = JsonDocument.Parse(plain); return Own(json.RootElement);
    }
    private static JsonNode? Decrypt(JsonElement corpus, JsonObject row)
    {
        var binding = row["bindingId"]!.GetValue<string>(); var id = row["eventId"]!.GetValue<string>(); var sealedValue = row["sealed"]!.GetValue<string>();
        try { return Decrypt(corpus.GetProperty("key").GetString()!, binding, id, sealedValue); }
        catch (CryptographicException) { return Decrypt(corpus.GetProperty("secondKey").GetString()!, binding, id, sealedValue); }
    }
    private static JsonElement State(JsonElement corpus, byte[] raw)
    {
        using var json = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 128 }); var root = (JsonObject)Own(json.RootElement)!;
        foreach (var row in ((JsonArray)root["outbox"]!).OfType<JsonObject>()) row["sealed"] = Decrypt(corpus, row);
        using var normalized = JsonDocument.Parse(LegacyJson.Stringify(root), new JsonDocumentOptions { MaxDepth = 128 }); return normalized.RootElement.Clone();
    }

    [Fact]
    public void OversizedOptionalQuestionIdentityKeepsTheEncryptedAlertWithinRelayBound()
    {
        var key = PushProtocol.Encode(new byte[32]); var binding = PushProtocol.Digest("binding");
        var eventId = PushProtocol.Digest("long question");
        var value = new PushEvent("input", new string('t', 128), eventId, new string('x', 240),
            new string('r', 128), new string('界', 512), AccountEpoch: new string('a', 128));
        var ciphertext = PushSealing.Seal(key, binding, value, new string('s', 128), 1000);
        Assert.InRange(ciphertext.Length, 40, 3000);
        var plain = Decrypt(key, binding, eventId, ciphertext)!;
        Assert.Null(plain["questionId"]);
        Assert.Equal(value.EventId, plain["eventId"]!.GetValue<string>());
        Assert.Equal(value.TurnId, plain["turnId"]!.GetValue<string>());
        Assert.Equal(value.AccountEpoch, plain["accountEpoch"]!.GetValue<string>());
    }

    [Fact]
    public async Task PushNoticeRetirementPersistsAcrossRestartAndSuppressesExactQueuedEvents()
    {
        var documents = new MemoryDocuments(); var clock = new TestClock(); var sent = new List<JsonNode>();
        var key = PushProtocol.Encode(new byte[32]);
        var relay = new Client(envelope =>
        {
            if (envelope["action"]!.GetValue<string>() == "send")
            {
                var row = envelope["payload"]!;
                sent.Add(Decrypt(key, row["bindingId"]!.GetValue<string>(), row["eventId"]!.GetValue<string>(), row["sealed"]!.GetValue<string>())!);
            }
            return Task.FromResult(Json(new { delivery = "accepted" }));
        });
        PushBridge Start() => new(documents, Relay, () => "server", _ => true, relay, clock,
            sourceEpoch: () => "source", accountEpoch: () => "account");
        var complete = PushProtocol.Digest("completed:chat:old"); var first = PushProtocol.Digest("first question");
        var second = PushProtocol.Digest("second question"); var unrelated = PushProtocol.Digest("unrelated");
        long observedAt;
        await using (var bridge = Start())
        {
            await bridge.InitializeAsync(Ct);
            var registered = await bridge.RegisterAsync("phone", new string('a', 100), key, ct: Ct);
            await bridge.ConfirmAsync("phone", registered.BindingId, new string('a', 43), ct: Ct);
            await bridge.EnqueueAsync(new("completed", "chat", complete, TurnId: "old"), ct: Ct);
            await bridge.TickAsync();
            Assert.Equal("old", Assert.Single(sent)["turnId"]!.GetValue<string>());
            Assert.Equal("account", sent[0]["accountEpoch"]!.GetValue<string>());
            await bridge.EnqueueAsync(new("input", "chat", first, TurnId: "new", QuestionId: "first"), ct: Ct);
            observedAt = clock.Now.ToUnixTimeMilliseconds(); clock.Now += TimeSpan.FromSeconds(1);
            await bridge.EnqueueAsync(new("input", "chat", second, TurnId: "new", QuestionId: "second"), ct: Ct);
            await bridge.EnqueueAsync(new("completed", "other", unrelated, TurnId: "other-turn"), ct: Ct);
        }

        await using var reopened = Start(); await reopened.InitializeAsync(Ct);
        Assert.Equal(new[] { first, second }, (await reopened.QuestionNoticesAsync("source")).Select(value => value.EventId));
        await reopened.RetireAsync("chat", "another-source", long.MaxValue, _ => true, () => Task.FromResult(true));
        await reopened.RetireAsync("chat", "source", long.MaxValue, _ => true, () => Task.FromResult(false));
        Assert.Equal(2, (await reopened.QuestionNoticesAsync("source")).Length);
        // Old observation must not clear a subsequently admitted question or
        // any event in the other chat. Never dispatch the obsolete queued alert.
        await reopened.RetireAsync("chat", "source", observedAt, _ => true, () => Task.FromResult(true));
        Assert.Equal(second, Assert.Single(await reopened.QuestionNoticesAsync("source")).EventId);
        for (var index = 0; index < 5; index++) await reopened.TickAsync();
        Assert.DoesNotContain(sent, row => row["eventId"]!.GetValue<string>() == first);
        Assert.Contains(sent, row => row["eventId"]!.GetValue<string>() == unrelated);
        Assert.Contains(sent, row => row["eventId"]!.GetValue<string>() == second && row["questionId"]!.GetValue<string>() == "second");
        var dismissals = sent.Where(row => row["kind"]!.GetValue<string>() == "dismiss").ToArray();
        Assert.Equal(new[] { complete, first }, dismissals.Select(row => row["targetEventId"]!.GetValue<string>()));
        Assert.All(dismissals, row =>
        {
            Assert.Equal("account", row["accountEpoch"]!.GetValue<string>());
            Assert.Equal(PushProtocol.Digest("dismiss:" + row["targetEventId"]!.GetValue<string>()), row["eventId"]!.GetValue<string>());
        });
        await reopened.RetireAsync("chat", "source", observedAt, _ => true, () => Task.FromResult(true));
        await reopened.TickAsync();
        Assert.Equal(5, sent.Count);
    }
    [Fact(Timeout = 30000)]
    public async Task PushDeviceReceiptsRequireExactDeliveryAndStayPrivate()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new TestClock();
        var sent = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        var relay = new Client(envelope =>
        {
            if (envelope["action"]!.GetValue<string>() == "send") sent.TrySetResult(envelope["payload"]!.DeepClone().AsObject());
            return Task.FromResult(Json(new { delivery = "accepted" }));
        });
        await using var server = new ServerFixture { PushRelay = Relay,
            ConfigureServices = services => { services.AddSingleton<TimeProvider>(clock); services.AddSingleton<IPushRelayClient>(relay); } };
        server.UseRealHttp();
        using var anonymous = server.CreateClient();
        using var pc = server.Pc();
        var (phoneClient, phone) = await server.Phone();
        using var paired = phoneClient;
        var (otherClient, other) = await server.Phone();
        using var secondPhone = otherClient;
        var bridge = server.Services.GetRequiredService<PushBridge>();
        var cipherKey = PushProtocol.Encode(RandomNumberGenerator.GetBytes(32));
        async Task<PushStatus> Register(string device, char token)
        {
            var registration = await bridge.RegisterAsync(device, new string(token, 100), cipherKey, ct: ct);
            return await bridge.ConfirmAsync(device, registration.BindingId, new string('a', 43), ct: ct);
        }
        var registration = await Register(phone.DeviceId, 'a');
        var second = await Register(other.DeviceId, 'b');
        var eventId = PushProtocol.Digest("Synthetic delivery");
        await bridge.EnqueueAsync(new("completed", "PRIVATE_THREAD", eventId, "PRIVATE_TITLE"), phone.DeviceId, ct: ct);
        await bridge.TickAsync();
        var outgoing = await sent.Task.WaitAsync(ct);
        var proof = PushProtocol.Digest(outgoing["sealed"]!.GetValue<string>());

        async Task Check(HttpClient client, HttpStatusCode expected, string binding, string digest, string stage)
        {
            using var response = await client.PostAsJsonAsync("/v1/push/receipt",
                new { bindingId = binding, eventId, sealedDigest = digest, stage }, ct);
            Assert.Equal(expected, response.StatusCode);
        }
        await Check(anonymous, HttpStatusCode.Unauthorized, registration.BindingId, proof, "received");
        await Check(secondPhone, HttpStatusCode.Forbidden, registration.BindingId, proof, "received");
        await Check(secondPhone, HttpStatusCode.NotFound, second.BindingId, proof, "received");
        await Check(paired, HttpStatusCode.NotFound, registration.BindingId, new string('0', 64), "received");
        await Check(paired, HttpStatusCode.BadRequest, registration.BindingId, proof, "displayed");
        Assert.Empty(bridge.DeviceReceipts());
        await Check(paired, HttpStatusCode.NoContent, registration.BindingId, proof, "received");
        var first = Assert.Single(bridge.DeviceReceipts());
        Assert.Null(first.PostedAt);
        clock.Now += TimeSpan.FromSeconds(1);
        await Check(paired, HttpStatusCode.NoContent, registration.BindingId, proof, "posted");
        var posted = Assert.Single(bridge.DeviceReceipts());
        Assert.Equal(first.ReceivedAt, posted.ReceivedAt);
        Assert.Equal(clock.Now.ToUnixTimeMilliseconds(), posted.PostedAt);
        clock.Now += TimeSpan.FromSeconds(2);
        await Check(paired, HttpStatusCode.NoContent, registration.BindingId, proof, "posted");
        await Check(paired, HttpStatusCode.NoContent, registration.BindingId, proof, "received");
        Assert.Equal(posted, Assert.Single(bridge.DeviceReceipts()));

        using var phoneRead = await paired.GetAsync("/internal/push", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, phoneRead.StatusCode);
        var snapshot = await pc.GetStringAsync("/internal/push", ct);
        using var data = JsonDocument.Parse(snapshot);
        var receipt = Assert.Single(data.RootElement.GetProperty("deviceReceipts").EnumerateArray());
        Assert.Equal(PushProtocol.Digest(eventId), receipt.GetProperty("eventHash").GetString());
        Assert.Equal(PushProtocol.Digest(phone.DeviceId), receipt.GetProperty("deviceHash").GetString());
        foreach (var privateValue in new[] { eventId, phone.DeviceId, registration.BindingId, proof, "PRIVATE_THREAD", "PRIVATE_TITLE" })
            Assert.DoesNotContain(privateValue, snapshot, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PushDeviceReceiptsSurviveRestartAndRejectObsoleteAuthority()
    {
        var documents = new MemoryDocuments(); var clock = new TestClock(); var epoch = "first";
        string? proof = null;
        var client = new Client(envelope =>
        {
            if (envelope["action"]!.GetValue<string>() == "send") proof = PushProtocol.Digest(envelope["payload"]!["sealed"]!.GetValue<string>());
            return Task.FromResult(Json(new { delivery = "accepted" }));
        });
        var eventId = Guid.NewGuid().ToString("D");
        var key = PushProtocol.Encode(RandomNumberGenerator.GetBytes(32));
        PushBridge Start() => new(documents, Relay, () => "server", _ => true, client, clock, sourceEpoch: () => epoch);
        string binding;
        PushDeviceReceipt expected;
        await using (var bridge = Start())
        {
            await bridge.InitializeAsync(Ct);
            binding = (await bridge.RegisterAsync("phone", new string('a', 80), key, ct: Ct)).BindingId;
            await bridge.ConfirmAsync("phone", binding, new string('a', 43), ct: Ct);
            await bridge.EnqueueAsync(new("test", null, eventId), "phone", ct: Ct);
            await bridge.TickAsync();
            Assert.NotNull(proof);
            documents.RefuseWrites = true;
            var refused = await Assert.ThrowsAsync<ApiFault>(() => bridge.RecordDeviceReceiptAsync("phone", binding, eventId, proof, "posted", ct: Ct));
            Assert.Equal(503, refused.Status);
            Assert.Empty(bridge.DeviceReceipts());
            documents.RefuseWrites = false;
            await bridge.RecordDeviceReceiptAsync("phone", binding, eventId, proof, "posted", ct: Ct);
            expected = Assert.Single(bridge.DeviceReceipts());
            Assert.Equal(expected.ReceivedAt, expected.PostedAt);
        }
        await using var reopened = Start();
        await reopened.InitializeAsync(Ct);
        Assert.Equal(expected, Assert.Single(reopened.DeviceReceipts()));
        epoch = "changed";
        var staleSource = await Assert.ThrowsAsync<ApiFault>(() => reopened.RecordDeviceReceiptAsync("phone", binding, eventId, proof!, "posted", ct: Ct));
        Assert.Equal(404, staleSource.Status);
        epoch = "first";
        var rotated = await reopened.RegisterAsync("phone", new string('b', 80), PushProtocol.Encode(RandomNumberGenerator.GetBytes(32)), ct: Ct);
        Assert.Equal(binding, rotated.BindingId);
        var staleKey = await Assert.ThrowsAsync<ApiFault>(() => reopened.RecordDeviceReceiptAsync("phone", binding, eventId, proof!, "posted", ct: Ct));
        Assert.Equal(404, staleKey.Status);
        clock.Now += TimeSpan.FromDays(2);
        Assert.Empty(reopened.DeviceReceipts());
    }

    [Fact]
    public async Task UnavailableDeliveryReceiptStorageDoesNotStopPush()
    {
        var documents = new MemoryDocuments();
        documents.Data["push-receipts-v1.json"] = Encoding.UTF8.GetBytes("unreadable");
        var clock = new TestClock(); var diagnostics = new PushDiagnostics(clock); var sent = false;
        var client = new Client(envelope =>
        {
            sent |= envelope["action"]!.GetValue<string>() == "send";
            return Task.FromResult(Json(new { delivery = "accepted" }));
        });
        await using var bridge = new PushBridge(documents, Relay, () => "server", _ => true, client, clock, diagnostics: diagnostics);
        await bridge.InitializeAsync(Ct);
        var registration = await bridge.RegisterAsync("phone", new string('a', 80), PushProtocol.Encode(RandomNumberGenerator.GetBytes(32)), ct: Ct);
        await bridge.ConfirmAsync("phone", registration.BindingId, new string('a', 43), ct: Ct);
        await bridge.EnqueueAsync(new("test", null, Guid.NewGuid().ToString("D")), "phone", ct: Ct);
        await bridge.TickAsync();
        Assert.True(sent);
        Assert.Empty(bridge.DeviceReceipts());
        Assert.Equal(2, diagnostics.Snapshot().Counters["admission.receiptStorageUnavailable"]);
        Assert.Equal("unreadable", Encoding.UTF8.GetString(documents.Data["push-receipts-v1.json"]));
    }

    [Fact]
    public async Task BackgroundPushReceiptUsesTheVerifiedSourceBeforeHttpSynchronizesIt()
    {
        var documents = new MemoryDocuments(); var clock = new TestClock(); var httpEpoch = "old";
        string? proof = null;
        var client = new Client(envelope =>
        {
            if (envelope["action"]!.GetValue<string>() == "send") proof = PushProtocol.Digest(envelope["payload"]!["sealed"]!.GetValue<string>());
            return Task.FromResult(Json(new { delivery = "accepted" }));
        });
        await using var bridge = new PushBridge(documents, Relay, () => "server", _ => true, client, clock, sourceEpoch: () => httpEpoch);
        await bridge.InitializeAsync(Ct);
        var registration = await bridge.RegisterAsync("phone", new string('a', 80), PushProtocol.Encode(RandomNumberGenerator.GetBytes(32)), ct: Ct);
        await bridge.ConfirmAsync("phone", registration.BindingId, new string('a', 43), ct: Ct);
        var eventId = Guid.NewGuid().ToString("D");
        await bridge.EnqueueAsync(new("completed", "chat", eventId), "phone", ct: Ct);
        await bridge.TickAsync("live", () => Task.FromResult(true));
        Assert.NotNull(proof);
        httpEpoch = "live";
        await bridge.RecordDeviceReceiptAsync("phone", registration.BindingId, eventId, proof, "received", ct: Ct);
        Assert.Equal(PushProtocol.Digest(eventId), Assert.Single(bridge.DeviceReceipts()).EventHash);
    }

    private sealed class HeldReceiptStore : IPrivateDocuments
    {
        private readonly MemoryDocuments inner = new();
        internal readonly TaskCompletionSource Entered = Signal();
        internal readonly TaskCompletionSource Release = Signal();
        internal bool Hold { get; set; }
        internal bool Refuse { get; set; }

        public Task<byte[]?> ReadAsync(string path, int maximumBytes, CancellationToken ct = default) => inner.ReadAsync(path, maximumBytes, ct);
        public async Task WriteAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken ct = default)
        {
            if (path == "push-receipts-v1.json" && Hold)
            {
                Entered.TrySetResult();
                await Release.Task.WaitAsync(ct);
                if (Refuse) throw new IOException("Synthetic receipt storage refusal.");
            }
            await inner.WriteAsync(path, bytes, ct);
        }
    }

    [Fact]
    public async Task HeldReceiptTrackingDoesNotBlockTheOutboxAndChecksCurrentSourceBeforeDispatch()
    {
        var documents = new HeldReceiptStore { Hold = true }; var clock = new TestClock(); var current = true; var sent = false;
        var client = new Client(envelope =>
        {
            sent |= envelope["action"]!.GetValue<string>() == "send";
            return Task.FromResult(Json(new { delivery = "accepted" }));
        });
        await using var bridge = new PushBridge(documents, Relay, () => "server", _ => true, client, clock);
        await bridge.InitializeAsync(Ct);
        var registration = await bridge.RegisterAsync("phone", new string('a', 80), PushProtocol.Encode(RandomNumberGenerator.GetBytes(32)), ct: Ct);
        await bridge.ConfirmAsync("phone", registration.BindingId, new string('a', 43), ct: Ct);
        await bridge.EnqueueAsync(new("completed", "chat", Guid.NewGuid().ToString("D")), "phone", ct: Ct);
        var delivery = bridge.TickAsync("first", () => Task.FromResult(current));
        await documents.Entered.Task.WaitAsync(Ct);
        try
        {
            await bridge.EnqueueAsync(new("completed", "second-chat", Guid.NewGuid().ToString("D")), "phone", ct: Ct)
                .WaitAsync(TimeSpan.FromSeconds(1), Ct);
            current = false;
        }
        finally { documents.Release.TrySetResult(); }
        await delivery;
        Assert.False(sent);
    }

    [Fact]
    public async Task ReceiptStorageRefusalReturnsRetryableErrorWithoutFaultingShutdown()
    {
        var documents = new HeldReceiptStore(); var clock = new TestClock(); var diagnostics = new PushDiagnostics(clock);
        string? proof = null;
        var client = new Client(envelope =>
        {
            if (envelope["action"]!.GetValue<string>() == "send") proof = PushProtocol.Digest(envelope["payload"]!["sealed"]!.GetValue<string>());
            return Task.FromResult(Json(new { delivery = "accepted" }));
        });
        var bridge = new PushBridge(documents, Relay, () => "server", _ => true, client, clock, diagnostics: diagnostics);
        await bridge.InitializeAsync(Ct);
        var registration = await bridge.RegisterAsync("phone", new string('a', 80), PushProtocol.Encode(RandomNumberGenerator.GetBytes(32)), ct: Ct);
        await bridge.ConfirmAsync("phone", registration.BindingId, new string('a', 43), ct: Ct);
        var eventId = Guid.NewGuid().ToString("D");
        await bridge.EnqueueAsync(new("test", null, eventId), "phone", ct: Ct);
        await bridge.TickAsync();
        Assert.NotNull(proof);
        documents.Hold = documents.Refuse = true;
        var receipt = bridge.RecordDeviceReceiptAsync("phone", registration.BindingId, eventId, proof, "posted", ct: Ct);
        await documents.Entered.Task.WaitAsync(Ct);
        var closing = bridge.DisposeAsync().AsTask();
        documents.Release.TrySetResult();
        Assert.Equal(503, (await Assert.ThrowsAsync<ApiFault>(() => receipt)).Status);
        await closing;
        Assert.Empty(bridge.DeviceReceipts());
        Assert.Equal(1, diagnostics.Snapshot().Counters["admission.receiptStorageUnavailable"]);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SameKeyRegistrationRecoveryRetainsItsEventAndDoesNotBlockOtherPhones(bool invalidToken)
    {
        var documents = new MemoryDocuments(); var clock = new TestClock(); var accepted = new List<string>(); string? firstBinding = null; var refused = false;
        var client = new Client(envelope =>
        {
            if (envelope["action"]!.GetValue<string>() == "send")
            {
                var binding = envelope["payload"]!["bindingId"]!.GetValue<string>();
                if (invalidToken && binding == firstBinding && !refused) { refused = true; throw new ApiFault(410, "push_token_invalid", "Synthetic obsolete token."); }
                accepted.Add(binding);
            }
            return Task.FromResult(Json(new { active = true, delivery = "accepted" }));
        });
        await using var bridge = new PushBridge(documents, Relay, () => "server", _ => true, client, clock); await bridge.InitializeAsync(Ct);
        var key = PushProtocol.Encode(RandomNumberGenerator.GetBytes(32));
        var first = await bridge.RegisterAsync("first", new string('a', 100), key, ct: Ct); firstBinding = first.BindingId;
        await bridge.ConfirmAsync("first", first.BindingId, new string('a', 43), ct: Ct);
        await bridge.EnqueueAsync(new("completed", "chat", "first-event"), "first", ct: Ct);
        if (invalidToken) await bridge.TickAsync();
        await bridge.RegisterAsync("first", new string('b', 100), key, ct: Ct);
        Assert.True(bridge.HasTargets()); Assert.False((await bridge.StatusAsync("first", Ct)).Active);
        await bridge.EnqueueAsync(new("completed", "chat", "renewal-event"), "first", ct: Ct);
        var second = await bridge.RegisterAsync("second", new string('c', 100), key, ct: Ct);
        await bridge.ConfirmAsync("second", second.BindingId, new string('a', 43), ct: Ct);
        await bridge.EnqueueAsync(new("completed", "chat", "second-event"), "second", ct: Ct);
        await bridge.TickAsync(); Assert.Equal(new[] { second.BindingId }, accepted);
        var queued = JsonNode.Parse(documents.Data["push-v1.json"])!["outbox"]!.AsArray();
        Assert.Equal(new[] { "first-event", "renewal-event" }, queued.Select(row => row!["eventId"]!.GetValue<string>()));
        await bridge.ConfirmAsync("first", first.BindingId, new string('a', 43), ct: Ct);
        clock.Now = clock.Now.AddSeconds(11); await bridge.TickAsync();
        await bridge.TickAsync(); Assert.Equal(new[] { second.BindingId, first.BindingId, first.BindingId }, accepted);
        await bridge.EnqueueAsync(new("completed", "chat", "first-event"), "first", ct: Ct); await bridge.TickAsync();
        Assert.Equal(3, accepted.Count);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingRenewalRequiresPreviousProofSameKeyAndBoundedObservation(bool replaceKey)
    {
        var documents = new MemoryDocuments(); var clock = new TestClock();
        var client = new Client(_ => Task.FromResult(Json(new { active = true, delivery = "accepted" })));
        await using var bridge = new PushBridge(documents, Relay, () => "server", _ => true, client, clock); await bridge.InitializeAsync(Ct);
        var key = PushProtocol.Encode(RandomNumberGenerator.GetBytes(32));
        var status = await bridge.RegisterAsync("phone", new string('a', 100), key, ct: Ct); Assert.False(bridge.HasTargets());
        await bridge.ConfirmAsync("phone", status.BindingId, new string('a', 43), ct: Ct);
        await bridge.RegisterAsync("phone", new string('b', 100), key, ct: Ct); Assert.True(bridge.HasTargets());
        if (replaceKey) await bridge.RegisterAsync("phone", new string('b', 100), PushProtocol.Encode(RandomNumberGenerator.GetBytes(32)), ct: Ct);
        else clock.Now = clock.Now.AddMilliseconds(625001);
        Assert.False(bridge.HasTargets()); await bridge.EnqueueAsync(new("completed", "chat", "unconfirmed"), ct: Ct);
        Assert.Empty(JsonNode.Parse(documents.Data["push-v1.json"])!["outbox"]!.AsArray());
    }
    [Theory]
    [InlineData("outbox")]
    [InlineData("seen")]
    public async Task FullPushAdmissionReportsRetryableFailureAndRecoversWithoutLosingTheEvent(string capacity)
    {
        var documents = new MemoryDocuments(); var clock = new TestClock(); var client = new Client(_ => Task.FromResult(Json(new { active = true, delivery = "accepted" })));
        await using (var initial = new PushBridge(documents, Relay, () => "server", _ => true, client, clock))
        {
            await initial.InitializeAsync(Ct);
            var registration = await initial.RegisterAsync("phone", new string('a', 100), PushProtocol.Encode(RandomNumberGenerator.GetBytes(32)), ct: Ct);
            await initial.ConfirmAsync("phone", registration.BindingId, new string('a', 43), ct: Ct);
            if (capacity == "outbox") for (var i = 0; i < 256; i++) await initial.EnqueueAsync(new("completed", "chat", "old-" + i), ct: Ct);
        }
        if (capacity == "seen")
        {
            var state = JsonNode.Parse(documents.Data["push-v1.json"])!.AsObject(); var seen = state["seen"]!.AsObject();
            for (var i = 0; i < 10000; i++) seen["synthetic-" + i] = clock.Now.ToUnixTimeMilliseconds() + 1000;
            documents.Data["push-v1.json"] = Encoding.UTF8.GetBytes(state.ToJsonString());
        }
        await using var bridge = new PushBridge(documents, Relay, () => "server", _ => true, client, clock); await bridge.InitializeAsync(Ct);
        var error = await Assert.ThrowsAsync<ApiFault>(() => bridge.EnqueueAsync(new("completed", "chat", "new-event"), ct: Ct));
        Assert.Equal(503, error.Status); Assert.Equal("push_outbox_full", error.Code);
        if (capacity == "outbox") await bridge.TickAsync(); else clock.Now = clock.Now.AddSeconds(2);
        await bridge.EnqueueAsync(new("completed", "chat", "new-event"), ct: Ct);
        await bridge.EnqueueAsync(new("completed", "chat", "new-event"), ct: Ct);
        var stored = JsonNode.Parse(documents.Data["push-v1.json"])!.AsObject();
        Assert.Single(stored["outbox"]!.AsArray(), row => row?["eventId"]?.GetValue<string>() == "new-event");
    }
    [Theory]
    [InlineData("binding_unconfirmed", false)]
    [InlineData("signature_invalid", true)]
    [InlineData("upstream_unavailable", true)]
    public async Task ExplicitLostRelayBindingOffersRecoveryWithoutDiscardingPairingOrKeys(string error, bool active)
    {
        var documents = new MemoryDocuments(); var clock = new TestClock(); var calls = new List<string>(); var refuse = true;
        using var http = new HttpClient(new Handler(async (request, token) =>
        {
            using var envelope = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var action = envelope.RootElement.GetProperty("action").GetString()!; calls.Add(action);
            return action == "send" && refuse
                ? new(HttpStatusCode.Forbidden) { Content = new StringContent(JsonSerializer.Serialize(new { error })) }
                : new(HttpStatusCode.OK) { Content = new StringContent("{\"active\":true,\"delivery\":\"accepted\"}") };
        }));
        await using var bridge = new PushBridge(documents, Relay, () => "server", _ => true, new HttpPushRelayClient(Relay, http, clock), clock);
        await bridge.InitializeAsync(Ct); var key = PushProtocol.Encode(RandomNumberGenerator.GetBytes(32));
        var before = await bridge.RegisterAsync("phone", new string('a', 100), key, ct: Ct);
        await bridge.ConfirmAsync("phone", before.BindingId, new string('a', 43), ct: Ct);
        await bridge.EnqueueAsync(new("completed", "chat", "event"), ct: Ct); await bridge.TickAsync();
        var after = await bridge.StatusAsync("phone", Ct);
        Assert.Equal(active, after.Active); Assert.Equal(active, bridge.HasTargets());
        Assert.Equal(before.BindingId, after.BindingId); Assert.Equal(before.HostId, after.HostId);
        Assert.Equal(active ? "push_relay_unavailable" : "push_binding_unconfirmed", after.LastError);
        if (!active)
        {
            refuse = false;
            var pending = await bridge.RegisterAsync("phone", new string('a', 100), key, ct: Ct);
            Assert.False(pending.Active); Assert.Equal(2, calls.Count(action => action == "register"));
            Assert.True((await bridge.ConfirmAsync("phone", pending.BindingId, new string('a', 43), ct: Ct)).Active);
        }
    }
    [Fact]
    public async Task PushCiphertextPreservesActualLegacyUtf8TitleObservationTimeAndPhoneAad()
    {
        using var corpus = await Corpus(); var root = corpus.RootElement; var key = root.GetProperty("key").GetString()!; var now = root.GetProperty("now").GetInt64();
        foreach (var row in root.GetProperty("seal").EnumerateArray())
        {
            var value = row.GetProperty("event").Deserialize<PushEvent>(ApiJson.Wire)!;
            var original = Decrypt(key, new string('a', 64), value.EventId, row.GetProperty("sealed").GetString()!); Match(row.GetProperty("plain"), Json(original));
            var sealedValue = PushSealing.Seal(key, new string('a', 64), value, "synthetic-server", now);
            Match(row.GetProperty("plain"), Json(Decrypt(key, new string('a', 64), value.EventId, sealedValue)));
            Assert.Throws<AuthenticationTagMismatchException>(() => Decrypt(key, new string('b', 64), value.EventId, sealedValue));
            Assert.Throws<AuthenticationTagMismatchException>(() => Decrypt(key, new string('a', 64), "other-event", sealedValue));
            Assert.DoesNotContain("synthetic-chat", sealedValue); Assert.DoesNotContain("synthetic-server", sealedValue);
        }
    }
    [Theory]
    [InlineData("enrollment-restart")]
    [InlineData("retry-dedupe-source")]
    [InlineData("stale-proof-key-change")]
    [InlineData("uncertain-invalid")]
    [InlineData("revocation")]
    public async Task PushBridgeStateStatusesAndEncryptedCallsMatchActualLegacyAcrossRestartAndSourceChange(string name)
    {
        using var corpus = await Corpus(); var root = corpus.RootElement; var row = root.GetProperty("scenarios").EnumerateArray().Single(item => item.GetProperty("name").GetString() == name);
        var documents = new MemoryDocuments(); documents.Data["push-v1.json"] = Encoding.UTF8.GetBytes(LegacyJson.Stringify(row.GetProperty("initial")));
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(root.GetProperty("now").GetInt64()) }; var authorized = true;
        var calls = new List<JsonObject>(); var response = Json(new { active = true, delivery = "accepted" }); var status = HttpStatusCode.OK;
        using var http = new HttpClient(new Handler(async (request, token) =>
        {
            Assert.Equal(Relay + "/v1/push", request.RequestUri!.AbsoluteUri); using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var envelope = PushProtocol.Verify(json.RootElement, clock.Now.ToUnixTimeMilliseconds()); Assert.NotNull(envelope);
            var payload = (JsonObject)Own(envelope.Payload)!; if (payload["sealed"] is not null) payload["sealed"] = Decrypt(root, payload);
            calls.Add(new() { ["action"] = envelope.Action, ["payload"] = payload }); return new(status) { Content = new StringContent(response.GetRawText()) };
        }));
        PushBridge Create() => new(documents, Relay, () => "synthetic-server", _ => authorized, new HttpPushRelayClient(Relay, http, clock), clock);
        var bridge = Create(); await bridge.InitializeAsync(Ct);
        try
        {
            JsonElement? retainedInvalid = null;
            foreach (var step in row.GetProperty("steps").EnumerateArray())
            {
                var action = step.GetProperty("action").GetString(); var input = step.GetProperty("input");
                if (step.TryGetProperty("advance", out var advance)) clock.Now = clock.Now.AddMilliseconds(advance.GetInt64());
                status = step.TryGetProperty("response", out var answer) ? (HttpStatusCode)answer.GetProperty("status").GetInt32() : HttpStatusCode.OK;
                response = answer.ValueKind == JsonValueKind.Object ? answer.GetProperty("data") : Json(new { active = true, delivery = "accepted" });
                var before = calls.Count; JsonElement outcome;
                try
                {
                    object? value = null;
                    if (action == "register") value = await bridge.RegisterAsync("phone", input.GetProperty("token").GetString()!, input.GetProperty("key").GetString()!, ct: Ct);
                    else if (action == "confirm") value = await bridge.ConfirmAsync("phone", input.TryGetProperty("bindingId", out var binding) ? binding.GetString()! : (await bridge.StatusAsync("phone", Ct)).BindingId, input.GetProperty("challenge").GetString()!, ct: Ct);
                    else if (action == "enqueue") await bridge.EnqueueAsync(input.Deserialize<PushEvent>(ApiJson.Wire)!, ct: Ct);
                    else if (action == "tick") await bridge.TickAsync(step.TryGetProperty("source", out var source) ? () => Task.FromResult(source.GetBoolean()) : null);
                    else if (action == "disable") await bridge.DisableAsync("phone", ct: Ct);
                    else if (action == "clear") await bridge.ClearSourceAsync();
                    else if (action == "authorized") authorized = input.GetProperty("value").GetBoolean();
                    else if (action == "restart") { await bridge.DisposeAsync(); bridge = Create(); await bridge.InitializeAsync(Ct); }
                    else if (action == "test") value = await bridge.TestAsync("phone", ct: Ct);
                    outcome = Json(new { result = value });
                }
                catch (ApiFault error) { outcome = Json(new { error = new { status = error.Status, code = error.Code, message = error.Message, retryable = error.Retryable } }); }
                var expected = step.GetProperty("expected"); var field = expected.TryGetProperty("error", out _) ? "error" : "result"; Match(expected.GetProperty(field), outcome.GetProperty(field));
                Match(expected.GetProperty("status"), Json(await bridge.StatusAsync("phone", Ct))); Assert.Equal(expected.GetProperty("targets").GetBoolean(), bridge.HasTargets());
                var expectedState = expected.GetProperty("state");
                if (name == "uncertain-invalid" && action == "tick" && retainedInvalid is { } retained && expectedState.GetProperty("outbox").GetArrayLength() == 0)
                {
                    // Intentional correction to the frozen trace: inactive
                    // registration pauses this undelivered row until its TTL;
                    // it does not delete it before same-key proof can recover.
                    Assert.False(expected.GetProperty("status").GetProperty("active").GetBoolean());
                    Assert.Equal("invalid-event", Assert.Single(retained.GetProperty("outbox").EnumerateArray()).GetProperty("eventId").GetString());
                    var corrected = Own(expectedState)!.AsObject(); corrected["outbox"] = Own(retained.GetProperty("outbox"));
                    Match(Json(corrected), State(root, documents.Data["push-v1.json"]));
                }
                else Match(expectedState, State(root, documents.Data["push-v1.json"]));
                if (name == "uncertain-invalid" && !expected.GetProperty("status").GetProperty("active").GetBoolean() && expectedState.GetProperty("outbox").GetArrayLength() == 1) retainedInvalid = expectedState.Clone();
                Match(expected.GetProperty("calls"), Json(calls.Skip(before).ToArray()));
            }
        }
        finally { await bridge.DisposeAsync(); }
    }
    [Fact]
    public async Task PushHttpMatchesActualFastifySchemasAuthenticationPhoneIsolationAndUnconfiguredReplies()
    {
        using var corpus = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "push-http-cases.json"), Ct));
        foreach (var row in corpus.RootElement.EnumerateArray())
        {
            var root = row.GetProperty("home").GetString()!; Assert.StartsWith(Path.GetFullPath(Fixtures) + Path.DirectorySeparatorChar, Path.GetFullPath(root));
            var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(1800000000000) }; var calls = new List<string>();
            var relay = new Client(envelope => { calls.Add(envelope["action"]!.GetValue<string>()); return Task.FromResult(Json(new { active = true, delivery = "accepted" })); });
            await using var server = new ServerFixture { StateDirectory = root, PushRelay = row.GetProperty("configured").GetBoolean() ? Relay : null, ConfigureServices = services => { services.AddSingleton<TimeProvider>(clock); services.AddSingleton<IPushRelayClient>(relay); } };
            using var http = server.CreateClient();
            var index = 0;
            foreach (var step in row.GetProperty("steps").EnumerateArray())
            {
                var action = step.GetProperty("action"); if (action.TryGetProperty("advance", out var advance)) clock.Now = clock.Now.AddMilliseconds(advance.GetInt64());
                var method = action.TryGetProperty("method", out var verb) ? verb.GetString()! : "POST";
                using var request = new HttpRequestMessage(new(method), "/v1/push" + action.GetProperty("route").GetString());
                if (!action.TryGetProperty("device", out var device) || device.ValueKind != JsonValueKind.Null) request.Headers.Authorization = new("Bearer", row.GetProperty("sessions")[device.ValueKind == JsonValueKind.Number ? device.GetInt32() : 0].GetProperty("accessToken").GetString());
                if (method == "POST") { var payload = action.GetProperty("body").GetRawText(); if (action.TryGetProperty("bytes", out var size)) payload = payload.PadRight(size.GetInt32(), ' '); request.Content = new StringContent(payload, Encoding.UTF8); request.Content.Headers.ContentType = new(action.TryGetProperty("contentType", out var contentType) ? contentType.GetString()! : "application/json"); }
                using var response = await http.SendAsync(request, Ct); var raw = await response.Content.ReadAsStringAsync(Ct);
                Assert.True(step.GetProperty("status").GetInt32() == (int)response.StatusCode, "Push HTTP step " + index + ": " + raw);
                using var body = JsonDocument.Parse(raw); Match(step.GetProperty("body"), body.RootElement); index++;
            }
            Match(row.GetProperty("calls"), Json(calls));
            Assert.Equal(row.GetProperty("configured").GetBoolean(), server.Services.GetRequiredService<SourceBoundary>().Identity.Capabilities.Push);
        }
    }
    [Fact]
    public async Task CSharpPushStateReopensInActualLegacyBridgeWithStableIdentityAndNoDuplicateEvent()
    {
        using var corpus = await Corpus(); var root = corpus.RootElement; var now = root.GetProperty("now").GetInt64(); var key = root.GetProperty("key").GetString()!;
        var home = Path.Combine(Fixtures, "csharp-push-bridge-state"); var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(now) };
        var documents = new PrivateDocuments(home); var client = new Client(_ => Task.FromResult(Json(new { active = true, delivery = "accepted" })));
        PushStatus status;
        await using (var bridge = new PushBridge(documents, Relay, () => "synthetic-server", _ => true, client, clock))
        {
            await bridge.InitializeAsync(Ct); status = await bridge.RegisterAsync("phone", new string('a', 100), key, ct: Ct); await bridge.ConfirmAsync("phone", status.BindingId, new string('a', 43), ct: Ct);
            await bridge.EnqueueAsync(new("completed", "synthetic-chat", "original-event", "Original chat title 🌍"), ct: Ct);
        }
        using var state = JsonDocument.Parse((await documents.ReadAsync("push-v1.json", 4 * 1024 * 1024, Ct))!); var row = (JsonObject)Own(state.RootElement.GetProperty("outbox")[0])!; var plain = Decrypt(key, status.BindingId, "original-event", row["sealed"]!.GetValue<string>());
        await File.WriteAllTextAsync(Path.Combine(Fixtures, "csharp-push-bridge.json"), JsonSerializer.Serialize(new { now, key, status.HostId, status.BindingId, plain }, ApiJson.Wire), Ct);
    }
    [Theory]
    [InlineData("/register")]
    [InlineData("/confirm")]
    [InlineData("/test")]
    [InlineData("/disable")]
    public async Task PushRootArrayPrevalidationMatchesActualFastifyForEveryMutation(string route)
    {
        using var corpus = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "push-http-cases.json"), Ct));
        var row = corpus.RootElement.EnumerateArray().First(item => item.GetProperty("configured").GetBoolean());
        var step = row.GetProperty("steps").EnumerateArray().Single(item => item.GetProperty("action").GetProperty("route").GetString() == route && item.GetProperty("action").TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.Array && body.GetArrayLength() > 0);
        using var home = new TestDirectory(); Directory.CreateDirectory(home.Root); File.Copy(Path.Combine(row.GetProperty("home").GetString()!, "devices.json"), Path.Combine(home.Root, "devices.json"));
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(1800000000000) };
        await using var server = new ServerFixture { StateDirectory = home.Root, PushRelay = Relay, ConfigureServices = services => { services.AddSingleton<TimeProvider>(clock); services.AddSingleton<IPushRelayClient>(new Client(_ => throw new InvalidOperationException("Invalid array cannot reach relay."))); } };
        using var http = server.CreateClient(); using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/push" + route) { Content = new StringContent("[{}]", Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new("Bearer", row.GetProperty("sessions")[0].GetProperty("accessToken").GetString());
        using var response = await http.SendAsync(request, Ct); Assert.Equal(step.GetProperty("status").GetInt32(), (int)response.StatusCode); using var bodyJson = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)); Match(step.GetProperty("body"), bodyJson.RootElement);
    }
    [Fact]
    public async Task PushReenrollmentWaitsForRevokeWhilePublicStatusRemainsResponsiveAndAdmissionIsRechecked()
    {
        var documents = new MemoryDocuments(); var entered = Signal(); var release = Signal(); var clock = new TestClock(); var source = "old"; var actions = new List<string>();
        var client = new Client(async envelope => { var action = envelope["action"]!.GetValue<string>(); actions.Add(action); if (action == "revoke") { entered.TrySetResult(); await release.Task; } return Json(new { active = true }); });
        await using var bridge = new PushBridge(documents, Relay, () => "server", _ => true, client, clock); await bridge.InitializeAsync(Ct); var cipherKey = PushProtocol.Encode(RandomNumberGenerator.GetBytes(32));
        var status = await bridge.RegisterAsync("phone", new string('a', 100), cipherKey, ct: Ct); var disabling = bridge.DisableAsync("phone", ct: Ct); await entered.Task.WaitAsync(Ct);
        var waiting = Signal(); var accepted = false;
        var registering = bridge.RegisterAsync("phone", new string('b', 100), cipherKey, async () => { waiting.TrySetResult(); if (source != "old") throw ApiFault.SourceChanged(); accepted = true; }, Ct);
        try
        {
            Assert.Null((await bridge.StatusAsync("phone", Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct)).RegisteredAt); Assert.False(waiting.Task.IsCompleted); source = "new";
        }
        finally { release.TrySetResult(); await disabling; }
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => registering)).Code); Assert.False(accepted); Assert.Equal(new[] { "register", "revoke" }, actions);
        Assert.Equal(status.HostId, (await bridge.StatusAsync("phone", Ct)).HostId);
    }
    [Theory]
    [InlineData("replace")]
    [InlineData("revoke")]
    [InlineData("source")]
    public async Task LatePushDeliveryCannotChangeReplacementRegistrationOrCrossRevocationAndSourceVerification(string change)
    {
        var documents = new MemoryDocuments(); var entered = Signal(); var release = Signal(); var clock = new TestClock(); var authorized = true; var sends = 0;
        var client = new Client(async envelope => { if (envelope["action"]!.GetValue<string>() == "send") { sends++; entered.TrySetResult(); await release.Task; throw new ApiFault(410, "push_token_invalid", "Synthetic refusal."); } return Json(new { active = true }); });
        await using var bridge = new PushBridge(documents, Relay, () => "server", _ => authorized, client, clock); await bridge.InitializeAsync(Ct); var cipherKey = PushProtocol.Encode(RandomNumberGenerator.GetBytes(32));
        var before = await bridge.RegisterAsync("phone", new string('a', 100), cipherKey, ct: Ct); await bridge.ConfirmAsync("phone", before.BindingId, new string('a', 43), ct: Ct); await bridge.EnqueueAsync(new("completed", "chat", "event"), ct: Ct);
        Task delivery;
        if (change == "revoke") delivery = bridge.TickAsync(async () => { entered.TrySetResult(); await release.Task; return true; });
        else delivery = bridge.TickAsync();
        await entered.Task.WaitAsync(Ct);
        try
        {
            if (change == "replace") { await bridge.RegisterAsync("phone", new string('b', 100), cipherKey, ct: Ct); await bridge.ConfirmAsync("phone", before.BindingId, new string('a', 43), ct: Ct); }
            else if (change == "revoke") authorized = false;
            else await bridge.ClearSourceAsync();
        }
        finally { release.TrySetResult(); await delivery; }
        var after = await bridge.StatusAsync("phone", Ct); Assert.Equal(before.BindingId, after.BindingId); Assert.True(after.Active); Assert.Null(after.LastError); Assert.Equal(change == "revoke" ? 0 : 1, sends);
    }
    [Fact]
    public async Task PushDispatchRequiresDurableOutboxAndShutdownDrainsAdmittedWritesWithoutPublishingPrivateData()
    {
        var documents = new MemoryDocuments(); var clock = new TestClock(); var calls = 0; var entered = Signal(); var release = Signal();
        var client = new Client(async envelope => { calls++; if (envelope["action"]!.GetValue<string>() == "send") { entered.TrySetResult(); await release.Task; } return Json(new { active = true, delivery = "accepted" }); });
        var bridge = new PushBridge(documents, Relay, () => "server", _ => true, client, clock); await bridge.InitializeAsync(Ct); var cipherKey = PushProtocol.Encode(RandomNumberGenerator.GetBytes(32));
        var before = await bridge.RegisterAsync("phone", new string('a', 100), cipherKey, ct: Ct); await bridge.ConfirmAsync("phone", before.BindingId, new string('a', 43), ct: Ct); await bridge.EnqueueAsync(new("input", "chat", "event", "PRIVATE_CHAT_TITLE"), ct: Ct);
        documents.RefuseWrites = true; await Assert.ThrowsAsync<IOException>(() => bridge.TickAsync()); Assert.Equal(2, calls); documents.RefuseWrites = false; clock.Now = clock.Now.AddSeconds(11);
        var sending = bridge.TickAsync(); await entered.Task.WaitAsync(Ct); var drain = bridge.DisposeAsync().AsTask(); Assert.False(drain.IsCompleted);
        try { Assert.Equal("server_closing", (await Assert.ThrowsAsync<ApiFault>(() => bridge.EnqueueAsync(new("input", "chat", "later"), ct: Ct))).Code); }
        finally { release.TrySetResult(); await sending; await drain; }
        Assert.DoesNotContain("PRIVATE_CHAT_TITLE", Encoding.UTF8.GetString(documents.Data["push-v1.json"])); Assert.Equal(3, calls);
    }
    private sealed class HeldDocuments : IPrivateDocuments
    {
        internal readonly MemoryDocuments Inner = new(); internal bool Hold;
        internal readonly TaskCompletionSource Entered = Signal(), Release = Signal();
        public Task<byte[]?> ReadAsync(string path, int maximum, CancellationToken ct = default) => Inner.ReadAsync(path, maximum, ct);
        public async Task WriteAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken ct = default)
        { if (Hold && path == "push-v1.json") { Entered.TrySetResult(); await Release.Task; } await Inner.WriteAsync(path, bytes, ct); }
    }
    [Theory]
    [InlineData("register")]
    [InlineData("send")]
    public async Task PushShutdownRefusesNewRelayBytesAfterAHeldDurablePublication(string action)
    {
        var documents = new HeldDocuments(); var clock = new TestClock(); var calls = 0;
        var client = new Client(_ => { calls++; return Task.FromResult(Json(new { active = true, delivery = "accepted" })); });
        var bridge = new PushBridge(documents, Relay, () => "server", _ => true, client, clock); await bridge.InitializeAsync(Ct); var cipherKey = PushProtocol.Encode(RandomNumberGenerator.GetBytes(32));
        if (action == "send")
        {
            var status = await bridge.RegisterAsync("phone", new string('a', 100), cipherKey, ct: Ct); await bridge.ConfirmAsync("phone", status.BindingId, new string('a', 43), ct: Ct); await bridge.EnqueueAsync(new("completed", "chat", "event"), ct: Ct);
        }
        var before = calls; documents.Hold = true;
        var writing = action == "send" ? bridge.TickAsync() : bridge.RegisterAsync("phone", new string('a', 100), cipherKey, ct: Ct);
        await documents.Entered.Task.WaitAsync(Ct); var drain = bridge.DisposeAsync().AsTask(); Assert.False(drain.IsCompleted); documents.Release.TrySetResult();
        if (action == "register") Assert.Equal("server_closing", (await Assert.ThrowsAsync<ApiFault>(() => writing)).Code); else await writing;
        await drain; Assert.Equal(before, calls);
        using var saved = JsonDocument.Parse(documents.Inner.Data["push-v1.json"]); Assert.Equal(action == "send" ? 1 : 0, saved.RootElement.GetProperty("outbox").GetArrayLength());
    }
}
