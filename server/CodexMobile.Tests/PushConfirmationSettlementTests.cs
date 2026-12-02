using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Push;
using Xunit;

namespace CodexMobile.Tests;

public sealed class PushConfirmationSettlementTests
{
    private const string Relay = "https://synthetic-relay.invalid";
    private sealed class RelayClient : IPushRelayClient
    {
        public List<string> Calls { get; } = [];
        public Task<JsonElement> CallAsync(JsonObject envelope, CancellationToken ct)
        {
            Calls.Add(envelope["action"]!.GetValue<string>());
            return Task.FromResult(JsonSerializer.SerializeToElement(new { active = true, delivery = "accepted" }));
        }
    }
    private static PushBridge Create(IPrivateDocuments documents, RelayClient relay, TestClock clock) =>
        new(documents, Relay, () => "synthetic-server", _ => true, relay, clock);

    private sealed class HeldDocuments : IPrivateDocuments
    {
        public MemoryDocuments Inner { get; } = new();
        public bool Hold;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<byte[]?> ReadAsync(string path, int maximumBytes, CancellationToken ct = default) => Inner.ReadAsync(path, maximumBytes, ct);
        public async Task WriteAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken ct = default)
        {
            if (Hold) { Entered.TrySetResult(); await Release.Task.WaitAsync(ct); }
            await Inner.WriteAsync(path, bytes, ct);
        }
    }

    [Fact(Timeout = 30000)]
    public async Task FailedConfirmationCommitCannotPublishActiveOrGainTargetsAndRestartRetainsInactiveRegistration()
    {
        var ct = TestContext.Current.CancellationToken;
        var documents = new MemoryDocuments(); var relay = new RelayClient(); var clock = new TestClock();
        await using var bridge = Create(documents, relay, clock); await bridge.InitializeAsync(ct);
        var registered = await bridge.RegisterAsync("phone", new string('a', 100), PushProtocol.Encode(RandomNumberGenerator.GetBytes(32)), ct: ct);
        var before = documents.Data["push-v1.json"].ToArray(); documents.RefuseWrites = true;

        await Assert.ThrowsAsync<IOException>(() => bridge.ConfirmAsync("phone", registered.BindingId, new string('a', 43), ct: ct));
        Assert.Equal(before, documents.Data["push-v1.json"]);
        Assert.False((await bridge.StatusAsync("phone", ct)).Active);
        Assert.False(bridge.HasTargets());

        var restartedDocuments = new MemoryDocuments(); restartedDocuments.Data["push-v1.json"] = before;
        await using var restarted = Create(restartedDocuments, relay, clock); await restarted.InitializeAsync(ct);
        var status = await restarted.StatusAsync("phone", ct);
        Assert.False(status.Active); Assert.Equal(registered.BindingId, status.BindingId); Assert.Equal(registered.HostId, status.HostId);
        Assert.Equal(new[] { "register", "confirm" }, relay.Calls);
    }

    [Fact(Timeout = 30000)]
    public async Task ExactConfirmationRetryMustPersistPendingRelaySuccessWithoutRepeatingNetworkWork()
    {
        var ct = TestContext.Current.CancellationToken;
        var documents = new MemoryDocuments(); var relay = new RelayClient(); var clock = new TestClock();
        await using var bridge = Create(documents, relay, clock); await bridge.InitializeAsync(ct);
        var registered = await bridge.RegisterAsync("phone", new string('a', 100), PushProtocol.Encode(RandomNumberGenerator.GetBytes(32)), ct: ct);
        documents.RefuseWrites = true;
        Task Confirm() => bridge.ConfirmAsync("phone", registered.BindingId, new string('a', 43), ct: ct);

        await Assert.ThrowsAsync<IOException>(Confirm);
        await Assert.ThrowsAsync<IOException>(Confirm);
        Assert.False((await bridge.StatusAsync("phone", ct)).Active);
        Assert.Equal(new[] { "register", "confirm" }, relay.Calls);

        documents.RefuseWrites = false; await Confirm();
        Assert.True((await bridge.StatusAsync("phone", ct)).Active); Assert.True(bridge.HasTargets());
        await using var restarted = Create(documents, relay, clock); await restarted.InitializeAsync(ct);
        Assert.True((await restarted.StatusAsync("phone", ct)).Active);
        await Confirm(); Assert.Equal(new[] { "register", "confirm" }, relay.Calls);
    }

    [Fact(Timeout = 30000)]
    public async Task ConfirmationRemainsInactiveWhileDurableCommitIsHeld()
    {
        var ct = TestContext.Current.CancellationToken; var documents = new HeldDocuments(); var relay = new RelayClient(); var clock = new TestClock();
        await using var bridge = Create(documents, relay, clock); await bridge.InitializeAsync(ct);
        var registered = await bridge.RegisterAsync("phone", new string('a', 100), PushProtocol.Encode(RandomNumberGenerator.GetBytes(32)), ct: ct);
        var before = documents.Inner.Data["push-v1.json"].ToArray(); documents.Hold = true;
        var confirming = bridge.ConfirmAsync("phone", registered.BindingId, new string('a', 43), ct: ct);
        try
        {
            await documents.Entered.Task.WaitAsync(ct);
            Assert.False(confirming.IsCompleted); Assert.False((await bridge.StatusAsync("phone", ct)).Active); Assert.False(bridge.HasTargets());
            Assert.Equal(before, documents.Inner.Data["push-v1.json"]); Assert.Equal(new[] { "register", "confirm" }, relay.Calls);
        }
        finally { documents.Release.TrySetResult(); await confirming; }
        Assert.True((await bridge.StatusAsync("phone", ct)).Active);
        Assert.True(JsonNode.Parse(documents.Inner.Data["push-v1.json"])!["devices"]!["phone"]!["active"]!.GetValue<bool>());
    }

    [Fact(Timeout = 30000)]
    public async Task BackgroundSaveSettlesConfirmedRegistrationWithoutRepeatingRelayConfirmation()
    {
        var ct = TestContext.Current.CancellationToken; var documents = new MemoryDocuments(); var relay = new RelayClient(); var clock = new TestClock();
        await using var bridge = Create(documents, relay, clock); await bridge.InitializeAsync(ct);
        var registered = await bridge.RegisterAsync("phone", new string('a', 100), PushProtocol.Encode(RandomNumberGenerator.GetBytes(32)), ct: ct);
        documents.RefuseWrites = true;
        await Assert.ThrowsAsync<IOException>(() => bridge.ConfirmAsync("phone", registered.BindingId, new string('a', 43), ct: ct));
        await Assert.ThrowsAsync<IOException>(() => bridge.TickAsync());
        Assert.False((await bridge.StatusAsync("phone", ct)).Active); Assert.False(bridge.HasTargets());
        documents.RefuseWrites = false; await bridge.TickAsync();
        Assert.True((await bridge.StatusAsync("phone", ct)).Active); Assert.True(bridge.HasTargets());
        await using var restarted = Create(documents, relay, clock); await restarted.InitializeAsync(ct);
        Assert.True((await restarted.StatusAsync("phone", ct)).Active); Assert.Equal(new[] { "register", "confirm" }, relay.Calls);
    }

    [Fact(Timeout = 30000)]
    public async Task ReplacementRegistrationCannotInheritUncommittedConfirmation()
    {
        var ct = TestContext.Current.CancellationToken; var documents = new MemoryDocuments(); var relay = new RelayClient(); var clock = new TestClock();
        await using var bridge = Create(documents, relay, clock); await bridge.InitializeAsync(ct);
        var registered = await bridge.RegisterAsync("phone", new string('a', 100), PushProtocol.Encode(RandomNumberGenerator.GetBytes(32)), ct: ct);
        documents.RefuseWrites = true;
        await Assert.ThrowsAsync<IOException>(() => bridge.ConfirmAsync("phone", registered.BindingId, new string('a', 43), ct: ct));
        documents.RefuseWrites = false;
        var replaced = await bridge.RegisterAsync("phone", new string('b', 100), PushProtocol.Encode(RandomNumberGenerator.GetBytes(32)), ct: ct);
        Assert.False(replaced.Active); Assert.False(bridge.HasTargets()); Assert.Equal(new[] { "register", "confirm", "register" }, relay.Calls);
        Assert.True((await bridge.ConfirmAsync("phone", replaced.BindingId, new string('b', 43), ct: ct)).Active);
        Assert.Equal(new[] { "register", "confirm", "register", "confirm" }, relay.Calls);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingConfirmationSettlementStillRequiresCurrentDeviceAndSourceAuthority(bool sourceChanged)
    {
        var ct = TestContext.Current.CancellationToken; var documents = new MemoryDocuments(); var relay = new RelayClient(); var clock = new TestClock(); var authorized = true;
        await using var bridge = new PushBridge(documents, Relay, () => "synthetic-server", _ => authorized, relay, clock); await bridge.InitializeAsync(ct);
        var registered = await bridge.RegisterAsync("phone", new string('a', 100), PushProtocol.Encode(RandomNumberGenerator.GetBytes(32)), ct: ct);
        var before = documents.Data["push-v1.json"].ToArray(); documents.RefuseWrites = true;
        await Assert.ThrowsAsync<IOException>(() => bridge.ConfirmAsync("phone", registered.BindingId, new string('a', 43), ct: ct));
        documents.RefuseWrites = false; authorized = sourceChanged;
        Task Admit() { if (sourceChanged) throw ApiFault.SourceChanged(); return Task.CompletedTask; }
        var refused = await Assert.ThrowsAsync<ApiFault>(() => bridge.ConfirmAsync("phone", registered.BindingId, new string('a', 43), Admit, ct));
        Assert.Equal(sourceChanged ? "source_changed" : "push_binding_mismatch", refused.Code);
        Assert.Equal(before, documents.Data["push-v1.json"]); Assert.False((await bridge.StatusAsync("phone", ct)).Active);
        Assert.Equal(new[] { "register", "confirm" }, relay.Calls);
        authorized = true;
        Assert.True((await bridge.ConfirmAsync("phone", registered.BindingId, new string('a', 43), ct: ct)).Active);
        Assert.Equal(new[] { "register", "confirm" }, relay.Calls);
    }
}
