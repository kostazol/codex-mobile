using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Collections.Concurrent;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.History;
using CodexMobile.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class RetryFixtureSource : ICodexSource, ITurnRetrySource
{
    public string Epoch = "epoch";
    public int Prepared, Dispatched;
    public bool RefusePreparation, LostAck, Hold;
    public ApiFault? PreDispatchFailure;
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ConcurrentQueue<string> Turns { get; } = new();
    public Capabilities Capabilities => new();
    public SourceHealth Health => new("ready", null);
    public Task<string> IdentityAsync(CancellationToken ct) => Task.FromResult(Epoch);
    public Task<Func<Action, Task>> PrepareTurnRetryAsync(string id, string turnId, string epoch, CancellationToken ct)
    {
        Interlocked.Increment(ref Prepared); if (RefusePreparation) throw new ApiFault(409, "turn_retry_stale", "Synthetic stale failure.");
        return Task.FromResult<Func<Action, Task>>(async check =>
        {
            if (PreDispatchFailure is { } failure) throw PreDispatchRetry.From(failure);
            check(); Interlocked.Increment(ref Dispatched); Turns.Enqueue(turnId); Started.TrySetResult(); if (Hold) await Release.Task;
            if (LostAck) throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost acknowledgement.");
        });
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class TurnRetryTests
{
    [Fact(Timeout = 30000)]
    public async Task InterruptedContinuationDoesNotFallBackToCapacityRetry()
    {
        var ct = TestContext.Current.CancellationToken;
        var source = new RetryFixtureSource();
        await using var server = new ServerFixture { OverrideSource = source };
        var (phone, _) = await server.Phone();
        using var client = phone;
        using var response = await client.PostAsJsonAsync("/v1/threads/chat/retry-turn", new { turnId = "stopped-turn", continueInterrupted = true }, ct);
        Assert.Equal(HttpStatusCode.NotImplemented, response.StatusCode);
        Assert.Equal(0, source.Prepared);
        Assert.Equal(0, source.Dispatched);
    }

    [Fact(Timeout = 30000)]
    public async Task RetryInvalidatesOnlyItsChatAndCannotInterruptAnotherOpenHistoryGroup()
    {
        var ct = TestContext.Current.CancellationToken; var history = new LazyHistoryPeer(); var retry = new RetryFixtureSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        history.Events = async (id, turn, _, _) => { if (id == "chatA") { started.TrySetResult(); await release.Task; } return LazyHistoryPeer.EventPage(id, turn); };
        await using var server = new ServerFixture { OverrideSource = history, ConfigureServices = services => { services.RemoveAll<ITurnRetrySource>(); services.AddSingleton<ITurnRetrySource>(retry); } };
        var (phone, _) = await server.Phone(); using var client = phone; var index = server.Services.GetRequiredService<LazyHistoryIndex>();
        await index.OutlineAsync("chatB", "turn", history.Epoch, null, ct); var loading = index.OutlineAsync("chatA", "turn", history.Epoch, null, ct); await started.Task.WaitAsync(ct);
        using var response = await client.PostAsJsonAsync("/v1/threads/chatB/retry-turn", new { turnId = "failed-turn" }, ct); response.EnsureSuccessStatusCode(); release.TrySetResult(); await loading;
        Assert.Equal(2, history.EventCalls); await index.OutlineAsync("chatA", "turn", history.Epoch, null, ct); Assert.Equal(2, history.EventCalls);
        await index.OutlineAsync("chatB", "turn", history.Epoch, null, ct); Assert.Equal(3, history.EventCalls);
    }
    [Fact(Timeout = 30000)]
    public async Task RetryHttpKeepsUnsupportedSourcesExplicitAndValidatesBeforeReading()
    {
        var ct = TestContext.Current.CancellationToken; await using var server = new ServerFixture(); var (phone, _) = await server.Phone(); using var client = phone;
        using var response = await client.PostAsJsonAsync("/v1/threads/chat/retry-turn", new { turnId = "failed-turn" }, ct);
        Assert.Equal(HttpStatusCode.NotImplemented, response.StatusCode);
        Assert.Contains("not_supported", await response.Content.ReadAsStringAsync(ct));
    }

    [Theory(Timeout = 60000)]
    [ClassData(typeof(HttpFixtureBatches))]
    public async Task RetryHttpMatchesActualLegacyCoercionAndOperationIdentity(int batch)
    {
        var ct = TestContext.Current.CancellationToken; var directory = Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
        using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directory, "retry-http-cases.json"), ct)); Assert.Equal(11, fixtures.RootElement.GetArrayLength());
        foreach (var row in HttpFixtureBatches.Rows(fixtures.RootElement, batch))
        {
            var source = new RetryFixtureSource(); await using var server = new ServerFixture { OverrideSource = source }; var (phone, _) = await server.Phone(); using var client = phone;
            using var content = new StringContent(row.GetProperty("raw").GetString()!, Encoding.UTF8, "application/json"); using var response = await client.PostAsync("/v1/threads/chat/retry-turn", content, ct);
            Assert.Equal(row.GetProperty("status").GetInt32(), (int)response.StatusCode);
            if (response.IsSuccessStatusCode)
            {
                var actual = await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct); var expected = row.GetProperty("body").Deserialize<CommandResult>(ApiJson.Wire)!;
                Assert.Equal(expected.OperationId, actual!.OperationId); Assert.Equal(expected.Status, actual.Status); Assert.Equal(expected.Action, actual.Action);
                Assert.Equal(row.GetProperty("dispatched")[0].GetProperty("turnId").GetString(), Assert.Single(source.Turns));
            }
            else { Assert.Equal(0, source.Prepared); Assert.Equal(0, source.Dispatched); }
        }
    }

    [Fact(Timeout = 60000)]
    public async Task RetryHttpSharesDurableReceiptsAcrossDevicesAndAfterHostRecreation()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); var state = Path.Combine(directory.Root, "state"); var source = new RetryFixtureSource { Hold = true };
        CommandResult? firstResult;
        await using (var server = new ServerFixture { OverrideSource = source, StateDirectory = state })
        {
            var (first, session) = await server.Phone(); using var client = first; var (other, _) = await server.Phone(); using var second = other;
            var sending = client.PostAsJsonAsync("/v1/threads/chat/retry-turn", new { turnId = "failed-turn" }, ct); await source.Started.Task.WaitAsync(ct);
            var concurrent = second.PostAsJsonAsync("/v1/threads/chat/retry-turn", new { turnId = "failed-turn" }, ct); source.Release.TrySetResult();
            using var response = await sending; response.EnsureSuccessStatusCode(); firstResult = await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct);
            using var duplicate = await concurrent; duplicate.EnsureSuccessStatusCode(); Assert.Equal(firstResult, await duplicate.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct)); Assert.Equal(1, source.Dispatched);
            source.RefusePreparation = true;
            using var replay = await second.PostAsJsonAsync("/v1/threads/chat/retry-turn", new { turnId = "failed-turn" }, ct); replay.EnsureSuccessStatusCode(); Assert.Equal(1, source.Dispatched);
            // Receipt replay is scoped to current source, independently of permanent pairing.
            source.Epoch = "other-account"; using var account = await client.PostAsJsonAsync("/v1/threads/chat/retry-turn", new { turnId = "failed-turn" }, ct); Assert.Equal(HttpStatusCode.Conflict, account.StatusCode);
            source.Epoch = "epoch";
        }
        await using (var reopened = new ServerFixture { OverrideSource = source, StateDirectory = state })
        {
            var (phone, _) = await reopened.Phone(); using var client = phone; using var response = await client.PostAsJsonAsync("/v1/threads/chat/retry-turn", new { turnId = "failed-turn" }, ct); response.EnsureSuccessStatusCode(); Assert.Equal(firstResult, await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct)); Assert.Equal(1, source.Dispatched);
        }
    }

    [Fact(Timeout = 30000)]
    public async Task RetryJournalKeepsLostAcknowledgementsAndRetriesOnlyKnownPreDispatchRefusals()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory();
        await using var journal = new CommandJournal(new PrivateDocuments(directory.Root), new SqliteReceiptArchive(directory.Root, "operations"));
        var source = new RetryFixtureSource { PreDispatchFailure = new(503, "desktop_unavailable", "Synthetic before frame.") }; var retry = new TurnRetry(source, journal);
        var context = new CommandContext("epoch", "host:phone", () => Task.CompletedTask, () => { });
        Assert.Equal("desktop_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => retry.ExecuteAsync("chat", "failed-turn", context, ct))).Code); Assert.Equal(0, source.Dispatched);
        source.PreDispatchFailure = null; source.LostAck = true; var uncertain = await retry.ExecuteAsync("chat", "failed-turn", context, ct); Assert.Equal(CommandState.Uncertain, uncertain.Status); Assert.Equal(1, source.Dispatched);
        source.RefusePreparation = true; var replay = await retry.ExecuteAsync("chat", "failed-turn", context with { Scope = "host:other-phone" }, ct); Assert.Equal(uncertain, replay); Assert.Equal(1, source.Dispatched);
    }

    [Fact(Timeout = 30000)]
    public async Task CancelingRetryHttpCannotAbandonAnAdmittedOwnerOrReleaseItsStateLease()
    {
        var ct = TestContext.Current.CancellationToken; var source = new RetryFixtureSource { Hold = true }; using var directory = new TestDirectory(); var state = Path.Combine(directory.Root, "state");
        var server = new ServerFixture { OverrideSource = source, StateDirectory = state }; var (phone, _) = await server.Phone(); using var client = phone;
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct); var sending = client.PostAsJsonAsync("/v1/threads/chat/retry-turn", new { turnId = "failed-turn" }, caller.Token); await source.Started.Task.WaitAsync(ct); caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        var stopping = server.Services.GetRequiredService<CodexMobile.Server.Hosting.ServerLifetime>().StopAsync(ct); Assert.False(stopping.IsCompleted);
        await Assert.ThrowsAsync<IOException>(async () => await StateLease.AcquireAsync(state, 17900, ct));
        source.Release.TrySetResult(); await stopping; await server.DisposeAsync();
        await using var reopened = new ServerFixture { OverrideSource = source, StateDirectory = state }; var (again, _) = await reopened.Phone(); using var next = again;
        using var replay = await next.PostAsJsonAsync("/v1/threads/chat/retry-turn", new { turnId = "failed-turn" }, ct); replay.EnsureSuccessStatusCode(); Assert.Equal(1, source.Dispatched);
    }
}
