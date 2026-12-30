using System.Net.Http.Json;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Observation;
using CodexMobile.Core.Queues;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeDesktopCompatibilityHttpTests
{
    private sealed class FaultSource(bool incompatibleRead) : ICodexSource, ISourceSnapshotProvider, IActivitySource, IChatMessageSource, IChatQueueSource
    {
        private readonly ChatFixtureSource inner = new();
        public int EnqueueCalls { get; private set; }
        public Capabilities Capabilities => new() { Commands = true, MessageQueue = true, Activity = true };
        public SourceHealth Health => inner.Health;
        public Task<string> IdentityAsync(CancellationToken ct) => inner.IdentityAsync(ct);
        public SourceSnapshot CaptureSnapshot(string epoch) => inner.CaptureSnapshot(epoch);
        public Task<ActivitySnapshot> ActivityAsync(string id, string epoch, CancellationToken ct) => throw new ApiFault(503,
            incompatibleRead ? "desktop_incompatible" : "desktop_unavailable", "Synthetic Desktop read refusal.", true)
        { RequiredAction = incompatibleRead ? "adapt_pc_server" : null };
        public Task<CommandAction> SendAsync(string id, MessageRequest message, ResolvedUpload[] files, CommandContext authority, bool idleOnly, CancellationToken ct) => inner.SendAsync(id, message, files, authority, idleOnly, ct);
        public Task<bool> QueueReadyAsync(string id, string epoch, CancellationToken ct) => inner.QueueReadyAsync(id, epoch, ct);
        public Task<QueuePage> ReadQueueAsync(string id, string epoch, CancellationToken ct) => inner.ReadQueueAsync(id, epoch, ct);
        public async Task<CommandAction> EnqueueAsync(string id, MessageRequest message, ResolvedUpload[] files, CommandContext authority, CancellationToken ct)
        {
            await authority.Admit(); authority.Check(); EnqueueCalls++;
            throw new ApiFault(422, "command_rejected", "Synthetic Desktop queue compatibility refusal.", true) { RequiredAction = "adapt_pc_server" };
        }
        public Task MutateQueueAsync(string id, QueueMutationRequest request, CommandContext authority, IQueueClaimCheckpoints? hooks, CancellationToken ct) => inner.MutateQueueAsync(id, request, authority, hooks, ct);
        public Task ClaimQueueAsync(string id, string itemId, string expectedRevision, CommandContext authority, IQueueClaimCheckpoints hooks, CancellationToken ct) => inner.ClaimQueueAsync(id, itemId, expectedRevision, authority, hooks, ct);
        public Task RecoverQueueAsync(string id, JsonElement original, bool immediate, CommandContext authority, CancellationToken ct) => inner.RecoverQueueAsync(id, original, immediate, authority, ct);
        public Task<QueueEvidence> InspectQueueAsync(string id, JsonElement[] originals, string epoch, Func<Task> authorize, CancellationToken ct) => inner.InspectQueueAsync(id, originals, epoch, authorize, ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private static async Task AssertError(HttpResponseMessage response, int status, string code, string message, bool requiresAdaptation, CancellationToken ct)
    {
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        Assert.True(response.Headers.CacheControl!.NoStore);
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct)); var body = document.RootElement;
        Assert.Equal(requiresAdaptation ? 4 : 3, body.EnumerateObject().Count());
        Assert.Equal(code, body.GetProperty("error").GetString()); Assert.Equal(message, body.GetProperty("message").GetString());
        Assert.True(body.GetProperty("retryable").GetBoolean());
        if (requiresAdaptation) Assert.Equal("adapt_pc_server", body.GetProperty("requiredAction").GetString());
        else Assert.False(body.TryGetProperty("requiredAction", out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActivityHttpDistinguishesCompatibilityMetadataFromOrdinaryUnavailability(bool incompatible)
    {
        var ct = TestContext.Current.CancellationToken; var source = new FaultSource(incompatible);
        await using var server = new ServerFixture { OverrideSource = source }; var (phone, _) = await server.Phone(); using var client = phone;
        using var response = await client.GetAsync("/v1/threads/chat/activity?view=compact", ct);
        await AssertError(response, 503, incompatible ? "desktop_incompatible" : "desktop_unavailable", "Synthetic Desktop read refusal.", incompatible, ct);
        Assert.Equal(0, source.EnqueueCalls);
    }

    [Fact(Timeout = 30000)]
    public async Task QueueHttpKeepsCompatibilityMetadataOnTheStoredExactOperationRefusal()
    {
        var ct = TestContext.Current.CancellationToken; var source = new FaultSource(false);
        await using var server = new ServerFixture { OverrideSource = source }; var (phone, _) = await server.Phone(); using var client = phone;
        var request = new MessageRequest(Guid.NewGuid().ToString(), "Synthetic queued request", null, null, [], [], Delivery: "queue");
        using var first = await client.PostAsJsonAsync("/v1/threads/chat/messages", request, ApiJson.Wire, ct);
        await AssertError(first, 422, "command_rejected", "Synthetic Desktop queue compatibility refusal.", true, ct);
        using var replay = await client.PostAsJsonAsync("/v1/threads/chat/messages", request, ApiJson.Wire, ct);
        await AssertError(replay, 422, "command_rejected", "Synthetic Desktop queue compatibility refusal.", true, ct);
        Assert.Equal(1, source.EnqueueCalls);
    }
}
