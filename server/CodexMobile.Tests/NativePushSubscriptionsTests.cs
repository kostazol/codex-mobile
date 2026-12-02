using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Push;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

public sealed partial class PushObserverTests
{
    private sealed class NativeReads
    {
        internal volatile NativePushState State = new("turn", "inProgress", "active");
        internal volatile bool Valid = true, Fail;
        internal int Version, Calls;
        internal Func<string, CancellationToken, Task<NativePushState>>? Read;
        internal Func<string, string, string, CancellationToken, Task<bool>>? CompletedSequence;
        internal NativePushReadScope Capture(string epoch)
        {
            var version = Version;
            return new(version, () => Valid && Version == version, (id, ct) =>
            {
                Interlocked.Increment(ref Calls);
                if (Fail) throw new IOException("Synthetic native outage.");
                return Read?.Invoke(id, ct) ?? Task.FromResult(State);
            }, CompletedSequence);
        }
    }
    private sealed class PushDesktop : IPushSubscriptions, IPushCompletionVerifier
    {
        public event Action<PushObservation>? Changed;
        private bool available;
        internal Action? BeforeAvailable;
        public bool Available
        {
            get { Interlocked.Exchange(ref BeforeAvailable, null)?.Invoke(); return available; }
            set => available = value;
        }
        internal bool Closed;
        internal PushObservation? Fresh;
        internal int Verifications;
        internal Action? BeforeVerify;
        public Task ConnectAsync(string epoch, CancellationToken ct) => Task.CompletedTask;
        public void Track(ThreadSummary thread, string epoch) { }
        public void Refresh() { }
        public ThreadSummary[] Observed() => [];
        internal void Emit(PushObservation observation) { Fresh = observation; Changed?.Invoke(observation); }
        public Task<bool> VerifyIdleAsync(string threadId, string eventId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested(); Verifications++; BeforeVerify?.Invoke();
            var value = Fresh;
            if (!Available || value is null || value.Thread.Id != threadId || !value.IsCurrentSource || !value.IsCurrentIdle) return Task.FromResult(false);
            var current = value.Current; var turns = current?["turns"] as JsonArray;
            var latest = turns?.LastOrDefault();
            var turnId = latest?["turnId"]?.GetValue<string>();
            return Task.FromResult(current?["resumeState"]?.GetValue<string>() == "resumed"
                && current?["threadRuntimeStatus"]?["type"]?.GetValue<string>() == "idle"
                && current?["requests"] is JsonArray requests && requests.Count == 0
                && turns is not null && !turns.Any(turn => turn?["status"]?.GetValue<string>() == "inProgress")
                && latest?["status"]?.GetValue<string>() == "completed" && turnId is not null
                && PushProtocol.Digest($"completed:{threadId}:{turnId}") == eventId);
        }
        public ValueTask DisposeAsync() { Closed = true; return ValueTask.CompletedTask; }
    }
    private sealed class NativePushHarness : IAsyncDisposable
    {
        internal readonly TestClock Clock = new() { Now = DateTimeOffset.FromUnixTimeMilliseconds(1800000000000) };
        internal readonly NativeReads Reads = new();
        internal readonly PushDesktop Desktop = new();
        internal readonly Outbox Box = new();
        internal readonly Source Source;
        internal readonly NativePushSubscriptions Subscriptions;
        internal readonly PushObserver Observer;
        internal NativePushHarness(bool useDesktop = true)
        {
            Source = new(Clock); Subscriptions = new(Reads.Capture, useDesktop ? Desktop : null, new NativeObservationClock(Clock));
            Observer = new(Source, Box, () => Subscriptions, Clock);
        }
        internal async Task Start() { await Observer.TickAsync(); await Subscriptions.RefreshAsync(Ct); }
        internal async Task Complete()
        {
            Reads.State = new("turn", "completed", "idle"); await Subscriptions.RefreshAsync(Ct);
            Clock.Now = Clock.Now.AddSeconds(5); await Observer.TickAsync();
        }
        public async ValueTask DisposeAsync() { await Observer.DisposeAsync(); await Source.DisposeAsync(); }
    }
    private sealed class NativeObservationClock(TestClock clock) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => clock.GetUtcNow();
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => clock.GetUtcNow().ToUnixTimeMilliseconds();
    }
    private static PushObservation DesktopObservation(NativePushHarness h, JsonObject? previous, NativePushState state, Func<bool>? current = null)
    {
        var guard = current ?? (() => true);
        return new(h.Source.Thread with { Phase = state.Phase }, previous, state.Project(), guard, () => guard() && state.Idle);
    }
    [Fact]
    public async Task SharedAppServerPublishesExactNativeCompletionWithoutDesktopObserver()
    {
        await using var h = new NativePushHarness(useDesktop: false);
        await h.Start();
        await h.Complete();
        var completed = Assert.Single(h.Box.Events, value => value.Kind == "completed");
        Assert.Equal(PushProtocol.Digest($"completed:{h.Source.Thread.Id}:turn"), completed.EventId);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SeparateDesktopCompletionRequiresTheSameObservationRouteForTheRunningBaseline(bool sameRoute)
    {
        await using var h = new NativePushHarness();
        h.Reads.State = new("turn", "inProgress", "active") { ExternalDesktop = sameRoute };
        await h.Start();
        h.Reads.State = new("turn", "completed", "idle") { ExternalDesktop = true };
        await h.Subscriptions.RefreshAsync(Ct);
        h.Clock.Now = h.Clock.Now.AddSeconds(5);
        await h.Observer.TickAsync();
        Assert.Equal(sameRoute, h.Box.Events.Any(value => value.Kind == "completed"));
    }
    [Theory]
    [InlineData(true, "empty", true)]
    [InlineData(false, "empty", false)]
    [InlineData(true, "queued", false)]
    public async Task FastDesktopFollowUpsNeedExactTurnSequenceAndAnEmptyQueue(bool confirmed, string queue, bool published)
    {
        await using var h = new NativePushHarness();
        h.Source.QueueKind = queue;
        h.Reads.CompletedSequence = (id, running, final, _) =>
        {
            Assert.Equal(h.Source.Thread.Id, id);
            Assert.Equal("running-turn", running);
            Assert.Equal("final-turn", final);
            return Task.FromResult(confirmed);
        };
        h.Reads.State = new("running-turn", "inProgress", "active") { ExternalDesktop = true };
        await h.Start();
        h.Reads.State = new("final-turn", "completed", "idle") { ExternalDesktop = true };
        await h.Subscriptions.RefreshAsync(Ct);
        h.Clock.Now = h.Clock.Now.AddSeconds(5);
        await h.Observer.TickAsync();
        Assert.Equal(published, h.Box.Events.Any(value => value.EventId == PushProtocol.Digest($"completed:{h.Source.Thread.Id}:final-turn")));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DesktopCompletionSurvivesEitherOrderOfTheFirstUnloadedNativeBaseline(bool desktopFirst)
    {
        await using var h = new NativePushHarness(); h.Desktop.Available = true;
        h.Reads.State = NativePushReaderTests.ReadState("turn", "inProgress", "notLoaded"); await h.Start();
        var running = new NativePushState("turn", "inProgress", "active");
        var finished = new NativePushState("turn", "completed", "idle");
        h.Desktop.Emit(DesktopObservation(h, null, running));
        if (desktopFirst) h.Desktop.Emit(DesktopObservation(h, running.Project(), finished));
        h.Reads.State = NativePushReaderTests.ReadState("turn", "completed", "notLoaded");
        await h.Subscriptions.RefreshAsync(Ct);
        if (!desktopFirst) h.Desktop.Emit(DesktopObservation(h, running.Project(), finished));
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        var notice = Assert.Single(h.Box.Events);
        Assert.Equal(PushProtocol.Digest("completed:chat:turn"), notice.EventId);
        Assert.True(h.Desktop.Verifications >= 2); Assert.Equal(0, h.Source.Writes);
        h.Clock.Now = h.Clock.Now.AddSeconds(10); await h.Observer.TickAsync();
        Assert.Single(h.Box.Events);
    }
    [Fact]
    public async Task DesktopCompletionArrivingDuringNativeAuthorityCheckKeepsItsCandidateCurrent()
    {
        await using var h = new NativePushHarness(); h.Desktop.Available = true; await h.Start();
        var running = new NativePushState("turn", "inProgress", "active");
        var finished = new NativePushState("turn", "completed", "idle");
        h.Desktop.Emit(DesktopObservation(h, null, running));
        var arrivals = 0;
        h.Desktop.BeforeAvailable = () =>
        {
            arrivals++;
            // Apply already captured the running Desktop observation. Deliver
            // its real completion before Apply reenters its mutation lock.
            h.Desktop.Emit(DesktopObservation(h, running.Project(), finished));
        };
        h.Reads.State = NativePushReaderTests.ReadState("turn", "completed", "notLoaded");
        await h.Subscriptions.RefreshAsync(Ct);
        Assert.Equal(1, arrivals); Assert.Null(h.Desktop.BeforeAvailable);
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        var notice = Assert.Single(h.Box.Events);
        Assert.Equal(PushProtocol.Digest("completed:chat:turn"), notice.EventId);
        Assert.True(h.Desktop.Verifications >= 2); Assert.Equal(0, h.Source.Writes);
        h.Clock.Now = h.Clock.Now.AddSeconds(10); await h.Observer.TickAsync();
        Assert.Single(h.Box.Events); Assert.Equal(1, arrivals);
    }
    [Fact]
    public async Task DesktopIdleMetadataPatchKeepsTheObservedCompletionCandidateCurrent()
    {
        await using var h = new NativePushHarness(); h.Desktop.Available = true; await h.Start();
        var running = new NativePushState("turn", "inProgress", "active");
        var finished = new NativePushState("turn", "completed", "idle");
        h.Desktop.Emit(DesktopObservation(h, null, running));
        h.Reads.State = NativePushReaderTests.ReadState("turn", "completed", "notLoaded");
        await h.Subscriptions.RefreshAsync(Ct);
        var originalIdle = true;
        h.Desktop.Emit(new(h.Source.Thread with { Phase = "idle" }, running.Project(), finished.Project(), () => true, () => originalIdle));
        var updated = finished.Project(); updated["latestTokenUsageInfo"] = new JsonObject { ["totalTokens"] = 100 };
        originalIdle = false;
        h.Desktop.Emit(new(h.Source.Thread with { Phase = "idle" }, finished.Project(), updated, () => true, () => true));
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        var notice = Assert.Single(h.Box.Events);
        Assert.Equal(PushProtocol.Digest("completed:chat:turn"), notice.EventId);
        Assert.True(h.Desktop.Verifications >= 2); Assert.Equal(0, h.Source.Writes);
        h.Clock.Now = h.Clock.Now.AddSeconds(10); await h.Observer.TickAsync();
        Assert.Single(h.Box.Events);
    }
    [Theory]
    [InlineData("still-active")]
    [InlineData("newer-active")]
    [InlineData("newer-completed")]
    public async Task UnloadedNativeCompletionRequiresTheCurrentDesktopToConfirmTheSameIdleTurn(string kind)
    {
        await using var h = new NativePushHarness(); h.Desktop.Available = true; await h.Start();
        var running = new NativePushState("turn", "inProgress", "active");
        var finished = new NativePushState("turn", "completed", "idle");
        h.Desktop.Emit(DesktopObservation(h, null, running));
        h.Reads.State = NativePushReaderTests.ReadState("turn", "completed", "notLoaded"); await h.Subscriptions.RefreshAsync(Ct);
        h.Desktop.Emit(DesktopObservation(h, running.Project(), finished));
        // A fresh authority read can see newer work before its stream callback arrives.
        var fresh = kind == "still-active" ? new NativePushState("turn", "completed", "active")
            : kind == "newer-active" ? new NativePushState("newer", "inProgress", "active") : new NativePushState("newer", "completed", "idle");
        h.Desktop.Fresh = DesktopObservation(h, null, fresh);
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        Assert.Empty(h.Box.Events); Assert.True(h.Desktop.Verifications > 0); Assert.Equal(0, h.Source.Writes);
    }
    [Theory]
    [InlineData(false, "newer-active")]
    [InlineData(true, "newer-active")]
    [InlineData(false, "newer-completed")]
    [InlineData(true, "newer-completed")]
    [InlineData(false, "owner-changed")]
    [InlineData(true, "owner-changed")]
    public async Task FreshDesktopCompletionProofRejectsNewWorkOrOwnershipAtQueueAndDurableAdmission(bool atAdmission, string kind)
    {
        await using var h = new NativePushHarness(); h.Desktop.Available = true; await h.Start();
        var ownerCurrent = true;
        var running = new NativePushState("turn", "inProgress", "active");
        var finished = new NativePushState("turn", "completed", "idle");
        h.Desktop.Emit(DesktopObservation(h, null, running, () => ownerCurrent));
        h.Reads.State = NativePushReaderTests.ReadState("turn", "completed", "notLoaded"); await h.Subscriptions.RefreshAsync(Ct);
        h.Desktop.Emit(DesktopObservation(h, running.Project(), finished, () => ownerCurrent));
        var boundary = atAdmission ? 2 : 1;
        h.Desktop.BeforeVerify = () =>
        {
            if (h.Desktop.Verifications != boundary) return;
            if (kind == "owner-changed") ownerCurrent = false;
            else
            {
                var newer = kind == "newer-active" ? new NativePushState("newer", "inProgress", "active") : new NativePushState("newer", "completed", "idle");
                h.Desktop.Fresh = DesktopObservation(h, null, newer);
            }
        };
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        Assert.Empty(h.Box.Events); Assert.True(h.Desktop.Verifications >= boundary); Assert.Equal(0, h.Source.Writes);
    }
    [Fact]
    public async Task CurrentEngineCompletionWithoutDesktopOwnerUsesNativeStatusAndStableEventId()
    {
        await using var h = new NativePushHarness(); await h.Start();
        Assert.False(h.Desktop.Available); Assert.True(h.Subscriptions.Available);
        Assert.Equal("running", Assert.Single(h.Subscriptions.Observed()).Phase);
        await h.Complete(); var notice = Assert.Single(h.Box.Events);
        Assert.Equal("completed", notice.Kind); Assert.Equal(PushProtocol.Digest("completed:chat:turn"), notice.EventId);
        h.Clock.Now = h.Clock.Now.AddSeconds(10); await h.Observer.TickAsync();
        Assert.Single(h.Box.Events); Assert.Equal(0, h.Source.Writes);
    }
    [Theory]
    [InlineData("idle")]
    [InlineData("notLoaded")]
    public async Task ObservedNativeTurnCompletionNotifiesAfterItsRuntimeBecomesIdleOrUnloaded(string completedRuntime)
    {
        await using var h = new NativePushHarness();
        h.Desktop.Available = completedRuntime == "notLoaded";
        var status = "inProgress"; var runtime = "active";
        h.Reads.Read = (_, _) => Task.FromResult(NativePushReaderTests.ReadState("turn", status, runtime));
        await h.Start();
        Assert.Equal("running", Assert.Single(h.Subscriptions.Observed()).Phase);
        var running = new NativePushState("turn", "inProgress", "active");
        if (h.Desktop.Available) h.Desktop.Emit(DesktopObservation(h, null, running));
        status = "completed"; runtime = completedRuntime;
        await h.Subscriptions.RefreshAsync(Ct);
        if (h.Desktop.Available) h.Desktop.Emit(DesktopObservation(h, running.Project(), new("turn", "completed", "idle")));
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        var notice = Assert.Single(h.Box.Events);
        Assert.Equal("completed", notice.Kind); Assert.Equal(PushProtocol.Digest("completed:chat:turn"), notice.EventId);
        Assert.True(h.Source.Reads > 0); Assert.True(h.Reads.Calls >= 4);
        if (h.Desktop.Available) Assert.True(h.Desktop.Verifications >= 2);
        h.Clock.Now = h.Clock.Now.AddSeconds(10); await h.Observer.TickAsync();
        Assert.Single(h.Box.Events); Assert.Equal(0, h.Source.Writes);
    }
    [Fact]
    public async Task UnloadedNativeCompletionWithoutDesktopProofDoesNotInventIdle()
    {
        await using var h = new NativePushHarness(); await h.Start();
        h.Reads.State = NativePushReaderTests.ReadState("turn", "completed", "notLoaded");
        await h.Subscriptions.RefreshAsync(Ct);
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        Assert.Empty(h.Box.Events); Assert.Equal(0, h.Source.Writes);
    }
    [Theory]
    [InlineData("active")]
    [InlineData("unknown")]
    [InlineData(null)]
    public async Task CompletedNativeTurnWithActiveUnknownOrMissingRuntimeDoesNotNotify(string? completedRuntime)
    {
        await using var h = new NativePushHarness(); await h.Start();
        h.Reads.State = NativePushReaderTests.ReadState("turn", "completed", completedRuntime);
        await h.Subscriptions.RefreshAsync(Ct);
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync();
        Assert.Empty(h.Box.Events); Assert.Equal(0, h.Source.Writes);
    }
    [Fact]
    public async Task UnloadedCompletedStartupAndReadGapSnapshotsRemainBaselines()
    {
        await using var h = new NativePushHarness();
        h.Reads.State = NativePushReaderTests.ReadState("turn", "completed", "notLoaded"); await h.Start();
        h.Clock.Now = h.Clock.Now.AddSeconds(10); await h.Observer.TickAsync(); Assert.Empty(h.Box.Events);
        h.Reads.State = NativePushReaderTests.ReadState("next", "inProgress", "active"); await h.Subscriptions.RefreshAsync(Ct);
        h.Reads.Fail = true; await h.Subscriptions.RefreshAsync(Ct);
        h.Reads.Fail = false; h.Reads.State = NativePushReaderTests.ReadState("next", "completed", "notLoaded");
        await h.Subscriptions.RefreshAsync(Ct);
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync(); Assert.Empty(h.Box.Events);
        Assert.Equal(0, h.Source.Writes);
    }
    [Fact]
    public async Task NativeCompletedStartupAndUnknownGapsAreBaselinesNotReplayedNotifications()
    {
        await using var h = new NativePushHarness(); h.Reads.State = new("turn", "completed", "idle"); await h.Start();
        h.Clock.Now = h.Clock.Now.AddSeconds(10); await h.Observer.TickAsync(); Assert.Empty(h.Box.Events);
        h.Reads.State = new("next", "inProgress", "active"); await h.Subscriptions.RefreshAsync(Ct);
        h.Reads.Fail = true; await h.Subscriptions.RefreshAsync(Ct);
        h.Reads.Fail = false; h.Reads.State = new("next", "completed", "idle"); await h.Subscriptions.RefreshAsync(Ct);
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync(); Assert.Empty(h.Box.Events);
    }
    [Theory]
    [InlineData("queued")]
    [InlineData("legacy-queued")]
    [InlineData("legacy-invalid")]
    [InlineData("legacy-null")]
    [InlineData("truncated")]
    public async Task NativeCompletionStillRequiresAnEmptyCompleteAuthoritativeQueue(string kind)
    {
        await using var h = new NativePushHarness(); h.Source.QueueKind = kind; await h.Start(); await h.Complete();
        Assert.True(h.Source.Reads > 0); Assert.Empty(h.Box.Events); Assert.Equal(0, h.Source.Writes);
    }
    [Theory]
    [InlineData("failed")]
    [InlineData("interrupted")]
    public async Task NativeFailedOrInterruptedTurnsNeverNotifyCompletion(string status)
    {
        await using var h = new NativePushHarness(); await h.Start();
        h.Reads.State = new("turn", status, "idle"); await h.Subscriptions.RefreshAsync(Ct);
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync(); Assert.Empty(h.Box.Events);
    }
    [Fact]
    public async Task NativeCompletionWaitsForRuntimeIdleAndDoesNotDuplicateDesktopCompletion()
    {
        await using var h = new NativePushHarness(); await h.Start();
        var before = h.Reads.State.Project(); h.Reads.State = new("turn", "completed", "active"); await h.Subscriptions.RefreshAsync(Ct);
        h.Clock.Now = h.Clock.Now.AddSeconds(5); await h.Observer.TickAsync(); Assert.Empty(h.Box.Events);
        h.Desktop.Emit(new(h.Source.Thread, before, new NativePushState("turn", "completed", "idle").Project(), () => true, () => true));
        h.Reads.State = new("turn", "completed", "idle"); await h.Subscriptions.RefreshAsync(Ct); await h.Observer.TickAsync();
        Assert.Single(h.Box.Events); Assert.True(h.Reads.Calls >= 4);
    }
    [Fact]
    public async Task NativeFreshIdleVerificationRejectsANewTurnThatStartsDuringQueueRead()
    {
        await using var h = new NativePushHarness(); await h.Start();
        h.Source.QueueRead = () =>
        {
            h.Reads.State = new("new-turn", "inProgress", "active");
            return Task.FromResult(new QueuePage(1, "chat", "codex", [], false, "queue", 1));
        };
        await h.Complete(); Assert.True(h.Source.Reads > 0); Assert.Empty(h.Box.Events);
    }
    [Fact]
    public async Task NativeFreshIdleVerificationRunsAgainInsideDurableOutboxAdmission()
    {
        await using var h = new NativePushHarness(); await h.Start();
        h.Box.BeforeEnqueue = () => { h.Reads.State = new("new-turn", "inProgress", "active"); return Task.CompletedTask; };
        await h.Complete(); Assert.Empty(h.Box.Events);
    }
    [Fact]
    public async Task NativeObservationSourceVersionChangeFencesOldSnapshotsAndCreatesANewBaseline()
    {
        var reads = new NativeReads(); var desktop = new PushDesktop(); await using var monitor = new NativePushSubscriptions(reads.Capture, desktop, TimeProvider.System);
        var notices = new List<PushObservation>(); monitor.Changed += notices.Add;
        await monitor.ConnectAsync("one", Ct); monitor.Track(new("chat", "Synthetic", 1, "unknown", false, null), "one"); await monitor.RefreshAsync(Ct);
        var old = Assert.Single(notices); reads.Version++;
        await monitor.ConnectAsync("two", Ct); reads.State = new("turn", "completed", "idle");
        monitor.Track(new("chat", "Synthetic", 1, "unknown", false, null), "two"); await monitor.RefreshAsync(Ct);
        Assert.False(old.IsCurrentSource); Assert.Null(notices.Last().Previous); Assert.Null(PushTransitions.Transition("chat", false, notices.Last().Previous, notices.Last().Current));
    }
    [Fact]
    public async Task NativePollingRetainsDesktopMcpInputAndUnknownNativeStatusFallback()
    {
        var reads = new NativeReads(); var desktop = new PushDesktop { Available = true }; await using var monitor = new NativePushSubscriptions(reads.Capture, desktop, TimeProvider.System);
        var notices = new List<PushObservation>(); monitor.Changed += notices.Add;
        await monitor.ConnectAsync("source", Ct); var thread = new ThreadSummary("chat", "Synthetic", 1, "running", false, null);
        monitor.Track(thread, "source"); await monitor.RefreshAsync(Ct);
        var before = reads.State.Project(); var after = reads.State.Project(); after["requests"] = new JsonArray(new JsonObject());
        desktop.Emit(new(thread, before, after, () => true, () => false));
        Assert.Equal("input", PushTransitions.Transition("chat", false, notices.Last().Previous, notices.Last().Current)?.Kind);
        reads.Version++; reads.State = new(null, null, "unknown"); await monitor.ConnectAsync("new", Ct); monitor.Track(thread, "new"); await monitor.RefreshAsync(Ct);
        desktop.Emit(new(thread, before, new NativePushState("turn", "completed", "idle").Project(), () => true, () => true));
        Assert.Equal("completed", PushTransitions.Transition("chat", false, notices.Last().Previous, notices.Last().Current)?.Kind);
    }
    [Fact]
    public async Task NativeSubscriptionsAdmitRecentThreadsAfterTheThirtyTwoEntryBudgetIsFull()
    {
        var reads = new NativeReads { State = new("turn", "completed", "idle") }; await using var monitor = new NativePushSubscriptions(reads.Capture, new PushDesktop(), TimeProvider.System);
        await monitor.ConnectAsync("source", Ct);
        for (var i = 0; i < 32; i++) monitor.Track(new("old-" + i, "Synthetic", i, "unknown", false, null), "source");
        await monitor.RefreshAsync(Ct); monitor.Track(new("latest", "Newest", 100, "running", false, null), "source"); await monitor.RefreshAsync(Ct);
        Assert.Equal(32, monitor.Observed().Length); Assert.Contains(monitor.Observed(), x => x.Id == "latest"); Assert.DoesNotContain(monitor.Observed(), x => x.Id == "old-0");
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeCapacityRetainsObservedNativeAndDesktopCompletionsThroughAdmission(bool desktopCompletion)
    {
        var clock = new AccountClock(); var reads = new NativeReads(); var desktop = new PushDesktop();
        var running = new NativePushState("turn", "inProgress", "active"); var finished = new NativePushState("turn", "completed", "idle");
        var complete = false; reads.Read = (id, _) => Task.FromResult(id == "pending" && !complete ? running : finished);
        await using var monitor = new NativePushSubscriptions(reads.Capture, desktop, clock);
        var notices = new List<PushObservation>(); monitor.Changed += notice => { lock (notices) notices.Add(notice); };
        await monitor.ConnectAsync("source", Ct);
        var pending = new ThreadSummary("pending", "Completing chat", 0, "running", false, null); monitor.Track(pending, "source");
        for (var index = 0; index < 31; index++) monitor.Track(new("cold-" + index, "Cold baseline", index + 1, "unknown", false, null), "source");
        await monitor.RefreshAsync(Ct);
        complete = true;
        if (desktopCompletion)
        {
            desktop.Available = true;
            desktop.Emit(new(pending with { Phase = "running" }, null, running.Project(), () => true, () => false));
            desktop.Emit(new(pending with { Phase = "idle" }, running.Project(), finished.Project(), () => true, () => true));
        }
        await monitor.RefreshAsync(Ct);
        PushObservation completion; lock (notices) completion = notices.Last(notice => notice.Thread.Id == "pending");
        monitor.Track(new("latest", "Newest chat", 100, "running", false, null), "source");
        Assert.Contains(monitor.Observed(), row => row.Id == "pending"); Assert.Contains(monitor.Observed(), row => row.Id == "latest");
        Assert.DoesNotContain(monitor.Observed(), row => row.Id == "cold-0"); Assert.True(completion.IsCurrentSource); Assert.True(completion.IsCurrentIdle);
        clock.Now += TimeSpan.FromSeconds(31);
        monitor.Track(new("next", "Next chat", 101, "running", false, null), "source");
        Assert.DoesNotContain(monitor.Observed(), row => row.Id == "pending"); Assert.Equal(32, monitor.Observed().Length);
        if (!desktopCompletion) { Assert.False(completion.IsCurrentSource); Assert.False(completion.IsCurrentIdle); }
    }
    [Fact]
    public async Task NativeShutdownJoinsHeldVerificationReadsAndFencesTheirLateResults()
    {
        var reads = new NativeReads { State = new("turn", "completed", "idle") }; var desktop = new PushDesktop(); var monitor = new NativePushSubscriptions(reads.Capture, desktop, TimeProvider.System);
        await monitor.ConnectAsync("source", Ct); monitor.Track(new("chat", "Synthetic", 1, "idle", false, null), "source"); await monitor.RefreshAsync(Ct);
        var entered = Signal(); var release = Signal(); reads.Read = async (_, _) => { entered.TrySetResult(); await release.Task; return reads.State; };
        var checking = monitor.VerifyIdleAsync("chat", PushProtocol.Digest("completed:chat:turn"), Ct); await entered.Task.WaitAsync(Ct);
        var closing = monitor.DisposeAsync().AsTask(); Assert.False(closing.IsCompleted); release.TrySetResult();
        await closing; Assert.False(await checking); Assert.True(desktop.Closed); Assert.False(monitor.Available);
    }
}

public sealed class NativePushReaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    [Theory]
    [InlineData("final,middle,running", "completed,completed,completed", true)]
    [InlineData("final,middle,running", "completed,interrupted,completed", false)]
    [InlineData("final,middle,other", "completed,completed,completed", false)]
    [InlineData("newer,final,running", "completed,completed,completed", false)]
    [InlineData("final,middle,middle,running", "completed,completed,completed,completed", false)]
    public void CompletedSequenceRequiresTheExactNewestAndObservedTurnsInOneCompletedPrefix(string ids, string states, bool expected)
    {
        var rows = ids.Split(',').Zip(states.Split(','), (id, status) => new { id, status }).ToArray();
        Assert.Equal(expected, NativePushReader.CompletedSequence(JsonSerializer.SerializeToElement(new { data = rows }), "running", "final", 8));
    }
    internal static NativePushState ReadState(string? turnId, string status, string? runtime)
    {
        var thread = new JsonObject { ["id"] = "chat" };
        if (runtime is not null) thread["status"] = new JsonObject { ["type"] = runtime };
        var turns = turnId is null ? Array.Empty<object>() : [new { id = turnId, status }];
        return NativePushReader.Parse("chat", JsonSerializer.SerializeToElement(new { data = turns }), JsonSerializer.SerializeToElement(new { thread }));
    }
    [Theory]
    [InlineData("completed", "idle", true)]
    [InlineData("completed", "notLoaded", false)]
    [InlineData("completed", "active", false)]
    [InlineData("completed", "unknown", false)]
    [InlineData("completed", null, false)]
    [InlineData("inProgress", "notLoaded", false)]
    [InlineData("failed", "notLoaded", false)]
    [InlineData("interrupted", "notLoaded", false)]
    public void NativeRuntimeOnlyAuthorizesIdleForCompletedLoadedOrUnloadedTurns(string status, string? runtime, bool idle)
    {
        var value = ReadState("turn", status, runtime);
        Assert.Equal(idle, value.Idle);
        Assert.Equal("turn", value.TurnId); Assert.Equal(status, value.TurnStatus);
        if (idle) Assert.Equal("idle", value.Runtime);
        if (runtime == "notLoaded") { Assert.Equal("unloaded", value.Runtime); Assert.False(value.Known); }
    }
    [Fact]
    public void UnloadedThreadWithoutATurnDoesNotAuthorizeCompletion()
    {
        var value = ReadState(null, "completed", "notLoaded");
        Assert.False(value.Idle); Assert.Null(value.TurnId); Assert.Equal("unloaded", value.Runtime); Assert.False(value.Known);
    }
    [Theory]
    [InlineData("idle")]
    [InlineData("notLoaded")]
    public async Task ActualNativeReadProtocolSeesOwnerlessCurrentEngineWithoutRetainingItemBodies(string runtime)
    {
        await using var peer = new NativeSourcePeer();
        peer.Thread = JsonSerializer.SerializeToElement(new { id = "fixture", originator = "codex-tui", status = new { type = runtime } });
        peer.ExtraSend = (stream, request) =>
        {
            Assert.Equal("thread/turns/list", request.GetProperty("method").GetString()); var input = request.GetProperty("params");
            Assert.Equal(1, input.GetProperty("limit").GetInt32()); Assert.Equal("summary", input.GetProperty("itemsView").GetString()); Assert.Equal("desc", input.GetProperty("sortDirection").GetString());
            stream.Reply(request, new { data = new[] { new { id = "turn", status = "completed", items = new[] { new { text = "PRIVATE_TRANSCRIPT_BODY" } } } }, nextCursor = (string?)null });
        };
        var epoch = await peer.Source.IdentityAsync(Ct); var reader = new NativePushReader(peer.Context).Capture(epoch);
        var status = await reader.ReadAsync("fixture", Ct);
        Assert.Equal(runtime == "idle", status.Idle); Assert.Equal(runtime == "idle", status.Known);
        Assert.Equal(runtime == "idle" ? "idle" : "unloaded", status.Runtime); Assert.Equal("turn", status.TurnId);
        Assert.DoesNotContain("PRIVATE_TRANSCRIPT_BODY", status.Project().ToJsonString());
        Assert.All(peer.Requests, x => Assert.Contains(x.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/turns/list", "thread/read" }));
        peer.AccountId = "replacement-account"; await peer.Source.IdentityAsync(Ct); Assert.False(reader.IsCurrent);
        await Assert.ThrowsAsync<ApiFault>(() => reader.ReadAsync("fixture", Ct));
    }
    [Theory]
    [InlineData("wrong-thread")]
    [InlineData("too-many")]
    [InlineData("bad-turn")]
    [InlineData("bad-status")]
    public void MalformedNativeStatusDoesNotAuthorizeCompletion(string fault)
    {
        var metadata = JsonSerializer.SerializeToElement(new { thread = new { id = fault == "wrong-thread" ? "wrong" : "chat", status = new { type = "idle" } } });
        var rows = Enumerable.Range(0, fault == "too-many" ? 2 : 1).Select(_ => new { id = fault == "bad-turn" ? "bad/id" : "turn", status = fault == "bad-status" ? "arbitrary" : "completed" }).ToArray();
        Assert.Throws<InvalidDataException>(() => NativePushReader.Parse("chat", JsonSerializer.SerializeToElement(new { data = rows }), metadata));
    }
}
