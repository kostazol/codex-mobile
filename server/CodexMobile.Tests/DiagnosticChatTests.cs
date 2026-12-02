using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Push;
using CodexMobile.Server.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

public sealed class DiagnosticChatTests
{
    private const string Thread = "00000000-0000-4000-8000-000000000001";
    private const string Ordinary = "00000000-0000-4000-8000-000000000002";
    private const string Run = "10000000-0000-4000-8000-000000000001";
    private const string Title = "TEST 2026-11-15 — queue — 10000000";
    private const string Relay = "https://synthetic-relay.invalid";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private sealed class Client : IPushRelayClient
    {
        internal readonly List<string> Sent = [];
        public Task<JsonElement> CallAsync(JsonObject envelope, CancellationToken ct)
        {
            if (envelope["action"]!.GetValue<string>() == "send") Sent.Add(envelope["payload"]!["eventId"]!.GetValue<string>());
            return Task.FromResult(JsonSerializer.SerializeToElement(new { active = true, delivery = "accepted" }));
        }
    }
    private static async Task Pair(PushBridge bridge, string device = "phone")
    {
        var key = PushProtocol.Encode(RandomNumberGenerator.GetBytes(32));
        var status = await bridge.RegisterAsync(device, new string('a', 100), key, ct: Ct);
        await bridge.ConfirmAsync(device, status.BindingId, new string('a', 43), ct: Ct);
    }
    private static JsonArray Outbox(MemoryDocuments documents) => JsonNode.Parse(documents.Data["push-v1.json"])!["outbox"]!.AsArray();

    [Fact]
    public async Task ExactDiagnosticRegistrationSurvivesRestartAndRejectsRebinding()
    {
        var documents = new MemoryDocuments(); var chats = new DiagnosticChats(documents); await chats.InitializeAsync(Ct);
        Assert.False(chats.Suppresses(Thread));
        var registered = await chats.RegisterAsync(Thread, Run, Title, Ct);
        Assert.True(chats.Suppresses(Thread)); Assert.False(chats.Suppresses(Ordinary));
        Assert.Equal(registered, await chats.RegisterAsync(Thread, Run, Title, Ct));
        var reopened = new DiagnosticChats(documents); await reopened.InitializeAsync(Ct);
        Assert.True(reopened.Suppresses(Thread));
        var conflict = await Assert.ThrowsAsync<ApiFault>(() => reopened.RegisterAsync(Thread, Run, "TEST 2026-11-15 — renamed — 10000000", Ct));
        Assert.Equal(409, conflict.Status); Assert.True(reopened.Suppresses(Thread));
    }

    [Theory]
    [InlineData("TEST 2026-02-30 — queue — 10000000")]
    [InlineData("TEST 2026-11-15 — queue — 20000000")]
    [InlineData("Test 2026-11-15 — queue — 10000000")]
    [InlineData("TEST 2026-11-15 —  — 10000000")]
    [InlineData("TEST 2026-11-15 — queue\n — 10000000")]
    public async Task InvalidDiagnosticNamesNeverPublishAnExclusion(string title)
    {
        var documents = new MemoryDocuments(); var chats = new DiagnosticChats(documents); await chats.InitializeAsync(Ct);
        var error = await Assert.ThrowsAsync<ApiFault>(() => chats.RegisterAsync(Thread, Run, title, Ct));
        Assert.Equal(400, error.Status); Assert.False(chats.Suppresses(Thread)); Assert.False(documents.Data.ContainsKey(DiagnosticChats.DocumentPath));
    }

    [Fact]
    public async Task FailedRegistrationCannotAcknowledgeQuietAndCanBeReconciledAfterRestart()
    {
        var documents = new MemoryDocuments(); var chats = new DiagnosticChats(documents); await chats.InitializeAsync(Ct);
        documents.RefuseAfterPublication = true;
        await Assert.ThrowsAsync<IOException>(() => chats.RegisterAsync(Thread, Run, Title, Ct));
        Assert.False(chats.Suppresses(Thread));
        documents.RefuseAfterPublication = false;
        var reopened = new DiagnosticChats(documents); await reopened.InitializeAsync(Ct);
        Assert.True(reopened.Suppresses(Thread)); await reopened.RegisterAsync(Thread, Run, Title, Ct);
    }

