using CodexMobile.Contracts;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Push;
using CodexMobile.Core.Storage;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Server.Hosting;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Xunit;

namespace CodexMobile.Tests;

public sealed partial class PushObserverTests
{
    private sealed class HostedSchedulingSource(TestClock clock) : Source(clock), IPushSubscriptionSource
    {
        internal Monitor? Subscription;
        public IPushSubscriptions OpenPushSubscriptions() => Subscription = new(this);
    }
    private sealed class SchedulingClock(TestClock clock) : TimeProvider
    {
        internal readonly TaskCompletionSource<StorageTimerClock.Timer> Created = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override DateTimeOffset GetUtcNow() => clock.Now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(TimeSpan.FromSeconds(5), period);
            var timer = new StorageTimerClock.Timer(callback, state); timer.Change(dueTime, period); Created.TrySetResult(timer); return timer;
        }
    }
    private sealed class SchedulingRelay : IPushRelayClient
    {
        internal readonly Channel<JsonObject> Sent = Channel.CreateUnbounded<JsonObject>();
        public Task<JsonElement> CallAsync(JsonObject envelope, CancellationToken ct)
        {
            if (envelope["action"]?.GetValue<string>() == "send") Sent.Writer.TryWrite((JsonObject)envelope.DeepClone());
            return Task.FromResult(JsonSerializer.SerializeToElement(new { active = true, delivery = "accepted" }));
        }
    }

    [Fact(Timeout = 30000)]
    public async Task HostedTimerDeliversCompletionWithoutHttpWhileQuestionAcquisitionIsHeld()
    {
        var ct = TestContext.Current.CancellationToken;
        using var home = new TestDirectory(); var clock = new TestClock(); var timerClock = new SchedulingClock(clock);
        var source = new HostedSchedulingSource(clock) { FailQuestions = true }; var entered = Signal(); var release = Signal();
        source.QuestionRead = async () => { entered.TrySetResult(); await release.Task; return new(1, "unavailable", [], false, true, null, "questions", 1); };
        var documents = new PrivateDocuments(home.Root); var auth = new DeviceAuthorization(documents, clock); await auth.InitializeAsync("source", Ct);
        var transport = new SchedulingRelay(); var diagnostics = new PushDiagnostics(clock);
        await using var relay = new PushBridge(documents, "https://synthetic-relay.invalid", () => auth.Identity.ServerId,
            id => auth.Devices().Any(device => device.Id == id), transport, clock, diagnostics: diagnostics);
        await relay.InitializeAsync(Ct); var enrollment = await auth.EnrollmentAsync(Ct);
        var phone = await auth.PairAsync(new(enrollment.Secret, "Synthetic", Guid.NewGuid().ToString()), new(1, auth.Identity.ServerId, auth.Identity.AccountEpoch, new() { Push = true }), Ct);
        var registration = await relay.RegisterAsync(phone.DeviceId, new string('a', 100), PushProtocol.Encode(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)), ct: Ct);
        await relay.ConfirmAsync(phone.DeviceId, registration.BindingId, new string('a', 43), ct: Ct);
        using var worker = new PushWorker(new ServerSettings { Maintenance = true }, source, relay, auth, new BackgroundFailures(), timerClock, diagnostics);
        await worker.StartAsync(ct);
        try
        {
            var timer = await timerClock.Created.Task.WaitAsync(SchedulingTimeout, Ct); await entered.Task.WaitAsync(SchedulingTimeout, Ct);
            var monitor = Assert.IsType<Monitor>(source.Subscription); monitor.Emit(State("hosted", true)); monitor.Emit(State("hosted", false));
            clock.Now += TimeSpan.FromSeconds(6); timer.Fire();
            var sent = await transport.Sent.Reader.ReadAsync(Ct).AsTask().WaitAsync(SchedulingTimeout, Ct);
            Assert.Equal(PushProtocol.Digest("completed:chat:hosted"), sent["payload"]?["eventId"]?.GetValue<string>());
            Assert.False(release.Task.IsCompleted); Assert.True(source.Reads > 0); Assert.Equal(0, source.Writes);
            var closing = worker.CloseAsync(); Assert.False(closing.IsCompleted);
            release.TrySetResult(); await closing.WaitAsync(SchedulingTimeout, Ct);
        }
        finally { release.TrySetResult(); await worker.StopAsync(Ct); }
    }

    private static readonly TimeSpan SchedulingTimeout = TimeSpan.FromSeconds(10);

    private static Source SchedulingSource(TestClock clock) => new(clock)
    {
        // The shared Monitor exposes a separate waiting chat through this flag.
        // Override its question read so the completed chat keeps its idle guard.
        FailQuestions = true,
        QuestionRead = () => Task.FromResult(new QuestionPage(1, "unavailable", [], false, true, null, "questions", clock.Now.ToUnixTimeMilliseconds()))
    };

    private sealed class HeldSchedulingRead(Source source, TestClock clock, string kind)
    {
        internal readonly TaskCompletionSource Entered = Signal();
        internal readonly TaskCompletionSource Release = Signal();
        private int reads;
        internal int Reads => Volatile.Read(ref reads);

        internal void Install()
        {
            if (kind == "catalog") source.CatalogRead = Catalog;
            else source.QuestionRead = Questions;
        }

        private async Task Wait()
        {
            Interlocked.Increment(ref reads);
            Entered.TrySetResult();
            await Release.Task;
        }

        private async Task<ThreadPage> Catalog()
        {
            await Wait();
            return new(1, [source.Thread], [], null, "updated-desc", "catalog", clock.Now.ToUnixTimeMilliseconds());
        }

        private async Task<QuestionPage> Questions()
        {
            await Wait();
            return new(1, "unavailable", [new PendingQuestion("late-question", "turn", "Synthetic question", ["Yes"], null)], false, true, null, "questions", clock.Now.ToUnixTimeMilliseconds());
        }
    }

    // Models already admitted outbox rows and retryable relay delivery separately.
    // This is unit evidence for scheduling, not a disk/relay integration test.
    private sealed class SchedulingOutbox : IPushOutbox
    {
        private readonly Outbox storage = new();
        private readonly object gate = new();
        private readonly List<PushEvent> delivered = [];
        private int ticks;
        internal bool RelayAvailable = true;
        internal int Ticks => Volatile.Read(ref ticks);
        internal PushEvent[] Events => storage.Events;
        internal PushEvent[] Delivered { get { lock (gate) return delivered.ToArray(); } }
        public bool HasTargets() => storage.HasTargets();
        public Task EnqueueAsync(PushEvent value, string? onlyDevice = null, Func<Task<bool>>? admit = null, CancellationToken ct = default)
            => storage.EnqueueAsync(value, onlyDevice, admit, ct);
        public Task ClearSourceAsync() => storage.ClearSourceAsync();
        public async Task TickAsync(Func<Task<bool>>? sourceCurrent = null)
        {
            Interlocked.Increment(ref ticks);
            if (sourceCurrent is not null && !await sourceCurrent()) return;
            if (!RelayAvailable) return;
            lock (gate)
                foreach (var value in Events)
                    if (!delivered.Any(row => row.EventId == value.EventId)) delivered.Add(value);
        }
    }

    private static async Task CloseSchedulingObserver(PushObserver observer, HeldSchedulingRead held, Task firstTick)
    {
        held.Release.TrySetResult();
        await Task.WhenAll(firstTick, observer.DisposeAsync().AsTask()).WaitAsync(SchedulingTimeout);
    }

    [Theory]
    [InlineData("catalog")]
    [InlineData("questions")]
    public async Task CompletionDispatchFinishesOnSecondTickWhileAcquisitionRemainsHeld(string kind)
    {
        var clock = new TestClock(); var source = SchedulingSource(clock); var box = new SchedulingOutbox(); var monitor = new Monitor(source);
        var observer = new PushObserver(source, box, () => monitor, clock); var held = new HeldSchedulingRead(source, clock, kind);
        var firstTick = Task.CompletedTask;
        try
        {
            await observer.TickAsync().WaitAsync(SchedulingTimeout, Ct);
            monitor.Emit(State("one", true)); monitor.Emit(State("one", false));
            held.Install(); firstTick = observer.TickAsync();
            await held.Entered.Task.WaitAsync(SchedulingTimeout, Ct);
            Assert.Empty(box.Events);

            clock.Now = clock.Now.AddSeconds(6);
            await observer.TickAsync().WaitAsync(SchedulingTimeout, Ct);

            Assert.False(held.Release.Task.IsCompleted);
            var completion = Assert.Single(box.Events);
            Assert.Equal(new PushEvent("completed", "chat", PushProtocol.Digest("completed:chat:one"), source.Thread.Title, "one"),
                new PushEvent(completion.Kind, completion.ThreadId, completion.EventId, completion.ThreadTitle, completion.TurnId));
            Assert.Equal(completion, Assert.Single(box.Delivered));
            Assert.True(source.Reads > 0);
            Assert.Equal(1, held.Reads);
            await observer.TickAsync().WaitAsync(SchedulingTimeout, Ct);
            Assert.Single(box.Events); Assert.Single(box.Delivered); Assert.Equal(1, held.Reads);
            Assert.Equal(0, source.Writes);
        }
        finally { await CloseSchedulingObserver(observer, held, firstTick); }
    }

    [Theory]
    [InlineData("catalog")]
    [InlineData("questions")]
    public async Task PreviouslyAdmittedOutboxDeliveryRetriesWhileAcquisitionRemainsHeld(string kind)
    {
        var clock = new TestClock(); var source = SchedulingSource(clock); var box = new SchedulingOutbox { RelayAvailable = false }; var monitor = new Monitor(source);
        var observer = new PushObserver(source, box, () => monitor, clock); var held = new HeldSchedulingRead(source, clock, kind);
        var firstTick = Task.CompletedTask;
        try
        {
            await observer.TickAsync().WaitAsync(SchedulingTimeout, Ct);
            var saved = new PushEvent("completed", "saved-chat", PushProtocol.Digest("completed:saved-chat:saved-turn"), "Synthetic retained completion");
            await box.EnqueueAsync(saved, ct: Ct).WaitAsync(SchedulingTimeout, Ct);
            await observer.TickAsync().WaitAsync(SchedulingTimeout, Ct);
            Assert.Equal(saved, Assert.Single(box.Events)); Assert.Empty(box.Delivered);

            held.Install(); firstTick = observer.TickAsync();
            await held.Entered.Task.WaitAsync(SchedulingTimeout, Ct);
            var ticks = box.Ticks; box.RelayAvailable = true; clock.Now = clock.Now.AddSeconds(6);
            await observer.TickAsync().WaitAsync(SchedulingTimeout, Ct);

            Assert.False(held.Release.Task.IsCompleted);
            Assert.True(box.Ticks > ticks);
            Assert.Equal(saved, Assert.Single(box.Delivered));
            Assert.Equal(1, held.Reads); Assert.Equal(0, source.Writes);
        }
        finally { await CloseSchedulingObserver(observer, held, firstTick); }
    }

    [Theory]
    [InlineData("catalog", "queued")]
    [InlineData("questions", "queued")]
    [InlineData("catalog", "truncated")]
    [InlineData("questions", "truncated")]
    [InlineData("catalog", "read-failure")]
    [InlineData("questions", "read-failure")]
    [InlineData("catalog", "next-turn")]
    [InlineData("questions", "next-turn")]
    public async Task IndependentDispatchRetainsQueueAndNewTurnSafetyDuringHeldAcquisition(string kind, string unsafeState)
    {
        var clock = new TestClock(); var source = SchedulingSource(clock); var box = new SchedulingOutbox(); var monitor = new Monitor(source);
        var observer = new PushObserver(source, box, () => monitor, clock); var held = new HeldSchedulingRead(source, clock, kind);
        var firstTick = Task.CompletedTask;
        try
        {
            await observer.TickAsync().WaitAsync(SchedulingTimeout, Ct);
            monitor.Emit(State("one", true)); monitor.Emit(State("one", false));
            held.Install(); firstTick = observer.TickAsync();
            await held.Entered.Task.WaitAsync(SchedulingTimeout, Ct);
            if (unsafeState == "next-turn") monitor.Emit(State("two", true));
            else source.QueueKind = unsafeState;
            var ticks = box.Ticks; clock.Now = clock.Now.AddSeconds(6);
            await observer.TickAsync().WaitAsync(SchedulingTimeout, Ct);

            Assert.False(held.Release.Task.IsCompleted);
            Assert.True(box.Ticks > ticks);
            Assert.Empty(box.Events); Assert.Empty(box.Delivered);
            if (unsafeState != "next-turn") Assert.True(source.Reads > 0);
            Assert.Equal(1, held.Reads); Assert.Equal(0, source.Writes);
        }
        finally { await CloseSchedulingObserver(observer, held, firstTick); }
    }

    [Theory]
    [InlineData("catalog")]
    [InlineData("questions")]
    public async Task DisposalStillOwnsHeldAcquisitionAfterSecondTickAndRefusesLateCallbacks(string kind)
    {
        var clock = new TestClock(); var source = SchedulingSource(clock); var box = new SchedulingOutbox(); var monitor = new Monitor(source);
        var observer = new PushObserver(source, box, () => monitor, clock); var held = new HeldSchedulingRead(source, clock, kind);
        var firstTick = Task.CompletedTask;
        try
        {
            await observer.TickAsync().WaitAsync(SchedulingTimeout, Ct);
            held.Install(); firstTick = observer.TickAsync();
            await held.Entered.Task.WaitAsync(SchedulingTimeout, Ct);
            await observer.TickAsync().WaitAsync(SchedulingTimeout, Ct);

            var closing = observer.DisposeAsync().AsTask();
            await Assert.ThrowsAsync<TimeoutException>(() => closing.WaitAsync(TimeSpan.FromMilliseconds(100), Ct));
            monitor.Emit(State("late", true)); monitor.Emit(State("late", true, true)); monitor.Emit(State("late", false));
            clock.Now = clock.Now.AddSeconds(6);
            var ticks = box.Ticks;
            await observer.TickAsync().WaitAsync(SchedulingTimeout, Ct);
            Assert.Equal(ticks, box.Ticks);
            Assert.Empty(box.Events); Assert.False(closing.IsCompleted);
        }
        finally { await CloseSchedulingObserver(observer, held, firstTick); }

        Assert.True(monitor.Closed);
        monitor.Emit(State("after-close", true)); monitor.Emit(State("after-close", true, true)); monitor.Emit(State("after-close", false));
        var closedTicks = box.Ticks;
        await observer.TickAsync().WaitAsync(SchedulingTimeout, Ct);
        Assert.Equal(closedTicks, box.Ticks);
        Assert.Empty(box.Events); Assert.Empty(box.Delivered); Assert.Equal(0, source.Writes);
    }
}
