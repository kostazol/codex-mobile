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
    private const string SettingsRoute = "/v1/settings/usage-limit-continuation";
    private const string PcSettingsRoute = "/internal/settings/usage-limit-continuation";
    private const string Turn = "failed-turn";

    [Fact(Timeout = 30000)]
    public async Task SettingIsOffByDefaultSharedByBothInterfacesAndScopedToThePc()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var state = Path.Combine(directory.Root, "state");
        var source = new UsageSource();
        await using (var server = new ServerFixture { StateDirectory = state, OverrideSource = source })
        {
            using var pc = server.Pc();
            var (phone, _) = await server.Phone();
            using var client = phone;
            source.IdentityUnavailable = true;
            Assert.False((await pc.GetFromJsonAsync<UsageLimitAutoSetting>(PcSettingsRoute, ct))!.Enabled);
            Assert.False((await client.GetFromJsonAsync<UsageLimitAutoSetting>(SettingsRoute, ct))!.Enabled);
            await SetAsync(pc, PcSettingsRoute, true, ct);
            Assert.True((await client.GetFromJsonAsync<UsageLimitAutoSetting>(SettingsRoute, ct))!.Enabled);
            await SetAsync(client, SettingsRoute, false, ct);
            Assert.False((await pc.GetFromJsonAsync<UsageLimitAutoSetting>(PcSettingsRoute, ct))!.Enabled);
            await SetAsync(client, SettingsRoute, true, ct);
        }
        await using var reopened = new ServerFixture { StateDirectory = state, OverrideSource = new UsageSource() };
        using var same = reopened.Pc();
        Assert.True((await same.GetFromJsonAsync<UsageLimitAutoSetting>(PcSettingsRoute, ct))!.Enabled);
        await using var other = new ServerFixture { OverrideSource = new UsageSource() };
        using var otherPc = other.Pc();
        Assert.False((await otherPc.GetFromJsonAsync<UsageLimitAutoSetting>(PcSettingsRoute, ct))!.Enabled);
    }

    [Fact(Timeout = 30000)]
    public async Task AutomaticDiscoveryIncludesUnopenedChatsAndStopsWhenThePcSettingChanges()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = new UsageSource { Allowed = false, FindUnopened = true };
        await using var server = new ServerFixture { OverrideSource = source };
        using var pc = server.Pc();
        var worker = server.Services.GetRequiredService<UsageLimitContinuations>();
        await worker.ProcessAsync(ct);
        Assert.Equal(0, source.DiscoveryReads);
        await SetAsync(pc, PcSettingsRoute, true, ct);
        await worker.ProcessAsync(ct);
        await worker.ProcessAsync(ct);
        Assert.Equal(0, source.Dispatched);
        source.Allowed = true;
        source.BeforeAutomatic = async () =>
        {
            source.BeforeAutomatic = null;
            await SetAsync(pc, PcSettingsRoute, false, ct);
        };
        await worker.ProcessAsync(ct);
        Assert.Equal(0, source.Dispatched);
        await SetAsync(pc, PcSettingsRoute, true, ct);
        await worker.ProcessAsync(ct);
        Assert.Equal(new[] { "unopened-first", "unopened-older" }, source.DispatchedChats.Order().ToArray());
    }

    [Fact(Timeout = 30000)]
    public async Task ManualEmptyContinuationIgnoresAutoSettingAndSharesTheAutomaticReceipt()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = new UsageSource { Allowed = false, FindUnopened = true };
        await using var server = new ServerFixture { OverrideSource = source };
        var (phone, _) = await server.Phone();
        using var client = phone;
        var target = "/v1/threads/unopened-first/retry-turn";
        var request = new { turnId = Turn, continueInterrupted = true, continueAfterUsageLimit = true };
        using var manual = await client.PostAsJsonAsync(target, request, ct);
        manual.EnsureSuccessStatusCode();
        Assert.Equal("unopened-first", Assert.Single(source.DispatchedChats));
        await SetAsync(client, SettingsRoute, true, ct);
        source.Allowed = true;
        await server.Services.GetRequiredService<UsageLimitContinuations>().ProcessAsync(ct);
        Assert.Equal(1, source.Dispatched);
    }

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
        using var directory = new TestDirectory();
        var state = Path.Combine(directory.Root, "state");
        var source = new UsageSource();
        await using (var original = new ServerFixture { StateDirectory = state, OverrideSource = source })
        {
            var (originalPhone, _) = await original.Phone();
            using var phoneClient = originalPhone;
            await ScheduleAsync(phoneClient, Turn, ct);
            using var wrong = await phoneClient.DeleteAsync(Route + "?turnId=other", ct);
            wrong.EnsureSuccessStatusCode();
            Assert.Equal(Turn, (await ReadAsync(phoneClient, ct))?.TurnId);
            using var cancel = await phoneClient.DeleteAsync(Route + "?turnId=" + Turn, ct);
            cancel.EnsureSuccessStatusCode();
            Assert.Null(await ReadAsync(phoneClient, ct));
        }

        await using var server = new ServerFixture { StateDirectory = state, OverrideSource = source };
        var (phone, _) = await server.Phone();
        using var client = phone;
        var worker = server.Services.GetRequiredService<UsageLimitContinuations>();
        source.DiscoveredChat = "chat";
        source.Allowed = true;
        await worker.ProcessAsync(ct);
        Assert.Null(await ReadAsync(client, ct));
        Assert.Equal(0, source.Dispatched);

        Assert.Equal("waiting", (await ScheduleAsync(client, Turn, ct)).Status);
        source.DiscoveredChat = null;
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
        await SetAsync(client, SettingsRoute, true, ct);
        using var response = await client.PutAsJsonAsync(Route, new { turnId }, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<UsageLimitContinuationPage>(ApiJson.Wire, ct))!.Continuation!;
    }

    private static async Task SetAsync(HttpClient client, string route, bool enabled, CancellationToken ct)
    {
        using var response = await client.PutAsJsonAsync(route, new { enabled }, ct);
        response.EnsureSuccessStatusCode();
        Assert.Equal(enabled, (await response.Content.ReadFromJsonAsync<UsageLimitAutoSetting>(ApiJson.Wire, ct))!.Enabled);
    }

    private sealed class UsageSource : ICodexSource, IUsageLimitContinuationSource, ITurnRetrySource
    {
        public string Epoch { get; set; } = "original";
        public bool IdentityUnavailable { get; set; }
        public bool? Allowed { get; set; }
        public string? QuotaAuthority { get; set; }
        public long? ResetAt { get; set; }
        public bool LoseAcknowledgement { get; init; }
        public bool FindUnopened { get; init; }
        public string? DiscoveredChat { get; set; }
        public int DiscoveryReads { get; private set; }
        public Func<Task>? BeforeAutomatic { get; set; }
        public List<string> DispatchedChats { get; } = [];
        public int Dispatched => DispatchedChats.Count;
        public Capabilities Capabilities => new() { UsageLimitContinuation = true };
        public SourceHealth Health => new("ready", null);
        public Task<string> IdentityAsync(CancellationToken ct) => IdentityUnavailable
            ? Task.FromException<string>(new ApiFault(503, "source_unavailable", "Synthetic unavailable source."))
            : Task.FromResult(Epoch);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task<UsageLimitContinuationReadiness> CheckUsageLimitContinuationAsync(string threadId, string turnId, string epoch, CancellationToken ct) =>
            Task.FromResult(new UsageLimitContinuationReadiness(Allowed, ResetAt, QuotaAuthority));

        public Task<UsageLimitCandidates> DiscoverUsageLimitFailuresAsync(string epoch, string? cursor, CancellationToken ct)
        {
            DiscoveryReads++;
            if (DiscoveredChat is { } chat && cursor is null)
                return Task.FromResult(new UsageLimitCandidates([new(chat, Turn)], null));
            return Task.FromResult(!FindUnopened ? new UsageLimitCandidates([], null) : cursor is null
                ? new UsageLimitCandidates([new("unopened-first", Turn)], "next")
                : new UsageLimitCandidates([new("unopened-older", Turn)], null));
        }

        public Task<Func<Action, Task>> PrepareTurnRetryAsync(string id, string turnId, string epoch, CancellationToken ct) =>
            throw new InvalidOperationException("Capacity retry is outside this test.");

        public Task<Func<Action, Task>> PrepareManualUsageLimitContinuationAsync(string id, string turnId, string epoch, CancellationToken ct) =>
            Task.FromResult<Func<Action, Task>>(check => { check(); DispatchedChats.Add(id); return Task.CompletedTask; });

        public Task<Func<Action, Task>> PrepareUsageLimitContinuationAsync(string threadId, string turnId, string epoch, CancellationToken ct, string? quotaAuthority = null) =>
            Task.FromResult<Func<Action, Task>>(async check =>
            {
                if (BeforeAutomatic is { } before) await before();
                try { check(); }
                catch (ApiFault error) { throw PreDispatchRetry.From(error); }
                Assert.Equal(true, Allowed);
                Assert.Equal(QuotaAuthority, quotaAuthority);
                DispatchedChats.Add(threadId);
                if (LoseAcknowledgement) throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost acknowledgement.");
            });
    }
}