    [Theory]
    [InlineData("{\"schema\":2,\"chats\":[]}")]
    [InlineData("{\"schema\":1,\"chats\":[{\"threadId\":\"invalid\",\"runId\":\"invalid\",\"title\":\"invalid\"}]}")]
    public async Task InvalidPrivateRegistryCannotSilentlyResetDiagnosticExclusions(string data)
    {
        var documents = new MemoryDocuments(); documents.Data[DiagnosticChats.DocumentPath] = Encoding.UTF8.GetBytes(data);
        var chats = new DiagnosticChats(documents);
        await Assert.ThrowsAsync<InvalidDataException>(() => chats.InitializeAsync(Ct));
        Assert.Throws<InvalidOperationException>(() => chats.Suppresses(Thread));
        Assert.Equal(data, Encoding.UTF8.GetString(documents.Data[DiagnosticChats.DocumentPath]));
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("input")]
    public async Task RegisteredDiagnosticEventsNeverReachAnyProductionPhone(string kind)
    {
        var documents = new MemoryDocuments(); var chats = new DiagnosticChats(documents); var client = new Client();
        await using var bridge = new PushBridge(documents, Relay, () => "server", _ => true, client, new TestClock(), diagnosticChats: chats);
        await bridge.InitializeAsync(Ct); await Pair(bridge); await Pair(bridge, "other-phone");
        await chats.RegisterAsync(Thread, Run, Title, Ct);
        await bridge.EnqueueAsync(new(kind, Thread, "diagnostic", "A later automatic rename"), ct: Ct);
        await bridge.TickAsync(); Assert.Empty(client.Sent); Assert.Empty(Outbox(documents));
        Assert.True((await bridge.StatusAsync("phone", Ct)).Active); Assert.True((await bridge.StatusAsync("other-phone", Ct)).Active);
    }

    [Fact]
    public async Task PendingDiagnosticEventsAreRemovedAfterRegistrationWithoutClearingOrdinaryEvents()
    {
        var documents = new MemoryDocuments(); var chats = new DiagnosticChats(documents); var client = new Client();
        await using var bridge = new PushBridge(documents, Relay, () => "server", _ => true, client, new TestClock(), diagnosticChats: chats);
        await bridge.InitializeAsync(Ct); await Pair(bridge);
        await bridge.EnqueueAsync(new("completed", Thread, "diagnostic-before-registration"), ct: Ct);
        await bridge.EnqueueAsync(new("input", Ordinary, "ordinary"), ct: Ct);
        await chats.RegisterAsync(Thread, Run, Title, Ct);
        await bridge.TickAsync(); Assert.Equal(["ordinary"], client.Sent); Assert.Empty(Outbox(documents));
    }

    [Fact]
    public async Task RestartRetainsSuppressionForPreviouslyQueuedEventsAndLeavesLegacyRowsUsable()
    {
        var documents = new MemoryDocuments(); var client = new Client();
        await using (var first = new PushBridge(documents, Relay, () => "server", _ => true, client, new TestClock(), diagnosticChats: new DiagnosticChats(documents)))
        {
            await first.InitializeAsync(Ct); await Pair(first);
            await first.EnqueueAsync(new("completed", Thread, "diagnostic-before-restart"), ct: Ct);
            await first.EnqueueAsync(new("input", Ordinary, "legacy-ordinary"), ct: Ct);
            var state = JsonNode.Parse(documents.Data["push-v1.json"])!.AsObject();
            var rows = state["outbox"]!.AsArray();
            Assert.Equal(DiagnosticChats.ThreadKey(Thread), rows[0]!["threadKey"]!.GetValue<string>());
            rows[1]!.AsObject().Remove("threadKey");
            documents.Data["push-v1.json"] = Encoding.UTF8.GetBytes(state.ToJsonString());
        }
        var reopened = new DiagnosticChats(documents); await reopened.RegisterAsync(Thread, Run, Title, Ct);
        await using var second = new PushBridge(documents, Relay, () => "server", _ => true, client, new TestClock(), diagnosticChats: reopened);
        await second.InitializeAsync(Ct); await second.TickAsync();
        Assert.Equal(["legacy-ordinary"], client.Sent); Assert.Empty(Outbox(documents)); Assert.True((await second.StatusAsync("phone", Ct)).Active);
    }

    [Fact]
    public async Task FinalRelayAdmissionRechecksDiagnosticRegistrationAfterAWait()
    {
        var documents = new MemoryDocuments(); var chats = new DiagnosticChats(documents); var client = new Client();
        await using var bridge = new PushBridge(documents, Relay, () => "server", _ => true, client, new TestClock(), diagnosticChats: chats);
        await bridge.InitializeAsync(Ct); await Pair(bridge);
        await bridge.EnqueueAsync(new("completed", Thread, "diagnostic-in-flight"), ct: Ct);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tick = bridge.TickAsync(async () => { entered.SetResult(); await release.Task; return true; });
        await entered.Task.WaitAsync(Ct); await chats.RegisterAsync(Thread, Run, Title, Ct); release.SetResult();
        await tick; await bridge.TickAsync(); Assert.Empty(client.Sent); Assert.Empty(Outbox(documents));
    }

