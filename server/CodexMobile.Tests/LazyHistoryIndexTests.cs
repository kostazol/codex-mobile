using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.History;
using CodexMobile.Core.Persistence;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class LazyHistoryPeer : ICodexSource, ISourceSnapshotProvider, IHistorySource, ITimelineSource, ISourceObservations
{
    public string Epoch = "synthetic-source";
    public long Version;
    public ThreadSummary[] Observations = [];
    public ConcurrentQueue<string> Unwatched { get; } = new();
    public ThreadSummary[] Observed(SourceSnapshot snapshot) { snapshot.RequireCurrent(); return Observations; }
    public void Unwatch(string id, SourceSnapshot snapshot) { snapshot.RequireCurrent(); Unwatched.Enqueue(id); }
    public int IdentityReads;
    public Action<int>? OnIdentity;
    public Capabilities Capabilities => new() { Timeline = true };
    public SourceHealth Health => new("ready", null);
    public ConcurrentQueue<string> Calls { get; } = new();
    public Func<string, string?, CancellationToken, Task<HistoryPage>>? History;
    public Func<string, string, string?, CancellationToken, Task<TimelinePage>>? Events;
    public TimelineClock Clock { get; } = new();
    public static HistoryTurn Turn(string turn = "turn", string status = "completed") => new(turn, status, 1767225600000, [new("user", "user", "Request", false), new("final", "assistant", "Published", false)], false) { Activity = [], ActivityTruncated = false };
    public static HistoryPage Page(string id = "chat", HistoryTurn[]? turns = null) => new(1, id, turns ?? [Turn()], null, "source", 1767225600000, false);
    public static TimelinePage EventPage(string id = "chat", string turn = "turn", TimelineEvent[]? events = null, string? cursor = null) => new(1, id, turn, events ?? [new("user", "message") { Message = new("user", "user", "Request", false) }, new("command", "activity") { Activity = new("command", "tool", "Terminal", "Private tool detail", "completed", false) }, new("final", "message") { Message = new("final", "assistant", "Published", false) }], cursor, false, "source", 1767225600000);
    public Task<string> IdentityAsync(CancellationToken ct) { ct.ThrowIfCancellationRequested(); OnIdentity?.Invoke(Interlocked.Increment(ref IdentityReads)); return Task.FromResult(Epoch); }
    public SourceSnapshot CaptureSnapshot(string expected)
    {
        var version = Version; if (expected != Epoch) throw ApiFault.SourceChanged();
        return new(expected, version, () => { if (Epoch != expected || Version != version) throw ApiFault.SourceChanged(); });
    }
    public Task<HistoryPage> HistoryAsync(string id, string epoch, string? cursor, bool summaryOnly, CancellationToken ct)
    { Calls.Enqueue(JsonSerializer.Serialize(new { method = "history", id, cursor, summaryOnly }, ApiJson.Wire)); return History?.Invoke(id, cursor, ct) ?? Task.FromResult(Page(id)); }
    public Task<TimelinePage> EventsAsync(string id, string turn, string epoch, string? cursor, CancellationToken ct)
    { Calls.Enqueue(JsonSerializer.Serialize(new { method = "events", id, turnId = turn, cursor }, ApiJson.Wire)); return Events?.Invoke(id, turn, cursor, ct) ?? Task.FromResult(EventPage(id, turn)); }
    public int EventCalls => Calls.Count(value => value.Contains("\"events\"", StringComparison.Ordinal));
    public int HistoryCalls => Calls.Count - EventCalls;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    public LazyHistoryIndex CreateIndex() => new(this, this, this, Clock);
}

