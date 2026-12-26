using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Catalog;
using CodexMobile.Core.History;
using CodexMobile.Core.Storage;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Server.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CodexMobile.Tests;

public sealed class BackgroundHistoryTests
{
    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EqualTimeLruOrderUsesLogicalAdmissionEvenWhenIdentityChecksCompleteOutOfOrder(bool laterSameChat)
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        peer.OnIdentity = number => { if (number == 1) { entered.TrySetResult(); release.Wait(ct); } };
        await using var index = peer.CreateIndex();
        try
        {
            var first = index.TailAsync("first", peer.Epoch, ct); await entered.Task.WaitAsync(ct);
            await index.TailAsync("second", peer.Epoch, ct);
            if (laterSameChat) await index.TailAsync("first", peer.Epoch, ct);
            release.Set(); await first;
            for (var n = 0; n < 30; n++) await index.TailAsync("other" + n, peer.Epoch, ct);
            await index.TailAsync("extra", peer.Epoch, ct);
            Assert.Equal(["first"], peer.Unwatched.ToArray());
        }
        finally { release.Set(); }
    }

    [Fact(Timeout = 30000)]
    public async Task LruEvictionCannotTurnAValidPendingForegroundReadIntoASourceChange()
    {
        var ct = TestContext.Current.CancellationToken;
        var directory = Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
        using var proof = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directory, "tail-cache-pressure.json"), ct));
        var expected = JsonSerializer.Deserialize<HistoryPage>(proof.RootElement.GetProperty("page"), ApiJson.Wire)!;
        var peer = new LazyHistoryPeer();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.History = async (id, _, _) => { if (id == "held") { entered.TrySetResult(); await release.Task; } return expected with { ThreadId = id }; };
        await using var index = peer.CreateIndex();
        try
        {
            var reading = index.TailAsync("held", peer.Epoch, ct); await entered.Task.WaitAsync(ct);
            for (var n = 0; n < 32; n++) await index.TailAsync("other" + n, peer.Epoch, ct);
            Assert.Equal(proof.RootElement.GetProperty("unwatched").EnumerateArray().Select(x => x.GetString()), peer.Unwatched);
            release.TrySetResult();
            Assert.Equal(expected, await reading);
            Assert.Equal(proof.RootElement.GetProperty("entries").GetInt32(), index.CacheEntries);
            Assert.Equal(0, peer.EventCalls);
        }
        finally { release.TrySetResult(); }
    }

    private sealed class PollingSource(LazyHistoryPeer peer) : ICodexSource, ISourceSnapshotProvider, IHistorySource, ITimelineSource, ISourceObservations, IThreadCatalogSource
    {
        internal TaskCompletionSource StopEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource SeedEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int SeedCalls;
        internal ThreadFilter? InitialFilter;
        internal string? InitialCursor;
        internal Func<CancellationToken, Task>? Seed;
        public Capabilities Capabilities => new() { Timeline = true };
        public SourceHealth Health => peer.Health;
        public Task<string> IdentityAsync(CancellationToken ct) => peer.IdentityAsync(ct);
        public SourceSnapshot CaptureSnapshot(string epoch) => peer.CaptureSnapshot(epoch);
        public ThreadSummary[] Observed(SourceSnapshot snapshot) => peer.Observed(snapshot);
        public void Unwatch(string id, SourceSnapshot snapshot) => peer.Unwatch(id, snapshot);
        public Task<HistoryPage> HistoryAsync(string id, string epoch, string? cursor, bool summaryOnly, CancellationToken ct) => peer.HistoryAsync(id, epoch, cursor, summaryOnly, ct);
        public Task<TimelinePage> EventsAsync(string id, string turn, string epoch, string? cursor, CancellationToken ct) => peer.EventsAsync(id, turn, epoch, cursor, ct);
        public async Task<ThreadPage> ThreadsAsync(string epoch, string? cursor, ThreadFilter filter, CancellationToken ct)
        { Interlocked.Increment(ref SeedCalls); InitialFilter = filter; InitialCursor = cursor; SeedEntered.TrySetResult(); if (Seed is not null) await Seed(ct); return new(1, [], [], null, "observed", "source", 1767225600000); }
        public ValueTask DisposeAsync() { StopEntered.TrySetResult(); return ValueTask.CompletedTask; }
    }

    [Fact(Timeout = 30000)]
    public async Task HostedHistoryPollWarmsOnlyTailsNeverDispatchesNativeQueueAndDrainsUnderTheLease()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new StorageTimerClock();
        var peer = new LazyHistoryPeer { Observations = [new("chat", "Chat", 0, "running", false, null)] };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.History = async (id, _, _) => { entered.TrySetResult(); await release.Task; return LazyHistoryPeer.Page(id); };
        var source = new PollingSource(peer);
        await using var fixture = new ServerFixture { OverrideSource = source, Maintenance = true, ConfigureServices = services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock); } };
        try
        {
            using var client = fixture.CreateClient(); await source.SeedEntered.Task.WaitAsync(ct); var timer = await clock.HistoryCreated.Task.WaitAsync(ct);
            Assert.Equal(1, source.SeedCalls); Assert.Null(source.InitialCursor); Assert.Equal(new ThreadFilter(), source.InitialFilter); Assert.Equal(0, peer.HistoryCalls);
            Assert.Equal(TimeSpan.FromSeconds(2), timer.Due); Assert.Equal(TimeSpan.FromSeconds(2), timer.Period);
            timer.Fire(); await entered.Task.WaitAsync(ct); timer.Fire();
            var stop = fixture.Services.GetRequiredService<ServerLifetime>().StopAsync(ct);
            await source.StopEntered.Task.WaitAsync(ct); Assert.False(stop.IsCompleted);
            Assert.True(timer.Disposed); Assert.Equal(1, peer.HistoryCalls); Assert.Equal(0, peer.EventCalls);
            Assert.Equal(0, fixture.Services.GetRequiredService<BackgroundFailures>().Snapshot()["queue"]);
            release.TrySetResult(); await stop.WaitAsync(ct); timer.Fire(); Assert.Equal(1, peer.HistoryCalls);
        }
        finally { release.TrySetResult(); }
    }

    [Fact(Timeout = 30000)]
    public async Task FailedInitialCatalogSeedIsReportedOnceAndDoesNotDisableLaterHistoryPolling()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new StorageTimerClock();
        var peer = new LazyHistoryPeer { Observations = [new("chat", "Chat", 0, "running", false, null)] };
        var source = new PollingSource(peer) { Seed = _ => Task.FromException(new IOException("Synthetic initial catalog outage.")) };
        var historyRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.History = (id, _, _) => { historyRead.TrySetResult(); return Task.FromResult(LazyHistoryPeer.Page(id)); };
        await using var fixture = new ServerFixture { OverrideSource = source, Maintenance = true, ConfigureServices = services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock); } };
        using var client = fixture.CreateClient(); await source.SeedEntered.Task.WaitAsync(ct);
        var failures = fixture.Services.GetRequiredService<BackgroundFailures>();
        while (failures.Snapshot()["seed"] == 0) { ct.ThrowIfCancellationRequested(); await Task.Yield(); }
        Assert.Equal(1, failures.Snapshot()["seed"]); Assert.Equal(0, peer.HistoryCalls);
        var timer = await clock.HistoryCreated.Task.WaitAsync(ct); timer.Fire(); await historyRead.Task.WaitAsync(ct);
        await fixture.Services.GetRequiredService<ServerLifetime>().StopAsync(ct);
        Assert.Equal(1, source.SeedCalls); Assert.Equal(1, peer.HistoryCalls); Assert.Equal(0, peer.EventCalls); Assert.Equal(0, failures.Snapshot()["queue"]);
    }

    [Fact(Timeout = 30000)]
    public async Task ShutdownWaitsForTheInitialCatalogSeedBeforeClosingSourceOrReleasingState()
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer(); var clock = new StorageTimerClock();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new PollingSource(peer) { Seed = async token => { using var registration = token.Register(() => stopping.TrySetResult()); await release.Task; } };
        await using var fixture = new ServerFixture { OverrideSource = source, Maintenance = true, ConfigureServices = services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock); } };
        try
        {
            using var client = fixture.CreateClient(); await source.SeedEntered.Task.WaitAsync(ct);
            var stop = fixture.Services.GetRequiredService<ServerLifetime>().StopAsync(ct);
            await stopping.Task.WaitAsync(ct); Assert.False(stop.IsCompleted); Assert.False(source.StopEntered.Task.IsCompleted); Assert.Equal(0, peer.HistoryCalls);
            release.TrySetResult(); await stop.WaitAsync(ct); Assert.True(source.StopEntered.Task.IsCompleted); Assert.Equal(1, source.SeedCalls);
        }
        finally { release.TrySetResult(); }
    }

    [Fact(Timeout = 30000)]
    public async Task NativeUnwatchRejectsOldVersionsAndAnOldMetadataReadCannotOverwriteARewatchedChat()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new NativeSourcePeer { HoldThreads = true };
        var epoch = await peer.Source.IdentityAsync(ct); var snapshot = peer.Source.CaptureSnapshot(epoch);
        peer.Observations.Track(new("chat", "Old", 0, "running", false, null), snapshot.Version);
        var old = await peer.HeldThreads.Reader.ReadAsync(ct);
        var workersField = typeof(SessionThreadObservations).GetField("workers", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var gateField = typeof(SessionThreadObservations).GetField("gate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        Task[] Workers() { lock (gateField.GetValue(peer.Observations)!) return ((HashSet<Task>)workersField.GetValue(peer.Observations)!).ToArray(); }
        var oldWorkers = Workers();
        peer.Source.Unwatch("chat", snapshot); Assert.Empty(peer.Source.Observed(snapshot));
        peer.Observations.Track(new("chat", "New", 0, "waiting", false, null), snapshot.Version);
        var current = await peer.HeldThreads.Reader.ReadAsync(ct); var currentWorkers = Workers().Except(oldWorkers).ToArray(); _ = Assert.Single(currentWorkers);
        peer.Stream.Reply(current, new { thread = new { id = "chat", updatedAt = 2, status = new { type = "idle" } } }); await Task.WhenAll(currentWorkers).WaitAsync(ct);
        peer.Stream.Reply(old, new { thread = new { id = "chat", updatedAt = 1, status = new { type = "active" } } }); await Task.WhenAll(oldWorkers).WaitAsync(ct);
        var row = Assert.Single(peer.Source.Observed(snapshot)); Assert.Equal("New", row.Title); Assert.Equal("idle", row.Phase); Assert.Equal(2000, row.UpdatedAt);
        peer.Observations.Reset(snapshot.Version + 1);
        peer.Observations.Track(new("chat", "Replacement", 0, "running", false, null), snapshot.Version + 1);
        var pending = await peer.HeldThreads.Reader.ReadAsync(ct);
        Assert.Equal("source_changed", Assert.Throws<ApiFault>(() => peer.Source.Unwatch("chat", snapshot)).Code);
        peer.Stream.Reply(pending, new { thread = new { id = "chat", status = new { type = "idle" } } }); await Task.WhenAll(Workers()).WaitAsync(ct);
        Assert.Single(peer.Observations.Observed());
    }

    [Fact(Timeout = 30000)]
    public async Task TailMaintenanceMatchesActualLegacyTtlPinningLruAndFailureTracesWithoutOpeningGroups()
    {
        var ct = TestContext.Current.CancellationToken;
        var directory = Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Prepare legacy fixtures first.");
        using var corpus = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directory, "tail-cache-cases.json"), ct));
        Assert.Equal(7, corpus.RootElement.GetArrayLength());
        foreach (var vector in corpus.RootElement.EnumerateArray())
        {
            var peer = new LazyHistoryPeer();
            peer.History = (id, _, _) =>
            {
                var page = JsonSerializer.Deserialize<HistoryPage>(vector.GetProperty("pages").GetProperty(id), ApiJson.Wire)!;
                // Keep the existing refusal/warm-up assertions at the new hard
                // admission boundary rather than treating 128 KiB as lost text.
                if (vector.GetProperty("name").GetString() == "failed-warm-up-does-not-hide-other-chat" && id == "bad")
                    page = page with { Turns = [page.Turns[0] with { Messages = [page.Turns[0].Messages[0] with { Text = new string('x', HistoryReadLimits.ResponseBytes) }] }] };
                return Task.FromResult(page);
            };
            await using var index = peer.CreateIndex();
            foreach (var step in vector.GetProperty("steps").EnumerateArray())
            {
                ApiFault? failure = null;
                try
                {
                    switch (step.GetProperty("op").GetString())
                    {
                        case "read": await index.TailAsync(step.GetProperty("id").GetString()!, peer.Epoch, ct); break;
                        case "advance": peer.Clock.Elapsed += step.GetProperty("ms").GetInt64(); break;
                        case "maintain": peer.Observations = JsonSerializer.Deserialize<ThreadSummary[]>(step.GetProperty("rows"), ApiJson.Wire)!; await index.MaintainAsync(peer.Epoch, ct); break;
                    }
                }
                catch (ApiFault caught) { failure = caught; }
                var error = step.GetProperty("error");
                Assert.Equal(error.ValueKind == JsonValueKind.Null ? null : error.GetProperty("code").GetString(), failure?.Code);
                Assert.Equal(step.GetProperty("entries").GetInt32(), index.CacheEntries);
                Assert.Equal(step.GetProperty("bytes").GetInt64(), index.CacheBytes);
                Assert.Equal(0, peer.EventCalls);
                // Parallel warm-ups may complete in any order, but must perform
                // exactly the same reads and release exactly the same interests.
                Assert.Equal(step.GetProperty("calls").EnumerateArray().Select(x => x.GetString()).Order(), peer.Calls.Select(x => JsonDocument.Parse(x).RootElement.GetProperty("id").GetString()).Order());
                Assert.Equal(step.GetProperty("unwatched").EnumerateArray().Select(x => x.GetString()).Order(), peer.Unwatched.Order());
            }
        }
    }

    [Fact(Timeout = 30000)]
    public async Task ThirtyTwoActiveTailsShareTheBackgroundBudgetAndLeaveForegroundHistoryAvailable()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer();
        await using var source = new NativeCodexSource(peer.Context, peer.Observations, peer.Clock,
            history: new NativeHistory(peer.Context, peer.Clock));
        await using var index = new LazyHistoryIndex(source, source, source, peer.Clock);
        var epoch = await source.IdentityAsync(ct);
        var version = source.CaptureSnapshot(epoch).Version;
        var sessions = Assert.IsType<SessionThreadObservations>(peer.Observations);
        var ids = Enumerable.Range(0, 32).Select(i => $"active-{i}").ToArray();
        foreach (var id in ids)
            sessions.Update(JsonSerializer.SerializeToElement(new { id, status = new { type = "active" } }), version);

        var held = Channel.CreateUnbounded<JsonElement>();
        var empty = new { data = Array.Empty<object>(), nextCursor = (string?)null };
        var started = 0;
        peer.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() == "thread/turns/list" &&
                request.GetProperty("params").GetProperty("threadId").GetString() != "foreground" &&
                Interlocked.Increment(ref started) <= 4) held.Writer.TryWrite(request);
            else stream.Reply(request, empty);
        };
        var pass = index.MaintainAsync(epoch, ct);
        var pending = new List<JsonElement>();
        Task<JsonElement> observer;
        try
        {
            for (var i = 0; i < 4; i++) pending.Add(await held.Reader.ReadAsync(ct));
            Assert.Equal(4, index.CacheEntries);
            Assert.Equal(4, source.NativeLoad.Background);
            observer = peer.Rpc.ReadBackgroundAsync("thread/list", new { }, ct);
            Assert.Equal(1L, source.NativeLoad.Counters["background.wait"]);
            var page = await index.HistoryAsync("foreground", epoch, null, ct);
            Assert.Equal("foreground", page.ThreadId);
            Assert.False(observer.IsCompleted);
            Assert.False(pass.IsCompleted);
        }
        finally
        {
            foreach (var request in pending) peer.Stream.Reply(request, empty);
        }
        await Task.WhenAll(pass, observer).WaitAsync(ct);
        Assert.Equal(32, index.CacheEntries);
        Assert.Equal(0, source.NativeLoad.Background);
        Assert.Equal(4, source.NativeLoad.PeakBackground);
        Assert.Equal(ids.Append("foreground").Order(), peer.Requests
            .Where(request => request.GetProperty("method").GetString() == "thread/turns/list")
            .Select(request => request.GetProperty("params").GetProperty("threadId").GetString()!).Order());
    }

    [Fact(Timeout = 30000)]
    public async Task QueuedWarmupsDoNotReopenOldObservationsAfterReconnect()
    {
        var ct = TestContext.Current.CancellationToken;
        var peer = new LazyHistoryPeer
        {
            Observations = Enumerable.Range(0, 32).Select(i =>
                new ThreadSummary($"old-{i}", "Chat", 0, "running", false, null)).ToArray()
        };
        var entered = Channel.CreateUnbounded<string>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.History = async (id, _, token) =>
        {
            entered.Writer.TryWrite(id);
            await release.Task.WaitAsync(token);
            return LazyHistoryPeer.Page(id);
        };
        await using var index = peer.CreateIndex();
        var pass = index.MaintainAsync(peer.Epoch, ct);
        try
        {
            for (var i = 0; i < 4; i++) await entered.Reader.ReadAsync(ct);
            Assert.Equal(4, peer.HistoryCalls);
            peer.Version++;
        }
        finally { release.TrySetResult(); }
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => pass)).Code);
        Assert.Equal(4, peer.HistoryCalls);
        Assert.Empty(peer.Unwatched);
    }

    [Fact(Timeout = 30000)]
    public async Task CancelledMaintenanceWaiterDoesNotDuplicateReadsAndCloseDrainsTheOwnedPass()
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer { Observations = [new("chat", "Chat", 0, "running", false, null)] };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.History = async (id, _, _) => { entered.TrySetResult(); await release.Task; return LazyHistoryPeer.Page(id); };
        var index = peer.CreateIndex();
        try
        {
            using var waiter = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var first = index.MaintainAsync(peer.Epoch, waiter.Token); await entered.Task.WaitAsync(ct);
            waiter.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            var second = index.MaintainAsync(peer.Epoch, ct); Assert.Equal(1, peer.HistoryCalls);
            var stop = index.DisposeAsync().AsTask(); Assert.False(stop.IsCompleted);
            await Assert.ThrowsAsync<ApiFault>(() => index.MaintainAsync(peer.Epoch, ct));
            release.TrySetResult(); await stop.WaitAsync(ct);
            var failure = await Record.ExceptionAsync(() => second);
            Assert.True(failure is OperationCanceledException or ApiFault { Code: "source_changed" }); Assert.Equal(0, index.CacheEntries);
        }
        finally { release.TrySetResult(); await index.DisposeAsync(); }
    }

    [Fact(Timeout = 30000)]
    public async Task ReconnectCannotPublishOrUnwatchTheNewIncarnationFromAnOldWarmup()
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer { Observations = [new("chat", "Chat", 0, "running", false, null)] };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var reads = 0;
        peer.History = async (id, _, _) => { if (Interlocked.Increment(ref reads) == 1) { entered.TrySetResult(); await release.Task; } return LazyHistoryPeer.Page(id); };
        await using var index = peer.CreateIndex();
        var stale = index.MaintainAsync(peer.Epoch, ct); await entered.Task.WaitAsync(ct);
        peer.Version++; await index.TailAsync("chat", peer.Epoch, ct);
        release.TrySetResult(); Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => stale)).Code);
        Assert.Empty(peer.Unwatched); Assert.Equal(1, index.CacheEntries);
        await index.TailAsync("chat", peer.Epoch, ct); Assert.Equal(2, peer.HistoryCalls);
        peer.Observations = []; peer.Clock.Elapsed += 600000; await index.MaintainAsync(peer.Epoch, ct);
        Assert.Equal(["chat"], peer.Unwatched.ToArray());
    }
}
