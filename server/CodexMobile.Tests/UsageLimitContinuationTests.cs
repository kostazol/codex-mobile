using System.Net;
using System.Net.Http.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Status;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

public sealed class UsageLimitContinuationTests
{
    private const string Route = "/v1/threads/chat/usage-limit-continuation";
    private const string Turn = "failed-turn";

    [Fact(Timeout = 30000)]
    public async Task WatchSurvivesBridgeRestartAndResumesOnlyAfterPositiveQuotaRead()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var state = Path.Combine(directory.Root, "state");
        var source = new UsageSource();
        await using (var server = new ServerFixture { StateDirectory = state, OverrideSource = source })
        {
            var (phone, session) = await server.Phone();
            using var client = phone;
            Assert.True(session.Capabilities.UsageLimitContinuation);
            Assert.Null(await ReadAsync(client, ct));
            Assert.Equal("waiting", (await ScheduleAsync(client, Turn, ct)).Status);
            Assert.Equal(0, source.Dispatched);
        }

        await using var reopened = new ServerFixture { StateDirectory = state, OverrideSource = source };
        var (otherPhone, _) = await reopened.Phone();
        using var other = otherPhone;
        var worker = reopened.Services.GetRequiredService<UsageLimitContinuations>();
        Assert.Equal("waiting", (await ReadAsync(other, ct))?.Status);
        await worker.ProcessAsync(ct);
        Assert.Equal(0, source.Dispatched);
        source.Allowed = false;
        source.ResetAt = DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeMilliseconds();
        await worker.ProcessAsync(ct);
        Assert.Equal(0, source.Dispatched);
        Assert.Null((await ReadAsync(other, ct))?.ResetAt);
        source.Allowed = true;
        await worker.ProcessAsync(ct);
        await worker.ProcessAsync(ct);
        Assert.Equal(1, source.Dispatched);
        Assert.Equal("resumed", (await ReadAsync(other, ct))?.Status);
        Assert.Equal("resumed", (await ScheduleAsync(other, Turn, ct)).Status);
    }

    [Fact(Timeout = 30000)]
    public async Task CancelIsExactAndSourceChangesRetireOldWatches()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = new UsageSource();
        await using var server = new ServerFixture { OverrideSource = source };
        var (phone, _) = await server.Phone();
        using var client = phone;
        await ScheduleAsync(client, Turn, ct);
        using var wrong = await client.DeleteAsync(Route + "?turnId=other", ct);
        wrong.EnsureSuccessStatusCode();
        Assert.Equal(Turn, (await ReadAsync(client, ct))?.TurnId);
        using var cancel = await client.DeleteAsync(Route + "?turnId=" + Turn, ct);
        cancel.EnsureSuccessStatusCode();
        Assert.Null(await ReadAsync(client, ct));
        var worker = server.Services.GetRequiredService<UsageLimitContinuations>();
        source.Allowed = true;
        await worker.ProcessAsync(ct);
        Assert.Equal(0, source.Dispatched);

        await ScheduleAsync(client, Turn, ct);
        source.Epoch = "new-account";
        await worker.ProcessAsync(ct);
        Assert.Null(await ReadAsync(client, ct));
        source.Epoch = "original";
        await worker.ProcessAsync(ct);
        Assert.Equal("stale", (await ReadAsync(client, ct))?.Status);
        Assert.Equal(0, source.Dispatched);
    }

    [Fact(Timeout = 30000)]
    public async Task JournalDoesNotResendAnUnacknowledgedContinuation()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = new UsageSource { Allowed = true, LoseAcknowledgement = true };
        await using var server = new ServerFixture { OverrideSource = source };
        var (phone, _) = await server.Phone();
        using var client = phone;
        await ScheduleAsync(client, Turn, ct);
        var worker = server.Services.GetRequiredService<UsageLimitContinuations>();
        await worker.ProcessAsync(ct);
        Assert.Equal("uncertain", (await ReadAsync(client, ct))?.Status);
        Assert.Equal("uncertain", (await ScheduleAsync(client, Turn, ct)).Status);
        await worker.ProcessAsync(ct);
        Assert.Equal(1, source.Dispatched);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProviderMeasurementsRequireObservedExhaustionAndTheSameKey(bool rotateKey)
    {
        var ct = TestContext.Current.CancellationToken;
        var source = new UsageSource { Allowed = true, QuotaAuthority = "key-one" };
        await using var server = new ServerFixture { OverrideSource = source };
        var (phone, _) = await server.Phone();
        using var client = phone;
        await ScheduleAsync(client, Turn, ct);
        var worker = server.Services.GetRequiredService<UsageLimitContinuations>();
        await worker.ProcessAsync(ct);
        Assert.Equal(0, source.Dispatched);
        source.Allowed = false;
        await worker.ProcessAsync(ct);
        source.Allowed = null;
        await worker.ProcessAsync(ct);
        Assert.Equal(0, source.Dispatched);
        source.Allowed = true;
        if (rotateKey) source.QuotaAuthority = "key-two";
        await worker.ProcessAsync(ct);
        await worker.ProcessAsync(ct);
        Assert.Equal(rotateKey ? 0 : 1, source.Dispatched);
        Assert.Equal(rotateKey ? "stale" : "resumed", (await ReadAsync(client, ct))?.Status);
    }

    private static async Task<UsageLimitContinuation?> ReadAsync(HttpClient client, CancellationToken ct) =>
        (await client.GetFromJsonAsync<UsageLimitContinuationPage>(Route, ApiJson.Wire, ct))!.Continuation;

    private static async Task<UsageLimitContinuation> ScheduleAsync(HttpClient client, string turnId, CancellationToken ct)
    {
        using var response = await client.PutAsJsonAsync(Route, new { turnId }, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<UsageLimitContinuationPage>(ApiJson.Wire, ct))!.Continuation!;
    }

    private sealed class UsageSource : ICodexSource, IUsageLimitContinuationSource
    {
        public string Epoch { get; set; } = "original";
        public bool? Allowed { get; set; }
        public string? QuotaAuthority { get; set; }
        public long? ResetAt { get; set; }
        public bool LoseAcknowledgement { get; init; }
        public int Dispatched { get; private set; }
        public Capabilities Capabilities => new() { UsageLimitContinuation = true };
        public SourceHealth Health => new("ready", null);
        public Task<string> IdentityAsync(CancellationToken ct) => Task.FromResult(Epoch);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<UsageLimitContinuationReadiness> CheckUsageLimitContinuationAsync(string threadId, string turnId, string epoch, CancellationToken ct) =>
            Task.FromResult(new UsageLimitContinuationReadiness(Allowed, ResetAt, QuotaAuthority));

        public Task<Func<Action, Task>> PrepareUsageLimitContinuationAsync(string threadId, string turnId, string epoch, CancellationToken ct, string? quotaAuthority = null) =>
            Task.FromResult<Func<Action, Task>>(check =>
            {
                check();
                Assert.Equal(true, Allowed);
                Assert.Equal(QuotaAuthority, quotaAuthority);
                Dispatched++;
                if (LoseAcknowledgement) throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost acknowledgement.");
                return Task.CompletedTask;
            });
    }
}