    [Fact]
    public async Task OrdinaryChatsWithTestLookingNamesAndExplicitSelfTestsRemainEnabled()
    {
        var documents = new MemoryDocuments(); var chats = new DiagnosticChats(documents); var client = new Client();
        await using var bridge = new PushBridge(documents, Relay, () => "server", _ => true, client, new TestClock(), diagnosticChats: chats);
        await bridge.InitializeAsync(Ct); await Pair(bridge);
        await chats.RegisterAsync(Thread, Run, Title, Ct);
        await bridge.EnqueueAsync(new("completed", Ordinary, "ordinary", Title), ct: Ct); await bridge.TickAsync();
        await bridge.TestAsync("phone", ct: Ct);
        Assert.Equal(2, client.Sent.Count); Assert.Equal("ordinary", client.Sent[0]);
        Assert.True((await bridge.StatusAsync("phone", Ct)).Active);
        var state = Encoding.UTF8.GetString(documents.Data["push-v1.json"]);
        Assert.DoesNotContain(Ordinary, state, StringComparison.Ordinal); Assert.DoesNotContain(Title, state, StringComparison.Ordinal);
    }

    [Fact]
    public async Task IsolatedEmulatorPushDoesNotInheritProductionExclusionsOrPhoneTargets()
    {
        var production = new DiagnosticChats(new MemoryDocuments()); await production.RegisterAsync(Thread, Run, Title, Ct);
        var documents = new MemoryDocuments(); var isolated = new DiagnosticChats(documents); var client = new Client();
        await using var bridge = new PushBridge(documents, Relay, () => "test-server", id => id == "emulator", client, new TestClock(), diagnosticChats: isolated);
        await bridge.InitializeAsync(Ct); await Pair(bridge, "emulator");
        await bridge.EnqueueAsync(new("completed", Thread, "emulator-only", Title), "emulator", ct: Ct); await bridge.TickAsync();
        Assert.Equal(["emulator-only"], client.Sent); Assert.True(production.Suppresses(Thread)); Assert.False(isolated.Suppresses(Thread));
    }

    [Fact(Timeout = 30000)]
    public async Task RegistrationRequiresRealLoopbackPcAuthorityAndIsDurableBeforeItsAcknowledgement()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new ServerFixture { MobileListener = new() { Address = "192.0.2.11", AllowedPeers = ["192.0.2.1"] } };
        server.UseRealHttp(); using var anonymous = server.CreateClient(); using var pc = server.Pc(); var (paired, _) = await server.Phone(); using var phone = paired;
        var body = new { threadId = Thread, runId = Run, title = Title };
        using var denied = await anonymous.PostAsJsonAsync("/internal/diagnostic-chats", body, ct); Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var phoneDenied = await phone.PostAsJsonAsync("/internal/diagnostic-chats", body, Ct); Assert.Equal(HttpStatusCode.Unauthorized, phoneDenied.StatusCode);
        using var forged = server.Pc(); forged.DefaultRequestHeaders.Add("x-fixture-remote", "true"); forged.DefaultRequestHeaders.Add("x-forwarded-for", "127.0.0.1");
        using var remoteDenied = await forged.PostAsJsonAsync("/internal/diagnostic-chats", body, Ct); Assert.Equal(HttpStatusCode.Unauthorized, remoteDenied.StatusCode);
        using var lan = server.Pc(); lan.DefaultRequestHeaders.Add("x-fixture-lan", "true"); lan.DefaultRequestHeaders.Add("x-fixture-remote", "true");
        using var hidden = await lan.PostAsJsonAsync("/internal/diagnostic-chats", body, Ct); Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var duplicated = server.Pc(); duplicated.DefaultRequestHeaders.Add("x-pc-admin", server.Services.GetRequiredService<ServerLifetime>().AdminToken);
        using var duplicateDenied = await duplicated.PostAsJsonAsync("/internal/diagnostic-chats", body, Ct); Assert.Equal(HttpStatusCode.Unauthorized, duplicateDenied.StatusCode);
        using var response = await pc.PostAsJsonAsync("/internal/diagnostic-chats", body, Ct); response.EnsureSuccessStatusCode();
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        using var result = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(Ct)); Assert.True(result.RootElement.GetProperty("pushSuppressed").GetBoolean());
        var documents = server.Services.GetRequiredService<IPrivateDocuments>(); var reopened = new DiagnosticChats(documents); await reopened.InitializeAsync(Ct); Assert.True(reopened.Suppresses(Thread));
        using var repeat = await pc.PostAsJsonAsync("/internal/diagnostic-chats", body, Ct); repeat.EnsureSuccessStatusCode();
        using var invalid = await pc.PostAsJsonAsync("/internal/diagnostic-chats", new { threadId = Ordinary, runId = Run, title = Title, unmute = true }, Ct); Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var noDelete = await pc.DeleteAsync("/internal/diagnostic-chats", Ct); Assert.Equal(HttpStatusCode.MethodNotAllowed, noDelete.StatusCode);
    }
}
