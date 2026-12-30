using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Catalog;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Observation;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Push;
using CodexMobile.Core.Queues;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Storage;
using CodexMobile.Server.Hosting;
using Xunit;

namespace CodexMobile.Tests;

public sealed partial class PushObserverTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static JsonObject? Object(JsonElement value) => LegacyJson.Own(value) as JsonObject;
    private static async Task<JsonDocument> Corpus() => JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "push-observer-cases.json"), Ct));
    private class Source(TestClock clock) : ICodexSource, IThreadCatalogSource, IQuestionSource, IPushQuestionVerifier, IChatQueueSource
    {
        internal string Epoch = "source";
        internal ThreadSummary Thread = new("chat", "Synthetic project", 1, "running", false, null);
        internal string QueueKind = "empty";
        internal string[] QuestionIds = [];
        internal bool FailQuestions, Disposed;
        internal int Reads, Writes;
        internal Func<CancellationToken, Task<string>>? Identity;
        internal Func<Task<ThreadPage>>? CatalogRead;
        internal Func<Task<QueuePage>>? QueueRead;
        internal Func<Task<QuestionPage>>? QuestionRead;
        internal Func<string, Task<QuestionPage>>? QuestionReadForThread;
        internal Func<Task<QuestionPage>>? FreshPushQuestionRead;
        internal Func<PendingQuestion, string?>? NativeQuestionEventId;
        public Capabilities Capabilities => new() { MessageQueue = true, Questions = true };
        public SourceHealth Health => new("ready", null);
        public Task<string> IdentityAsync(CancellationToken ct) => Identity?.Invoke(ct) ?? Task.FromResult(Epoch);
        public Task<ThreadPage> ThreadsAsync(string epoch, string? cursor, ThreadFilter filter, CancellationToken ct) => CatalogRead?.Invoke() ?? Task.FromResult(new ThreadPage(1, [Thread], [], null, "updated-desc", "catalog", clock.Now.ToUnixTimeMilliseconds()));
        public Task<QuestionPage> QuestionsAsync(string id, string epoch, CancellationToken ct)
        {
            if (QuestionReadForThread is not null) return QuestionReadForThread(id);
            if (QuestionRead is not null) return QuestionRead();
            if (FailQuestions) throw new IOException("Synthetic question outage.");
            return Task.FromResult(new QuestionPage(1, id, QuestionIds.Select(key => new PendingQuestion(key, "turn", "Synthetic question", ["Yes"], null)).ToArray(), false, true, null, "questions", clock.Now.ToUnixTimeMilliseconds()));
        }
        public async Task<PushQuestionRead> ReadFreshPushQuestionsAsync(string id, string epoch, CancellationToken ct)
        {
            var page = await (FreshPushQuestionRead?.Invoke() ?? QuestionsAsync(id, epoch, ct));
            return new(page, new(epoch, 0, () => { if (Epoch != epoch) throw ApiFault.SourceChanged(); }))
                { CurrentNativeEventId = NativeQuestionEventId };
        }
        public Task<QueuePage> ReadQueueAsync(string id, string epoch, CancellationToken ct)
        {
            Reads++; if (QueueRead is not null) return QueueRead(); if (QueueKind == "read-failure") throw new IOException("Synthetic queue outage.");
            var item = new QueueItem("row", new("row", "Synthetic queued message", null, null, [], []), [], "queued", null, 1);
            var page = new QueuePage(1, QueueKind == "wrong-thread" ? "wrong" : id, "codex", QueueKind == "queued" ? [item] : [], QueueKind == "truncated", "queue", clock.Now.ToUnixTimeMilliseconds());
            if (QueueKind is "legacy-queued" or "legacy-invalid" or "legacy-null") page = page with { LegacyItems = JsonSerializer.SerializeToElement<object?>(QueueKind == "legacy-queued" ? new object[] { new { recovery = true } } : QueueKind == "legacy-null" ? null : new { malformed = true }) };
            return Task.FromResult(page);
        }
        private Exception Write() { Writes++; return new InvalidOperationException("A push read cannot mutate the source."); }
        public Task<CommandAction> EnqueueAsync(string id, MessageRequest message, ResolvedUpload[] files, CommandContext authority, CancellationToken ct) => throw Write();
        public Task MutateQueueAsync(string id, QueueMutationRequest request, CommandContext authority, IQueueClaimCheckpoints? hooks, CancellationToken ct) => throw Write();
    public Task ClaimQueueAsync(string id, string item, string expectedRevision, CommandContext authority, IQueueClaimCheckpoints hooks, CancellationToken ct) => throw Write();
        public Task RecoverQueueAsync(string id, JsonElement original, bool immediate, CommandContext authority, CancellationToken ct) => throw Write();
        public Task<QueueEvidence> InspectQueueAsync(string id, JsonElement[] originals, string epoch, Func<Task> authorize, CancellationToken ct) => throw Write();
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
    private sealed class Outbox : IPushOutbox
    {
        private readonly object gate = new();
        private readonly Channel<bool> changed = Channel.CreateUnbounded<bool>();
        internal bool Targets = true;
        internal Func<Task>? BeforeEnqueue;
        private readonly List<PushEvent> events = [];
        internal PushEvent[] Events { get { lock (gate) return events.ToArray(); } }
        public bool HasTargets() => Targets;
        public async Task EnqueueAsync(PushEvent value, string? onlyDevice = null, Func<Task<bool>>? admit = null, CancellationToken ct = default)
        {
            if (BeforeEnqueue is not null) await BeforeEnqueue();
            if (admit is not null && !await admit()) return;
            lock (gate) events.Add(value); changed.Writer.TryWrite(true);
        }
        internal async Task Count(int expected) { while (Events.Length < expected) await changed.Reader.ReadAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct); }
        public Task ClearSourceAsync() => Task.CompletedTask;
        public Task TickAsync(Func<Task<bool>>? sourceCurrent = null) => Task.CompletedTask;
    }
    private sealed class Monitor(Source source) : IPushSubscriptions, IPushCompletionVerifier
    {
        internal bool Valid = true, Closed;
        internal Func<int, bool>? Verification;
        internal Func<Task>? Connecting;
        internal Action? RefreshRead;
        internal ThreadSummary? AdditionalThread;
        internal ThreadSummary[]? ObservedThreads;
        internal int Verifications;
        private JsonObject? current;
        public event Action<PushObservation>? Changed;
        public bool Available { get; set; }
        public async Task ConnectAsync(string epoch, CancellationToken ct) { if (Connecting is not null) await Connecting(); Available = true; }
        public void Track(ThreadSummary thread, string epoch) { }
        public void Refresh() => RefreshRead?.Invoke();
        public Task<bool> VerifyIdleAsync(string threadId, string eventId, CancellationToken cancellationToken = default)
            => Task.FromResult(Verification?.Invoke(++Verifications) ?? true);
        public ThreadSummary[] Observed() => ObservedThreads ?? (source.FailQuestions ? [source.Thread with { Id = "unavailable", Phase = "waiting" }]
            : AdditionalThread is { } additional ? [additional, source.Thread] : [source.Thread]);
        internal void Emit(JsonObject state)
        {
            var previous = current; current = state;
            var requests = state["requests"] as JsonArray;
            source.Thread = source.Thread with { Phase = requests?.Count > 0 ? "waiting" : state["threadRuntimeStatus"]?["type"]?.GetValue<string>() == "active" ? "running" : "idle" };
            Changed?.Invoke(new(source.Thread, previous, state, () => !Closed && Valid, () => Available && Valid && ReferenceEquals(current, state) && source.Thread.Phase == "idle"));
        }
        public ValueTask DisposeAsync() { Closed = true; Available = false; return ValueTask.CompletedTask; }
    }
    private static object[] Normalized(Outbox box) => box.Events.Select(value => (object)new { kind = value.Kind, threadId = value.ThreadId, eventId = value.Kind == "input" && Guid.TryParse(value.EventId, out _) ? "$input" : value.EventId, threadTitle = value.ThreadTitle }).ToArray();
    private static JsonObject State(string turn, bool running, bool input = false) => new()
    {
        ["resumeState"] = "resumed", ["requests"] = input ? new JsonArray(new JsonObject()) : new JsonArray(), ["threadRuntimeStatus"] = new JsonObject { ["type"] = running ? "active" : "idle" },
        ["turns"] = new JsonArray(new JsonObject { ["turnId"] = turn, ["status"] = running ? "inProgress" : "completed" })
    };
    [Fact]
    public async Task PushTransitionsMatchActualLegacySuccessfulTurnInputAndPaginatedMetadata()
    {
        using var corpus = await Corpus();
        foreach (var row in corpus.RootElement.GetProperty("transitions").EnumerateArray())
        {
            var result = PushTransitions.Transition("chat", row.GetProperty("queued").GetBoolean(), Object(row.GetProperty("previous")), Object(row.GetProperty("current")));
            var actual = result is null ? JsonSerializer.SerializeToElement<object?>(null) : JsonSerializer.SerializeToElement(new { kind = result.Kind, threadId = result.ThreadId, eventId = result.Kind == "input" ? "$input" : result.EventId });
            Assert.Equal(LegacyJson.Stringify(row.GetProperty("result")), LegacyJson.Stringify(actual));
        }
    }
    [Theory]
    [InlineData("drained")]
    [InlineData("queued")]
    [InlineData("legacy-queued")]
    [InlineData("legacy-invalid")]
    [InlineData("legacy-null")]
    [InlineData("truncated")]
    [InlineData("wrong-thread")]
    [InlineData("read-failure")]
    [InlineData("next-turn")]
    [InlineData("source-change")]
    [InlineData("disconnect")]
    [InlineData("no-targets")]
    [InlineData("runtime-idle")]
    [InlineData("questions")]
    [InlineData("mcp")]
    [InlineData("question-failure")]
    [InlineData("subscription-lost")]
    public async Task PushObserverMatchesActualLegacyQueuesQuestionsRuntimeAndSourceTraces(string name)
    {
        using var corpus = await Corpus(); var row = corpus.RootElement.GetProperty("scenarios").EnumerateArray().Single(value => value.GetProperty("name").GetString() == name);
        var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(1000) }; var source = new Source(clock); var box = new Outbox(); Monitor? monitor = null;
        await using var observer = new PushObserver(source, box, () => monitor = new(source), clock);
        var index = 0;
        foreach (var step in row.GetProperty("steps").EnumerateArray())
        {
            var action = step.GetProperty("action").GetString(); var input = step.GetProperty("input");
            if (action == "tick") { if (input.TryGetProperty("advance", out var advance)) clock.Now = clock.Now.AddMilliseconds(advance.GetInt64()); await observer.TickAsync(); }
            else if (action == "emit") monitor!.Emit(Object(input.GetProperty("state"))!);
            else if (action == "queue") source.QueueKind = input.GetProperty("kind").GetString()!;
            else if (action == "source") source.Epoch = input.GetProperty("epoch").GetString()!;
            else if (action == "targets") box.Targets = input.GetProperty("value").GetBoolean();
            else if (action == "disconnect") monitor!.Available = false;
            else if (action == "questions") source.QuestionIds = input.GetProperty("ids").EnumerateArray().Select(value => value.GetString()!).ToArray();
            else if (action == "question-failure") source.FailQuestions = true;
            else if (action == "lost") monitor!.Valid = false;
            var expected = step.GetProperty("expected"); await box.Count(expected.GetProperty("events").GetArrayLength());
            Assert.True(LegacyJson.Stringify(expected.GetProperty("events")) == LegacyJson.Stringify(JsonSerializer.SerializeToElement(Normalized(box))), name + " step " + index + " events");
            Assert.True(expected.GetProperty("reads").GetInt32() == source.Reads, name + " step " + index + " reads"); index++;
        }
        Assert.Equal(0, source.Writes);
    }
    [Fact]
    public async Task PushCompletionCannotSurviveANewTurnWhileItsAuthoritativeQueueReadIsHeld()
    {
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox(); var monitor = new Monitor(source); var entered = Signal(); var release = Signal();
        await using var observer = new PushObserver(source, box, () => monitor, clock); await observer.TickAsync(); monitor.Emit(State("one", true)); monitor.Emit(State("one", false));
        source.QueueRead = async () => { entered.TrySetResult(); await release.Task; return new(1, "chat", "codex", [], false, "queue", 1); };
        clock.Now = clock.Now.AddSeconds(6); var verifying = observer.TickAsync(); await entered.Task.WaitAsync(Ct);
        monitor.Emit(State("two", true)); release.TrySetResult(); await verifying; Assert.Empty(box.Events); Assert.Equal(0, source.Writes);
    }
    [Fact]
    public async Task CatalogDiscoveryFailureCannotStopPreviouslyTrackedCompletionObservation()
    {
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox(); var monitor = new Monitor(source);
        var diagnostics = new PushDiagnostics(clock); var failures = 0;
        await using var observer = new PushObserver(source, box, () => monitor, clock, () => failures++, diagnostics: diagnostics);
        await observer.TickAsync(); monitor.Emit(State("one", true));
        source.CatalogRead = () => Task.FromException<ThreadPage>(new IOException("PRIVATE_CATALOG_FAILURE"));
        monitor.RefreshRead = () => monitor.Emit(State("one", false));
        await observer.TickAsync();
        Assert.Equal(1, diagnostics.Snapshot().Counters.GetValueOrDefault("observation.candidateObserved"));
        Assert.Empty(box.Events);
        clock.Now = clock.Now.AddSeconds(6); await observer.TickAsync();
        Assert.Equal(PushProtocol.Digest("completed:chat:one"), Assert.Single(box.Events).EventId);
        Assert.Equal(2, failures); Assert.Equal(2, diagnostics.Snapshot().Counters.GetValueOrDefault("observation.catalogFailure"));
        await observer.TickAsync(); Assert.Single(box.Events); Assert.Equal(0, source.Writes);
    }
    [Fact(Timeout = 30000)]
    public async Task SeparateDesktopHistoryQuestionCannotDisplaceAnIndependentCompletion()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox(); var monitor = new Monitor(source);
        await using var observer = new PushObserver(source, box, () => monitor, clock);
        await observer.TickAsync(); // Establish the question baseline used for input Push.
        monitor.Emit(State("one", true));
        var entered = Signal(); var release = Signal();
        source.QuestionRead = async () =>
        {
            entered.TrySetResult();
            await release.Task;
            return new(1, "chat", [new("late", "one", "Synthetic question", ["Yes"], null)], false, false, null, "questions", 1)
                { FromSeparateDesktopHistory = true };
        };

        var poll = observer.TickAsync();
        try
        {
            await entered.Task.WaitAsync(ct);
            monitor.Emit(State("one", false));
            clock.Now += TimeSpan.FromSeconds(6);
        }
        finally { release.TrySetResult(); }

        await poll;
        Assert.Equal(PushProtocol.Digest("completed:chat:one"), Assert.Single(box.Events).EventId);
        Assert.Equal(0, source.Writes);
    }

    [Fact]
    public async Task VerifiedSeparateDesktopQuestionIsNotifiedOnceWithoutMutatingTheOwner()
    {
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox(); var monitor = new Monitor(source);
        source.QuestionRead = () => Task.FromResult(DesktopQuestion());
        await using var observer = new PushObserver(source, box, () => monitor, clock);

        await observer.TickAsync();
        await observer.TickAsync();

        var notice = Assert.Single(box.Events);
        Assert.Equal("input", notice.Kind);
        Assert.Equal("chat", notice.ThreadId);
        Assert.Equal(PushProtocol.Digest("question:chat:question"), notice.EventId);
        Assert.Equal(0, source.Writes);
    }

    private sealed class InputRelay : IPushRelayClient
    {
        internal readonly List<string> Sent = [];
        public Task<JsonElement> CallAsync(JsonObject envelope, CancellationToken ct)
        {
            if (envelope["action"]!.GetValue<string>() == "send") Sent.Add(envelope["payload"]!["eventId"]!.GetValue<string>());
            return Task.FromResult(JsonSerializer.SerializeToElement(new { active = true, delivery = "accepted" }));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResolvedQuestionIsRetiredWhileItsChatIsIdle(bool native)
    {
        var clock = new TestClock(); var source = new Source(clock); var relay = new InputRelay();
        await using var bridge = new PushBridge(new MemoryDocuments(), "https://synthetic-relay.invalid", () => "server", _ => true, relay, clock);
        await bridge.InitializeAsync(Ct);
        var registered = await bridge.RegisterAsync("phone", new string('a', 100), PushProtocol.Encode(new byte[32]), ct: Ct);
        await bridge.ConfirmAsync("phone", registered.BindingId, new string('a', 43), ct: Ct);
        var awaiting = native ? NativeQuestion() : DesktopQuestion();
        var eventId = native ? PushProtocol.Digest("stable pending input") : PushProtocol.Digest("question:chat:question");
        source.NativeQuestionEventId = _ => eventId;
        var page = awaiting;
        source.QuestionRead = () => Task.FromResult(page with { ObservedAt = clock.Now.ToUnixTimeMilliseconds() });
        await using var observer = new PushObserver(source, bridge, () => new Monitor(source), clock);
        await observer.TickAsync(); Assert.Equal(new[] { eventId }, relay.Sent);

        source.Thread = source.Thread with { Phase = "idle" };
        clock.Now += TimeSpan.FromSeconds(5);
        page = awaiting with { Truncated = true, Questions = [] };
        await observer.TickAsync(); Assert.Equal(new[] { eventId }, relay.Sent);
        page = awaiting with { PendingNativeTurnId = "turn", Questions = [] };
        clock.Now += TimeSpan.FromSeconds(5);
        await observer.TickAsync(); Assert.Equal(new[] { eventId }, relay.Sent);

        // A complete read proves the exact input has disappeared (native) or
        // has an answer in Desktop history. Even an idle chat is reconciled.
        page = awaiting with { Questions = native ? [] : [awaiting.Questions.Single() with { Answer = "Yes" }] };
        clock.Now += TimeSpan.FromSeconds(5);
        await observer.TickAsync(); Assert.Equal(new[] { eventId, PushProtocol.Digest("dismiss:" + eventId) }, relay.Sent);
        await observer.TickAsync(); Assert.Equal(2, relay.Sent.Count);
        Assert.Equal(0, source.Writes);
    }

    [Fact]
    public async Task ANewTurnRetiresOnlyThePreviouslyDeliveredCompletion()
    {
        var clock = new TestClock(); var source = new Source(clock); var relay = new InputRelay(); var monitor = new Monitor(source);
        await using var bridge = new PushBridge(new MemoryDocuments(), "https://synthetic-relay.invalid", () => "server", _ => true, relay, clock);
        await bridge.InitializeAsync(Ct);
        var registered = await bridge.RegisterAsync("phone", new string('a', 100), PushProtocol.Encode(new byte[32]), ct: Ct);
        await bridge.ConfirmAsync("phone", registered.BindingId, new string('a', 43), ct: Ct);
        var old = PushProtocol.Digest("completed:chat:one");
        var observer = new PushObserver(source, bridge, () => monitor, clock);
        await observer.TickAsync(); monitor.Emit(State("one", true)); monitor.Emit(State("one", false));
        clock.Now += TimeSpan.FromSeconds(6); await observer.TickAsync(); Assert.Equal(new[] { old }, relay.Sent);
        clock.Now += TimeSpan.FromSeconds(1); monitor.Emit(State("two", true));
        // Wait for retirement admission before closing its source authority.
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (relay.Sent.Count < 2 && !deadline.IsCancellationRequested)
        {
            await observer.TickAsync();
            await Task.Delay(10, Ct);
        }
        await observer.DisposeAsync();
        Assert.Equal(new[] { old, PushProtocol.Digest("dismiss:" + old) }, relay.Sent);
    }

    [Theory(Timeout = 15000)]
    [InlineData(9, false)]
    [InlineData(24, false)]
    [InlineData(24, true)]
    public async Task ActiveQuestionDiscoveryRotatesWithoutDismissingAnOlderPendingAlert(int count, bool reorder)
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new TestClock(); var source = new Source(clock); var relay = new InputRelay();
        await using var bridge = new PushBridge(new MemoryDocuments(), "https://synthetic-relay.invalid", () => "server", _ => true, relay, clock);
        await bridge.InitializeAsync(ct);
        var registered = await bridge.RegisterAsync("phone", new string('a', 100), PushProtocol.Encode(new byte[32]), ct: ct);
        await bridge.ConfirmAsync("phone", registered.BindingId, new string('a', 43), ct: ct);
        var rows = Enumerable.Range(0, count).Select(i => source.Thread with { Id = $"active-{i}", UpdatedAt = count - i }).ToArray();
        rows[^1] = rows[^1] with { Phase = "waiting" };
        var monitor = new Monitor(source) { ObservedThreads = rows };
        var form = NativeQuestion(rows[^1].Id);
        var eventId = PushProtocol.Digest("older pending input");
        source.NativeQuestionEventId = _ => eventId;
        source.FreshPushQuestionRead = () => Task.FromResult(form with { ObservedAt = clock.Now.ToUnixTimeMilliseconds() });
        var reads = new List<string>();
        source.QuestionReadForThread = id =>
        {
            reads.Add(id);
            return Task.FromResult(id == form.ThreadId ? form :
                new QuestionPage(1, id, [], false, true, null, "empty", clock.Now.ToUnixTimeMilliseconds()));
        };
        await using var observer = new PushObserver(source, bridge, () => monitor, clock);
        var rounds = (count + 7) / 8;
        for (var round = 0; round < rounds * 2; round++)
        {
            await observer.TickAsync();
            Assert.Equal(8 * (round + 1), reads.Count);
            Assert.Equal(8, reads.TakeLast(8).Distinct().Count());
            if (round == 0) Assert.Empty(relay.Sent);
            if (round == rounds - 1) Assert.Equal(count, reads.Distinct().Count());
            // A re-sort must not move an unobserved request behind the next batch.
            if (reorder && round == 0) monitor.ObservedThreads = rows.Reverse().ToArray();
            clock.Now += TimeSpan.FromSeconds(5);
        }
        Assert.Equal(new[] { eventId }, relay.Sent);
        form = form with { Questions = [] };
        await observer.TickAsync();
        Assert.Equal(new[] { eventId, PushProtocol.Digest("dismiss:" + eventId) }, relay.Sent);
        Assert.Equal(0, source.Writes);
    }

    [Fact]
    public async Task QuestionDiscoveryResetsItsOrderAfterSourceChange()
    {
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox();
        var rows = Enumerable.Range(0, 9).Select(i => source.Thread with { Id = $"active-{i}" }).ToArray();
        var reads = new List<string>();
        source.QuestionReadForThread = id =>
        {
            reads.Add(id);
            return Task.FromResult(new QuestionPage(1, id, [], false, true, null, "empty", 1));
        };
        await using var observer = new PushObserver(source, box, () => new Monitor(source) { ObservedThreads = rows }, clock);
        await observer.TickAsync();
        Assert.Equal(rows.Take(8).Select(row => row.Id), reads);
        reads.Clear();
        source.Epoch = "replacement";
        await observer.TickAsync();
        Assert.Equal(rows.Take(8).Select(row => row.Id), reads);
        Assert.Empty(box.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeBlockingQuestionFirstObservationUsesDurableDedupeAndExactQuietRegistration(bool quiet)
    {
        const string threadId = "00000000-0000-4000-8000-000000000001";
        var clock = new TestClock(); var source = new Source(clock);
        source.Thread = source.Thread with { Id = threadId, Phase = "waiting" };
        var form = NativeQuestion(threadId);
        source.QuestionRead = () => Task.FromResult(form);
        var eventId = PushProtocol.Digest("stable native call identity");
        source.NativeQuestionEventId = _ => eventId;
        var documents = new MemoryDocuments(); var chats = new DiagnosticChats(documents); var relay = new InputRelay();
        PushBridge NewBridge(DiagnosticChats registry) => new(documents, "https://synthetic-relay.invalid", () => "server",
            _ => true, relay, clock, diagnosticChats: registry);
        var expected = quiet ? Array.Empty<string>() : new[] { eventId };

        await using (var box = NewBridge(chats))
        {
            await box.InitializeAsync(Ct);
            var binding = await box.RegisterAsync("phone", new string('a', 100), PushProtocol.Encode(new byte[32]), ct: Ct);
            await box.ConfirmAsync("phone", binding.BindingId, new string('a', 43), ct: Ct);
            if (quiet) await chats.RegisterAsync(threadId, "10000000-0000-4000-8000-000000000001", "TEST 2026-11-27 — native input — 10000000", Ct);
            await using var observer = new PushObserver(source, box, () => new Monitor(source), clock);
            await observer.TickAsync();
            Assert.Equal(expected, relay.Sent);
            await observer.TickAsync();
        }

        form = NativeQuestion(threadId, id: "native-user-input:replayed-from-new-connection");
        await using var reopened = NewBridge(new DiagnosticChats(documents));
        await reopened.InitializeAsync(Ct);
        Assert.True(reopened.HasTargets());
        await using var restarted = new PushObserver(source, reopened, () => new Monitor(source), clock);
        await restarted.TickAsync();
        Assert.Equal(expected, relay.Sent);
        Assert.Equal(0, source.Writes);
    }

    [Theory]
    [InlineData("resolved")]
    [InlineData("different-request")]
    [InlineData("source-changed")]
    public async Task NativeBlockingQuestionMustStillBeExactAtDurableOutboxAdmission(string race)
    {
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox();
        source.QuestionRead = () => Task.FromResult(NativeQuestion());
        var original = PushProtocol.Digest("first native call identity");
        string? current = original;
        source.NativeQuestionEventId = _ => current;
        var attempts = 0;
        box.BeforeEnqueue = () =>
        {
            attempts++;
            if (race == "source-changed") source.Epoch = "new-account";
            else current = race == "resolved" ? null : PushProtocol.Digest("different native call identity");
            return Task.CompletedTask;
        };
        await using var observer = new PushObserver(source, box, () => new Monitor(source), clock);
        await observer.TickAsync();
        Assert.Equal(1, attempts);
        Assert.Empty(box.Events);

        source.Epoch = "source";
        current = original;
        box.BeforeEnqueue = null;
        await observer.TickAsync();
        var notice = Assert.Single(box.Events);
        Assert.Equal("input", notice.Kind);
        Assert.Equal("chat", notice.ThreadId);
        Assert.Equal(original, notice.EventId);
    }

    [Theory]
    [InlineData("uncorrelated")]
    [InlineData("different-turn")]
    [InlineData("truncated")]
    [InlineData("hint-only")]
    public async Task NativeBlockingQuestionWithoutAFreshExactProofIsNeverNominated(string state)
    {
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox();
        source.Thread = source.Thread with { Phase = "waiting" };
        source.QuestionRead = () => Task.FromResult(state == "hint-only"
            ? NativeQuestion() with { Questions = [], PendingNativeTurnId = "turn" }
            : NativeQuestion());
        source.FreshPushQuestionRead = () => Task.FromResult(state switch
        {
            "different-turn" => NativeQuestion(turn: "next-turn"),
            "truncated" => NativeQuestion() with { Truncated = true },
            "hint-only" => throw new InvalidOperationException("The waiting hint did not identify a native request."),
            _ => NativeQuestion()
        });
        source.NativeQuestionEventId = _ => state == "uncorrelated" ? null : PushProtocol.Digest("stable native call identity");
        box.BeforeEnqueue = () => throw new InvalidOperationException("Unverified native request reached the outbox.");
        var failures = 0;
        await using var observer = new PushObserver(source, box, () => new Monitor(source), clock, () => failures++);
        await observer.TickAsync();
        Assert.Empty(box.Events);
        Assert.Equal(0, failures);
    }

    [Fact]
    public async Task NativeBlockingQuestionsDoNotSuppressAsyncQuestionsOnAMixedPage()
    {
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox();
        source.QuestionIds = ["existing-async"];
        await using var observer = new PushObserver(source, box, () => new Monitor(source), clock);
        await observer.TickAsync();
        Assert.Empty(box.Events);

        var native = NativeQuestion();
        var existing = new PendingQuestion("existing-async", "turn", "Synthetic earlier async question", ["Yes"], null);
        var newest = existing with { Id = "new-async" };
        source.QuestionRead = () => Task.FromResult(native with { Questions = [.. native.Questions, existing, newest] });
        var eventId = PushProtocol.Digest("stable native call identity");
        source.NativeQuestionEventId = _ => eventId;
        await observer.TickAsync();
        await observer.TickAsync();
        Assert.Equal(new[] { eventId, PushProtocol.Digest("question:chat:new-async") }, box.Events.Select(value => value.EventId));
    }

    [Theory]
    [InlineData("answered")]
    [InlineData("truncated")]
    [InlineData("turn-changed")]
    [InlineData("unavailable")]
    public async Task SeparateDesktopQuestionMustHaveASeparateFreshProofBeforeAdmission(string change)
    {
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox(); var monitor = new Monitor(source);
        source.QuestionRead = () => Task.FromResult(DesktopQuestion());
        source.FreshPushQuestionRead = () => change switch
        {
            "answered" => Task.FromResult(DesktopQuestion(answer: "Yes")),
            "truncated" => Task.FromResult(DesktopQuestion(truncated: true)),
            "turn-changed" => Task.FromResult(DesktopQuestion(turn: "another-turn")),
            _ => Task.FromException<QuestionPage>(new ApiFault(409, "desktop_incompatible", "Desktop changed.", true) { RequiredAction = "adapt_pc_server" })
        };
        var enqueueAttempts = 0;
        box.BeforeEnqueue = () => { enqueueAttempts++; return Task.CompletedTask; };
        await using var observer = new PushObserver(source, box, () => monitor, clock);

        await observer.TickAsync();
        Assert.Empty(box.Events);
        Assert.Equal(0, enqueueAttempts);

        source.FreshPushQuestionRead = null;
        box.BeforeEnqueue = null;
        await observer.TickAsync();
        Assert.Single(box.Events);
    }

    [Fact]
    public async Task DesktopQuestionProofCannotCrossAnAccountChangeAtAdmission()
    {
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox(); var monitor = new Monitor(source);
        source.QuestionRead = () => Task.FromResult(DesktopQuestion());
        box.BeforeEnqueue = () => { source.Epoch = "other-account"; return Task.CompletedTask; };
        await using var observer = new PushObserver(source, box, () => monitor, clock);

        await observer.TickAsync();
        Assert.Empty(box.Events);
    }

    [Fact(Timeout = 15000)]
    public async Task DesktopQuestionProofDoesNotHoldUpAnIndependentCompletion()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox(); var monitor = new Monitor(source);
        await using var observer = new PushObserver(source, box, () => monitor, clock);
        await observer.TickAsync();
        source.QuestionReadForThread = id => Task.FromResult(id == "other" ? DesktopQuestion() with { ThreadId = id } : DesktopQuestion(answer: "Yes"));
        monitor.AdditionalThread = source.Thread with { Id = "other" };
        var entered = Signal();
        var release = new TaskCompletionSource<QuestionPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        source.FreshPushQuestionRead = () => { entered.TrySetResult(); return release.Task; };
        var enqueueAttempts = 0;
        box.BeforeEnqueue = () => { enqueueAttempts++; return Task.CompletedTask; };

        var poll = observer.TickAsync();
        try
        {
            await entered.Task.WaitAsync(ct);
            Assert.Equal(0, enqueueAttempts);
            monitor.Emit(State("one", true));
            monitor.Emit(State("one", false));
            clock.Now += TimeSpan.FromSeconds(6);
            await observer.TickAsync();
            Assert.Equal("completed", Assert.Single(box.Events).Kind);
        }
        finally { release.TrySetResult(DesktopQuestion(answer: "Yes") with { ThreadId = "other" }); await poll; }
    }

    private sealed class SeparateQuestionOwner : INativeReadOwner
    {
        public Task<DesktopOwnerObservation?> OwnerAsync(string id, NativeReadScope scope, JsonElement? metadata, CancellationToken ct) =>
            Task.FromResult<DesktopOwnerObservation?>(null);
        public Task<DesktopPendingObservation> PendingAsync(string id, CancellationToken ct) => throw new InvalidOperationException();
        public Task<string?> ExternalPhaseAsync(string id, NativeReadScope scope, JsonElement thread, string? turnId, CancellationToken ct) =>
            Task.FromResult<string?>(turnId is null or "turn" ? "running" : null);
    }

    [Fact(Timeout = 15000)]
    public async Task NativeQuestionPushProofDoesNotReuseAnInFlightDisplayWindow()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        native.Thread = JsonSerializer.SerializeToElement(new { id = "fixture", status = new { type = "notLoaded" } });
        var held = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var question = new PendingQuestion("[\"request_user_input_async\",\"call_q\",0]", "turn", "Synthetic question", ["Yes"], null);
        var form = new { turnId = "turn", item = new { id = "call_q", type = "agentMessage", delivery = "async", questions = new[] { new { title = question.Question, options = question.Options } } } };
        var answer = new { turnId = "turn", item = new { id = "answer", type = "userMessage", content = new[] { new { type = "text", text = QuestionAnswerRules.Text(question, "Yes") } } } };
        var reads = 0;
        native.ExtraSend = (stream, request) =>
        {
            switch (request.GetProperty("method").GetString())
            {
                case "thread/turns/list":
                    stream.Reply(request, new { data = new[] { new { id = "turn", status = "inProgress" } } });
                    break;
                case "thread/items/list":
                    if (Interlocked.Increment(ref reads) == 1) held.TrySetResult(request);
                    else stream.Reply(request, new { data = new object[] { answer, form }, nextCursor = (string?)null });
                    break;
            }
        };
        var questions = new NativeQuestions(native.Context, native.Observations, native.Clock, new SeparateQuestionOwner());
        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, questions: questions);
        var epoch = await source.IdentityAsync(ct);
        var display = source.QuestionsAsync("fixture", epoch, ct);
        var first = await held.Task.WaitAsync(ct);
        try
        {
            var proof = await source.ReadFreshPushQuestionsAsync("fixture", epoch, ct);
            Assert.True(proof.Page.FromSeparateDesktopHistory);
            Assert.Equal("Yes", Assert.Single(proof.Page.Questions).Answer);
            Assert.False(display.IsCompleted);
        }
        finally { native.Stream.Reply(first, new { data = new[] { form }, nextCursor = (string?)null }); }
        Assert.Null(Assert.Single((await display).Questions).Answer);
    }

    private static QuestionPage DesktopQuestion(string turn = "turn", bool truncated = false, string? answer = null) =>
        new(1, "chat", [new("question", turn, "Synthetic async question", ["Yes"], answer)], truncated, false, null, "questions", 1)
        { FromSeparateDesktopHistory = true };

    private static QuestionPage NativeQuestion(string threadId = "chat", string id = "native-user-input:question", string turn = "turn") =>
        new(1, threadId, [new(id, turn, "Synthetic native question", ["Yes"], null)], false, true, null, "questions", 1);

    [Theory]
    [InlineData("mcp-confirmation:native:synthetic")]
    [InlineData("native-file-permission:synthetic")]
    [InlineData("native-command-approval:synthetic")]
    public async Task ConsentIsExcludedFromOrdinaryInputNotifications(string id)
    {
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox(); var monitor = new Monitor(source);
        await using var observer = new PushObserver(source, box, () => monitor, clock);
        await observer.TickAsync();

        source.QuestionIds = [id, "ordinary"];
        await observer.TickAsync();

        Assert.Equal(PushProtocol.Digest("question:chat:ordinary"), Assert.Single(box.Events).EventId);
        Assert.Equal(0, source.Writes);
    }

    [Fact]
    public async Task SeparateDesktopTerminalQuestionPageCannotSeedALiveInputBaseline()
    {
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox(); var monitor = new Monitor(source);
        source.QuestionRead = () => Task.FromResult(new QuestionPage(1, "chat", [], false, false, null, "terminal", 1)
            { FromSeparateDesktopHistory = true });
        await using var observer = new PushObserver(source, box, () => monitor, clock);
        await observer.TickAsync();

        source.QuestionRead = null;
        source.QuestionIds = ["existing"];
        await observer.TickAsync();
        Assert.Empty(box.Events);

        source.QuestionIds = ["existing", "new"];
        await observer.TickAsync();
        Assert.Equal(PushProtocol.Digest("question:chat:new"), Assert.Single(box.Events).EventId);
    }

    [Fact]
    public Task OversizedQuestionSnapshotCannotStarveAnotherChat() => QuestionFailureLeavesOtherChatsObservable("source_budget_exceeded", 502);

    [Theory]
    [InlineData("question_source_invalid", 502)]
    [InlineData("session_state_changed", 409)]
    [InlineData("transport", 0)]
    public Task FaultyQuestionSnapshotCannotStarveAnotherChat(string failureCode, int status) => QuestionFailureLeavesOtherChatsObservable(failureCode, status);

    private static async Task QuestionFailureLeavesOtherChatsObservable(string failureCode, int status)
    {
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox();
        var monitor = new Monitor(source) { AdditionalThread = source.Thread with { Id = "unavailable-question" } };
        var diagnostics = new PushDiagnostics(clock);
        source.QuestionReadForThread = id => id == "unavailable-question"
            ? Task.FromException<QuestionPage>(status == 0 ? new IOException("Synthetic question source outage.") : new ApiFault(status, failureCode, "Synthetic question page unavailable."))
            : Task.FromResult(new QuestionPage(1, id, source.QuestionIds.Select(key => new PendingQuestion(key, "turn", "Synthetic question", [], null)).ToArray(),
                false, true, null, "questions", 1));
        await using var observer = new PushObserver(source, box, () => monitor, clock, diagnostics: diagnostics);

        await observer.TickAsync();
        Assert.Empty(box.Events);
        source.QuestionIds = ["normal-question"];
        await observer.TickAsync();

        Assert.Equal(PushProtocol.Digest("question:chat:normal-question"), Assert.Single(box.Events).EventId);
        Assert.Equal(2, diagnostics.Snapshot().Counters.GetValueOrDefault("observation.questionReadFailure"));
        Assert.Equal(0, source.Writes);
    }

    [Fact]
    public async Task FailedQuestionReadRechecksSourceBeforeReadingAnotherChat()
    {
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox();
        var monitor = new Monitor(source) { AdditionalThread = source.Thread with { Id = "changing-source" } };
        var reads = new List<string>();
        source.QuestionReadForThread = id =>
        {
            reads.Add(id);
            source.Epoch = "replacement";
            return Task.FromException<QuestionPage>(new IOException("Synthetic source transition."));
        };
        await using var observer = new PushObserver(source, box, () => monitor, clock);

        await observer.TickAsync();

        Assert.Equal("changing-source", Assert.Single(reads));
        Assert.Empty(box.Events);
        Assert.Equal(0, source.Writes);
    }

    [Theory]
    [InlineData("identity", "observation.identityFailure")]
    [InlineData("subscription", "observation.subscriptionFailure")]
    [InlineData("catalog", "observation.catalogFailure")]
    [InlineData("refresh", "observation.refreshFailure")]
    [InlineData("questions", "observation.questionReadFailure")]
    public async Task ObservationFailuresExposeTheirClosedPhaseWithoutPrivateDetails(string phase, string counter)
    {
        var clock = new TestClock(); var source = new Source(clock) { Thread = new("PRIVATE_THREAD", "PRIVATE_TITLE", 1, "running", false, null) };
        var box = new Outbox(); var monitor = new Monitor(source); var diagnostics = new PushDiagnostics(clock); var failures = 0;
        static IOException Failure() => new("PRIVATE_FAILURE_MESSAGE");
        if (phase == "identity") source.Identity = _ => Task.FromException<string>(Failure());
        if (phase == "subscription") monitor.Connecting = () => Task.FromException(Failure());
        if (phase == "catalog") source.CatalogRead = () => Task.FromException<ThreadPage>(Failure());
        if (phase == "refresh") monitor.RefreshRead = () => throw Failure();
        if (phase == "questions") source.QuestionRead = () => Task.FromException<QuestionPage>(Failure());
        await using var observer = new PushObserver(source, box, () => monitor, clock, () => failures++, diagnostics: diagnostics);
        await observer.TickAsync();
        Assert.Equal(1, failures); Assert.Equal(1, diagnostics.Snapshot().Counters.GetValueOrDefault(counter));
        Assert.DoesNotContain("PRIVATE_", JsonSerializer.Serialize(diagnostics.Snapshot(), ApiJson.Wire), StringComparison.Ordinal);
        Assert.Empty(box.Events); Assert.Equal(0, source.Writes);
    }
    [Fact]
    public async Task SameCompletionIdlePatchAtDurableAdmissionRetainsItsObservedTransition()
    {
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox(); var monitor = new Monitor(source);
        var diagnostics = new PushDiagnostics(clock);
        await using var observer = new PushObserver(source, box, () => monitor, clock, diagnostics: diagnostics);
        await observer.TickAsync(); monitor.Emit(State("one", true)); monitor.Emit(State("one", false));
        box.BeforeEnqueue = () => { monitor.Emit(State("one", false)); return Task.CompletedTask; };
        clock.Now = clock.Now.AddSeconds(6); await observer.TickAsync();
        Assert.Equal(PushProtocol.Digest("completed:chat:one"), Assert.Single(box.Events).EventId);
        await observer.TickAsync(); Assert.Single(box.Events); Assert.Equal(0, source.Writes);
        Assert.Equal(1, diagnostics.Snapshot().Counters["observation.candidateRefreshed"]);
    }
    [Theory]
    [InlineData("persistence")]
    [InlineData("second-proof")]
    [InlineData("permanent-proof")]
    [InlineData("expired")]
    [InlineData("new-work")]
    public async Task CompletionRetriesTransientAdmissionWithoutReplayingExpiredOrReplacedWork(string failure)
    {
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox(); var monitor = new Monitor(source);
        var diagnostics = new PushDiagnostics(clock);
        var attempts = 0;
        if (failure is "second-proof" or "permanent-proof")
            monitor.Verification = count => count != 2 && (failure != "permanent-proof" || count == 1);
        else box.BeforeEnqueue = () => ++attempts == 1 ? Task.FromException(new IOException("Synthetic durable outbox outage.")) : Task.CompletedTask;
        await using var observer = new PushObserver(source, box, () => monitor, clock, diagnostics: diagnostics);
        await observer.TickAsync(); monitor.Emit(State("one", true)); monitor.Emit(State("one", false));
        clock.Now = clock.Now.AddSeconds(6); await observer.TickAsync(); Assert.Empty(box.Events);
        if (failure == "new-work") monitor.Emit(State("two", true));
        clock.Now = clock.Now.AddSeconds(failure == "expired" ? 25 : 5); await observer.TickAsync();
        if (failure is "persistence" or "second-proof")
        {
            var value = Assert.Single(box.Events); Assert.Equal(PushProtocol.Digest("completed:chat:one"), value.EventId);
            await observer.TickAsync(); Assert.Single(box.Events);
        }
        else Assert.Empty(box.Events);
        Assert.Equal(0, source.Writes);
        var counters = diagnostics.Snapshot().Counters;
        Assert.True(counters[failure is "second-proof" or "permanent-proof" ? "admission.proofRefused" : "admission.admissionFailure"] >= 1);
        if (failure == "expired") Assert.Equal(1, counters["admission.expired"]);
        if (failure == "new-work") Assert.Equal(1, counters["admission.authorityChanged"]);
    }
    [Fact]
    public async Task PushObserverShutdownJoinsHeldQuestionReadsAndInputPersistenceAndRefusesLateCallbacks()
    {
        var clock = new TestClock(); var source = new Source(clock); var box = new Outbox(); var monitor = new Monitor(source);
        var observer = new PushObserver(source, box, () => monitor, clock); await observer.TickAsync();
        var entered = Signal(); var release = Signal(); source.QuestionRead = async () => { entered.TrySetResult(); await release.Task; return new(1, "chat", [], false, true, null, "questions", 1); };
        var reading = observer.TickAsync(); await entered.Task.WaitAsync(Ct); var drain = observer.DisposeAsync().AsTask(); Assert.False(drain.IsCompleted); release.TrySetResult(); await reading; await drain;
        monitor.Emit(State("one", true, true)); await observer.TickAsync(); Assert.Empty(box.Events);
        var secondSource = new Source(clock); var secondMonitor = new Monitor(secondSource); var waiting = Signal(); var done = Signal(); var secondBox = new Outbox { BeforeEnqueue = async () => { waiting.TrySetResult(); await done.Task; } };
        var second = new PushObserver(secondSource, secondBox, () => secondMonitor, clock); await second.TickAsync(); secondMonitor.Emit(State("two", true)); secondMonitor.Emit(State("two", true, true));
        await waiting.Task.WaitAsync(Ct); var joining = second.DisposeAsync().AsTask(); Assert.False(joining.IsCompleted); done.TrySetResult(); await joining; Assert.Empty(secondBox.Events);
    }
    [Theory]
    [InlineData("owner-aba")]
    [InlineData("account")]
    [InlineData("reconnect")]
    public async Task NativePushSubscriptionSurvivesForegroundUnwatchAndRejectsOldInputAfterOwnerOrSourceChanges(string change)
    {
        await using var desktop = await DesktopPeerFixture.CreateAsync(); await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop.Subscriptions));
        var clock = new TestClock(); var source = new Source(clock) { Thread = new("fixture", "Synthetic project", 1, "running", false, null), Identity = token => native.Source.IdentityAsync(token) }; var box = new Outbox();
        DesktopPushSubscriptions? following = null; var changes = Channel.CreateUnbounded<PushObservation>();
        await using var observer = new PushObserver(source, box, () =>
        { following = new(native.Context, () => new DesktopIpcClient(desktop.Factory, desktop.Clock), desktop.Clock); following.Changed += value => changes.Writer.TryWrite(value); return following; }, clock);
        await observer.TickAsync(); var baseline = await changes.Reader.ReadAsync(Ct); Assert.NotNull(baseline.Current); var stream = desktop.Factory.Connections.Last();
        var epoch = await native.Source.IdentityAsync(Ct); var scope = native.Context.Capture(epoch); native.Observations.Track(source.Thread, scope.Version); await desktop.Changes.Reader.ReadAsync(Ct);
        native.Observations.Unwatch(source.Thread.Id, scope.Version);
        var entered = Signal(); var release = Signal(); box.BeforeEnqueue = async () => { entered.TrySetResult(); await release.Task; };
        var input = desktop.Snapshot(); input["requests"] = new JsonArray(new JsonObject { ["id"] = "input", ["method"] = "request_user_input" });
        input["turns"]![0]!["items"] = new JsonArray(new JsonObject { ["text"] = "PRIVATE_TRANSCRIPT_MUST_NOT_BE_RETAINED" });
        desktop.SetSnapshot(input, 2); desktop.EmitSnapshot("fixture", stream); var observed = await changes.Reader.ReadAsync(Ct); await entered.Task.WaitAsync(Ct);
        Assert.DoesNotContain("PRIVATE_TRANSCRIPT", System.Text.Encoding.UTF8.GetString(NativeJson.Serialize(observed.Current!))); Assert.True(observed.IsCurrentSource);
        if (change == "owner-aba")
        {
            desktop.HoldDiscovery = _ => true; desktop.Owner = "temporary-owner"; desktop.EmitSnapshot("fixture", stream);
            var discovery = await desktop.HeldDiscoveries.Reader.ReadAsync(Ct); desktop.Owner = "owner"; desktop.SetSnapshot(State("one", true), 3); desktop.ReleaseDiscovery(discovery);
            await changes.Reader.ReadAsync(Ct);
        }
        else
        {
            if (change == "account") native.AccountId = "workspace-two";
            else { var lost = Signal(); native.Rpc.Disconnected += () => lost.TrySetResult(); native.Stream.Disconnect(); await lost.Task.WaitAsync(Ct); native.Clock.Now += TimeSpan.FromSeconds(31); }
            var selectedEpoch = await native.Source.IdentityAsync(Ct); if (change == "reconnect") Assert.Equal(epoch, selectedEpoch); else Assert.NotEqual(epoch, selectedEpoch);
            desktop.SetSnapshot(State("one", true), 3); await observer.TickAsync(); var fresh = await changes.Reader.ReadAsync(Ct); Assert.True(fresh.IsCurrentSource);
        }
        try { Assert.False(observed.IsCurrentSource); }
        finally { release.TrySetResult(); }
        await observer.DisposeAsync(); Assert.Empty(box.Events); Assert.Equal(0, source.Writes);
        Assert.All(desktop.Factory.Connections.SelectMany(connection => connection.Methods), method => Assert.Contains(method, new[] { "initialize", "thread-owner-discovery", "thread-stream-following-changed" }));
    }
    [Theory]
    [InlineData("native")]
    [InlineData("pending")]
    [InlineData("paused")]
    [InlineData("recovery")]
    [InlineData("empty")]
    public async Task PushCompletionUsesProductionNativeAndDesktopHandoffQueueProjectionWithoutAnyWriter(string kind)
    {
        using var cases = await NativeQueueCommandTests.Cases(Ct);
        var row = cases.RootElement.EnumerateArray().First(item => item.GetProperty("route").GetString() == "desktop" && item.GetProperty("operation").GetString() == "enqueue" && item.GetProperty("config").GetProperty("name").GetString() == "active");
        await using var peer = new NativeQueueCommandPeer(row); var epoch = await peer.Start(Ct);
        if (kind is "pending" or "paused" or "recovery")
        {
            var pending = cases.RootElement.EnumerateArray().First(item => item.GetProperty("route").GetString() == "desktop" && item.GetProperty("config").GetProperty("name").GetString() == "pending-text-edit");
            foreach (var item in pending.GetProperty("initialPending").EnumerateArray()) peer.PendingRows.Add(LegacyJson.Own(item));
        }
        if (kind != "native") peer.NativeRows.Clear(); if (kind is "native" or "empty") peer.PendingRows.Clear();
        if (kind == "paused") peer.PendingRows[0]!["pausedReason"] = "Synthetic paused queue";
        if (kind == "recovery") peer.PendingRows[0]!["submission"]!["status"] = "outcome-unknown";
        var clock = new TestClock(); var source = new Source(clock) { Identity = token => peer.Native.Source.IdentityAsync(token), QueueRead = () => peer.Queues.ReadAsync("chat", epoch, CancellationToken.None) };
        var box = new Outbox(); var monitor = new Monitor(source); await using var observer = new PushObserver(source, box, () => monitor, clock);
        await observer.TickAsync(); monitor.Emit(State("one", true)); monitor.Emit(State("one", false)); clock.Now = clock.Now.AddSeconds(6); await observer.TickAsync();
        Assert.Equal(kind == "empty" ? 1 : 0, box.Events.Length); Assert.Empty(peer.Writes); Assert.Equal(0, source.Writes);
        Assert.Contains(peer.Native.Requests, request => request.GetProperty("method").GetString() == "thread/queue/list");
        Assert.DoesNotContain(peer.Native.Requests, request => request.GetProperty("method").GetString() is "thread/resume" or "turn/start" or "turn/steer");
    }
    [Fact]
    public async Task QueueLegacyEvidenceKeepsMissingNullMalformedAndArrayDistinctWithoutChangingOrdinaryWire()
    {
        var ordinary = new QueuePage(1, "chat", "codex", [], false, "queue", 1);
        using var baseline = JsonDocument.Parse(JsonSerializer.Serialize(ordinary, ApiJson.Wire)); Assert.False(baseline.RootElement.TryGetProperty("legacyItems", out _));
        foreach (var raw in new[] { "null", "{}", "[]", "[{\"state\":\"uncertain\"}]", "[{\"text\":\"clipped\\ud800\",\"\\udfff\":\"value\"}]" })
        {
            using var value = JsonDocument.Parse(raw); var page = ordinary with { LegacyItems = value.RootElement.Clone() };
            var encoded = JsonSerializer.Serialize(page, ApiJson.Wire); var decoded = JsonSerializer.Deserialize<QueuePage>(encoded, ApiJson.Wire)!;
            Assert.Equal(value.RootElement.ValueKind, decoded.LegacyItems.ValueKind); Assert.Equal(raw, decoded.LegacyItems.GetRawText());
        }
    }
    [Fact]
    public async Task HostedPushShutdownKeepsSourceAndStateLeaseUntilItsOwnedQuestionReadFinishes()
    {
        using var home = new TestDirectory(); var clock = new TestClock(); var source = new Source(clock); var documents = new PrivateDocuments(home.Root); var auth = new DeviceAuthorization(documents, clock);
        var relay = new PushBridge(documents, "https://synthetic-relay.invalid", () => auth.Identity.ServerId, id => auth.Devices().Any(device => device.Id == id), new AcceptingRelay(), clock);
        var settings = new ServerSettings { StateDirectory = home.Root, Port = 17900, Maintenance = true, PushRelay = "https://synthetic-relay.invalid" };
        var worker = new PushWorker(settings, source, relay, auth, new BackgroundFailures(), clock); var lifetime = new ServerLifetime(settings, documents, auth, source, push: relay, pushWorker: worker);
        await lifetime.StartAsync(Ct); var enrollment = await auth.EnrollmentAsync(Ct);
        var phone = await auth.PairAsync(new(enrollment.Secret, "Synthetic", Guid.NewGuid().ToString()), new(1, auth.Identity.ServerId, auth.Identity.AccountEpoch, new() { Push = true }), Ct);
        var status = await relay.RegisterAsync(phone.DeviceId, new string('a', 100), PushProtocol.Encode(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)), ct: Ct);
        await relay.ConfirmAsync(phone.DeviceId, status.BindingId, new string('a', 43), ct: Ct);
        var entered = Signal(); var release = Signal(); source.QuestionRead = async () => { entered.TrySetResult(); await release.Task; return new(1, "chat", [], false, true, null, "questions", 1); };
        await worker.StartAsync(Ct); await entered.Task.WaitAsync(Ct); var closing = lifetime.DisposeAsync().AsTask();
        try { Assert.False(closing.IsCompleted); Assert.False(source.Disposed); await Assert.ThrowsAsync<IOException>(() => StateLease.AcquireAsync(home.Root, 17901, Ct)); }
        finally { release.TrySetResult(); await closing; await worker.StopAsync(Ct); worker.Dispose(); }
        Assert.True(source.Disposed); Assert.Equal(0, source.Writes); Assert.False(File.Exists(Path.Combine(home.Root, "instance.lock"))); Assert.NotNull(await documents.ReadAsync("devices.json", 1048576, Ct));
    }
    private sealed class AcceptingRelay : IPushRelayClient
    { public Task<JsonElement> CallAsync(JsonObject envelope, CancellationToken ct) => Task.FromResult(JsonSerializer.SerializeToElement(new { active = true, delivery = "accepted" })); }
}