public sealed class LazyHistoryIndexTests
{
    [Fact(Timeout = 30000)]
    public async Task ScopedHistoryInvalidationFencesDetachedBuildsAndPreservesOtherCachedChats()
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer(); var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var reads = 0;
        peer.Events = async (id, turn, _, _) =>
        {
            var text = "Fresh";
            if (id == "chatA" && Interlocked.Increment(ref reads) == 1) { started.TrySetResult(); await release.Task; text = "Stale"; }
            return LazyHistoryPeer.EventPage(id, turn, [new("message", "message") { Message = new("message", "assistant", text, false) }]);
        };
        await using var index = peer.CreateIndex(); await index.OutlineAsync("chatB", "turn", peer.Epoch, null, ct);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct); var old = index.OutlineAsync("chatA", "turn", peer.Epoch, null, caller.Token); await started.Task.WaitAsync(ct); caller.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old);
        // Capture the admitted background handle: the canceled caller is not
        // evidence that its late worker finished or was prevented from publishing.
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic; var gate = typeof(LazyHistoryIndex).GetField("gate", flags)!.GetValue(index)!; Task owned;
        lock (gate) owned = ((HashSet<Task>)typeof(LazyHistoryIndex).GetField("builds", flags)!.GetValue(index)!).Single(task => !task.IsCompleted);
        index.Invalidate("chatA"); Assert.Equal("Fresh", (await index.OutlineAsync("chatA", "turn", peer.Epoch, null, ct)).Events.Single().Message!.Text);
        release.TrySetResult(); Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => owned)).Code); await index.OutlineAsync("chatB", "turn", peer.Epoch, null, ct);
        Assert.Equal("Fresh", (await index.OutlineAsync("chatA", "turn", peer.Epoch, null, ct)).Events.Single().Message!.Text); Assert.Equal(3, peer.EventCalls);
    }
    private static void Equal(string json, object value, string label)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 128 }); var expected = LegacyJson.Stringify(document.RootElement); var actual = LegacyJson.Stringify(JsonSerializer.SerializeToElement(value, ApiJson.Wire));
        Assert.True(expected == actual, label + ": expected " + expected[..Math.Min(expected.Length, 1000)] + "; actual " + actual[..Math.Min(actual.Length, 1000)]);
    }
    [Fact(Timeout = 60000)]
    public async Task LazyHistoryDesktopViewsCachingAndEnvelopeMatchActualLegacyIndexer()
    {
        var ct = TestContext.Current.CancellationToken; var directory = Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for actual legacy lazy index fixtures.");
        using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directory, "lazy-index-cases.json"), ct), new JsonDocumentOptions { MaxDepth = 128 }); Assert.Equal(15, fixture.RootElement.GetArrayLength()); var failures = new List<string>();
        foreach (var row in fixture.RootElement.EnumerateArray())
        {
            var peer = new LazyHistoryPeer(); var pages = row.GetProperty("pages"); peer.History = (_, cursor, _) => Task.FromResult(pages[cursor == "older" ? 1 : 0].Deserialize<HistoryPage>(ApiJson.Wire)!);
            peer.Events = (_, turn, cursor, _) => row.TryGetProperty("failEvents", out var fail) && fail.GetBoolean() ? Task.FromException<TimelinePage>(new ApiFault(502, "synthetic_source_failure", "Synthetic source failed.")) : Task.FromResult(CompleteHistoryExpectations.SourceEvents(row, turn, cursor));
            await using var index = peer.CreateIndex();
            try
            {
                foreach (var step in row.GetProperty("steps").EnumerateArray())
                {
                    peer.Epoch = step.GetProperty("epoch").GetString()!; peer.Clock.Elapsed = step.GetProperty("now").GetInt64() - 1767225600000; var start = peer.Calls.Count;
                    var op = step.GetProperty("op").GetString(); var cursor = step.TryGetProperty("cursor", out var cursorValue) ? cursorValue.GetString() : null; var turn = step.TryGetProperty("turnId", out var value) ? value.GetString()! : "turn";
                    async Task<object> Read() => op switch { "history" => await index.HistoryAsync("chat", peer.Epoch, cursor, ct), "outline" => await index.OutlineAsync("chat", turn, peer.Epoch, cursor, ct), _ => await index.GroupAsync("chat", turn, step.GetProperty("groupId").GetString()!, peer.Epoch, cursor, ct) };
                    if (step.TryGetProperty("error", out var expected)) { var error = await Assert.ThrowsAsync<ApiFault>(Read); Assert.Equal(expected.GetProperty("code").GetString(), error.Code); Assert.Equal(expected.GetProperty("status").GetInt32(), error.Status); }
                    else Equal(CompleteHistoryExpectations.ReadLazy(row, step), await Read(), op!);
                    var expectedCalls = step.GetProperty("calls").EnumerateArray().Select(LegacyJson.Stringify).Order(StringComparer.Ordinal).ToArray(); var calls = peer.Calls.Skip(start).Order(StringComparer.Ordinal).ToArray(); Assert.Equal(expectedCalls, calls);
                }
            }
            catch (Exception error) { failures.Add(row.GetProperty("name").GetString() + ": " + error.Message[..Math.Min(error.Message.Length, 2500)]); }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
    [Fact(Timeout = 30000)]
    public async Task LazyHistoryCancellationDoesNotCancelSharedBuilderAndDisclosuresOwnTheirMessages()
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer(); var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.Events = async (id, turn, _, token) => { started.TrySetResult(); await release.Task.WaitAsync(token); return LazyHistoryPeer.EventPage(id, turn); };
        await using var index = peer.CreateIndex(); using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var first = index.OutlineAsync("chat", "turn", peer.Epoch, null, canceled.Token); await started.Task.WaitAsync(ct); var second = index.OutlineAsync("chat", "turn", peer.Epoch, null, ct);
        canceled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first); release.TrySetResult(); var page = await second; Assert.Equal(1, peer.EventCalls);
        page.Events[0] = page.Events[0] with { Message = page.Events[0].Message! with { Text = "poisoned" } }; Assert.Equal("Request", (await index.OutlineAsync("chat", "turn", peer.Epoch, null, ct)).Events[0].Message!.Text); Assert.Equal(1, peer.EventCalls);
    }
    [Fact(Timeout = 30000)]
    public async Task SameAccountReconnectRejectsLatePagesAndInvalidatesCompletedMetadataAndEntries()
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer(); var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var first = true;
        peer.Events = async (id, turn, cursor, _) => { if (first) { first = false; held.TrySetResult(); await release.Task; return LazyHistoryPeer.EventPage(id, turn, cursor: "old-page"); } return LazyHistoryPeer.EventPage(id, turn, [new("new", "message") { Message = new("new", "assistant", "Fresh incarnation", false) }]); };
        await using var index = peer.CreateIndex(); var old = index.OutlineAsync("chat", "turn", peer.Epoch, null, ct); await held.Task.WaitAsync(ct); peer.Version++;
        var fresh = await index.OutlineAsync("chat", "turn", peer.Epoch, null, ct); Assert.Equal("Fresh incarnation", fresh.Events.Single().Message!.Text); Assert.Equal(2, peer.HistoryCalls);
        release.TrySetResult(); Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => old)).Code); Assert.Equal(2, peer.EventCalls);
        Assert.Equal("Fresh incarnation", (await index.OutlineAsync("chat", "turn", peer.Epoch, null, ct)).Events.Single().Message!.Text); Assert.Equal(2, peer.EventCalls);
        peer.Version++; await index.OutlineAsync("chat", "turn", peer.Epoch, null, ct); Assert.Equal(3, peer.HistoryCalls); Assert.Equal(3, peer.EventCalls);
    }
    [Fact(Timeout = 30000)]
    public async Task LazyHistoryBoundsAdmissionAndShutdownDrainsBackgroundBuilders()
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer(); var started = Channel.CreateUnbounded<string>(); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.Events = async (id, turn, _, _) => { started.Writer.TryWrite(id); await release.Task; return LazyHistoryPeer.EventPage(id, turn); }; var index = peer.CreateIndex();
        try
        {
            var reads = Enumerable.Range(0, 32).Select(number => index.OutlineAsync("chat" + number, "turn", peer.Epoch, null, ct)).ToArray(); await started.Reader.ReadAsync(ct); await started.Reader.ReadAsync(ct); Assert.Equal(2, peer.EventCalls);
            Assert.Equal("history_index_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => index.OutlineAsync("overflow", "turn", peer.Epoch, null, ct))).Code);
            var stop = index.DisposeAsync().AsTask(); var anotherStop = index.DisposeAsync().AsTask(); Assert.False(stop.IsCompleted); Assert.False(anotherStop.IsCompleted); release.TrySetResult();
            await Task.WhenAll(stop, anotherStop); foreach (var read in reads) Assert.NotNull(await Record.ExceptionAsync(() => read)); Assert.Equal(2, peer.EventCalls);
            Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => index.OutlineAsync("closed", "turn", peer.Epoch, null, ct))).Code);
        }
        finally { release.TrySetResult(); await index.DisposeAsync(); }
    }
    [Fact(Timeout = 30000)]
    public async Task TimedOutHistoryKeepsRetryDescriptorAndReusesItsBackgroundBuilder()
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer(); var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.Events = async (id, turn, _, token) => { started.TrySetResult(); await release.Task.WaitAsync(token); return LazyHistoryPeer.EventPage(id, turn); };
        await using var index = peer.CreateIndex(); var reading = index.HistoryAsync("chat", peer.Epoch, null, ct); await started.Task.WaitAsync(ct); var fallback = await reading;
        var descriptor = fallback.Turns.Single().Outline!.Events.Single(value => value.Kind == "group").Group!; Assert.Null(descriptor.Count); Assert.True(descriptor.Partial); Assert.Equal(1, peer.EventCalls); Assert.Equal(new[] { "user", "final" }, fallback.Turns[0].Messages.Select(value => value.Id));
        release.TrySetResult(); var retry = await index.OutlineAsync("chat", "turn", peer.Epoch, null, ct); Assert.False(retry.Truncated); Assert.NotNull(retry.Events.Single(value => value.Kind == "group").Group!.Count); Assert.Equal(1, peer.EventCalls);
    }
    [Fact(Timeout = 30000)]
    public async Task RawHistoryTailIsBoundedClonedCoalescedAndScopedToSourceIncarnation()
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer(); var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.History = async (id, _, token) => { started.TrySetResult(); await release.Task.WaitAsync(token); return LazyHistoryPeer.Page(id); };
        await using var index = peer.CreateIndex(); using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct); var one = index.TailAsync("chat", peer.Epoch, canceled.Token); await started.Task.WaitAsync(ct); var two = index.TailAsync("chat", peer.Epoch, ct);
        canceled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => one); release.TrySetResult(); var page = await two; Assert.Equal(1, peer.HistoryCalls); page.Turns[0].Messages[0] = page.Turns[0].Messages[0] with { Text = "poisoned" };
        Assert.Equal("Request", (await index.TailAsync("chat", peer.Epoch, ct)).Turns[0].Messages[0].Text); Assert.Equal(1, peer.HistoryCalls);
        peer.Clock.Elapsed = 2000; await index.TailAsync("chat", peer.Epoch, ct); Assert.Equal(2, peer.HistoryCalls); peer.Version++; await index.TailAsync("chat", peer.Epoch, ct); Assert.Equal(3, peer.HistoryCalls);
        for (var number = 0; number < 32; number++) await index.TailAsync("chat" + number, peer.Epoch, ct); await index.TailAsync("chat", peer.Epoch, ct); Assert.Equal(36, peer.HistoryCalls); Assert.Equal(0, peer.EventCalls);
    }
}
