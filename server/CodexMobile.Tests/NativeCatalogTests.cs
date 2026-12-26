using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Catalog;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Observation;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class CatalogObservations : IThreadObservations
{
    public (long Bytes, int ProjectionPeakBytes) Traffic => (0, 0);
    public ThreadSummary[] Rows { get; set; } = [];
    public ConcurrentQueue<ThreadSummary> Tracked { get; } = new();
    public Task ConnectAsync(CancellationToken ct) => Task.CompletedTask;
    public void Reset(long version) => Rows = [];
    public void Track(ThreadSummary row, long version) => Tracked.Enqueue(row);
    public void Unwatch(string id, long version) => Rows = Rows.Where(row => row.Id != id).ToArray();
    public ThreadSummary[] Observed() => Rows.Select(row => row with { }).ToArray();
    public Task<ContextMeasurement?> ContextAsync(ThreadSummary thread, long version, CancellationToken ct) => Task.FromResult<ContextMeasurement?>(null);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class CatalogState(string home) : IProjectStateReader
{
    public string ProfileHome => home;
    public JsonElement Saved { get; set; } = JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["local-projects"] = new { }, ["thread-project-assignments"] = new { } });
    public Task<JsonElement> ReadAsync(CancellationToken ct) => Task.FromResult(Saved.Clone());
}

internal sealed class CatalogPeer : IAsyncDisposable
{
    public CatalogObservations Observations { get; } = new();
    public NativeSourcePeer Native { get; }
    public NativeCatalog Catalog { get; }
    public NativeCodexSource Source { get; }
    public JsonElement[] Projects { get; set; } = [JsonSerializer.SerializeToElement(new { id = "p1", name = "Project Ω🙂" })];
    public JsonElement[] Threads { get; set; } = [];
    public string[] Loaded { get; set; } = [];
    public Func<string, JsonElement>? NativeQueueForId { get; set; }
    public JsonElement[]? Roots { get; set; }
    public bool ProjectLoop { get; set; }
    public bool MetadataLoop { get; set; }
    public bool HoldProjects { get; set; }
    public bool HoldMetadata { get; set; }
    public Channel<JsonElement> Held { get; } = Channel.CreateUnbounded<JsonElement>();
    public Func<string, string?>? CatalogCallerTurn { get; set; }
    public CatalogPeer(IProjectStateReader state, Func<NativeRpc, IThreadObservations>? observations = null, INativeReadOwner? desktop = null,
        IDesktopThreadActivityTool? projectAssignments = null, ProjectCacheSettings? cache = null)
    {
        Native = new(observations ?? (_ => Observations)); Native.ExtraSend = Send;
        Native.ThreadForId = id =>
        {
            var thread = Threads.FirstOrDefault(row => row.GetProperty("id").GetString() == id);
            return thread.ValueKind == JsonValueKind.Undefined ? Native.Thread : thread;
        };
        Catalog = new(Native.Context, Native.Observations, Native.Clock, state, desktop, projectAssignments, cache);
        Source = new(Native.Context, Native.Observations, Native.Clock, Catalog);
    }
    private void Send(FixtureRpcTransport stream, JsonElement request)
    {
        var method = request.GetProperty("method").GetString(); var input = request.GetProperty("params");
        if (method == "thread/loaded/list")
        { stream.Reply(request, new { data = Loaded, nextCursor = (string?)null }); return; }
        if (method == "thread/turns/list" && CatalogCallerTurn is not null)
        {
            var id = input.GetProperty("threadId").GetString()!;
            var turn = CatalogCallerTurn(id);
            stream.Reply(request, new { data = turn is null ? [] : new[] { new { id = turn } }, nextCursor = (string?)null });
            return;
        }
        if (method == "thread/queue/list")
        {
            Assert.Equal(1, input.GetProperty("limit").GetInt32());
            var id = input.GetProperty("threadId").GetString()!;
            stream.Reply(request, NativeQueueForId?.Invoke(id) ?? JsonSerializer.SerializeToElement(new { data = Array.Empty<object>() }));
            return;
        }
        if (method == "project/list" && HoldProjects || method == "thread/list" && input.GetProperty("limit").GetInt32() == 100 && HoldMetadata) { Held.Writer.TryWrite(request); return; }
        if (method == "project/read")
        { stream.Reply(request, new { project = new { id = input.GetProperty("projectId").GetString(), name = "Selected Ω🙂", roots = Roots ?? [JsonSerializer.SerializeToElement(new { path = Path.Combine(Path.GetTempPath(), "synthetic-catalog-root") })] } }); return; }
        if (method is not ("project/list" or "thread/list")) throw new InvalidOperationException("Unexpected synthetic catalog operation.");
        var limit = input.GetProperty("limit").GetInt32(); var offset = input.TryGetProperty("cursor", out var cursor) ? int.Parse(cursor.GetString()!.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture) : 0;
        if (method == "project/list" && ProjectLoop || method == "thread/list" && limit == 100 && MetadataLoop) { stream.Reply(request, new { data = Array.Empty<object>(), nextCursor = "again:0" }); return; }
        var excluded = input.TryGetProperty("excludedThreadIds", out var values) ? values.EnumerateArray().Select(value => value.GetString()).ToHashSet() : [];
        var rows = method == "project/list" ? Projects : Threads.Where(value => !excluded.Contains(value.GetProperty("id").GetString())).ToArray();
        if (input.TryGetProperty("includedThreadIds", out var included))
        {
            var ids = included.EnumerateArray().Select(id => id.GetString()).ToHashSet();
            rows = rows.Where(value => ids.Contains(value.GetProperty("id").GetString())).ToArray();
        }
        var page = rows.Skip(offset).Take(limit).ToArray();
        stream.Reply(request, new { data = page, nextCursor = offset + page.Length < rows.Length ? (method == "project/list" ? "p:" : "t:") + (offset + page.Length) : null });
    }

    public int Calls(string method) => Native.Requests.Count(request => request.GetProperty("method").GetString() == method);
    public async ValueTask DisposeAsync() { await Source.DisposeAsync(); await Native.DisposeAsync(); }
}

public sealed partial class NativeCatalogTests
{
    internal sealed class SeparateDesktop : INativeReadOwner
    {
        public ConcurrentQueue<string> Read { get; } = new();
        public string[] ActiveIds { get; set; } = [];
        public Func<string, string?>? Phase { get; set; }
        public Task<string[]> ExternalActiveThreadIdsAsync(NativeReadScope scope, string[] seedIds, CancellationToken ct) => Task.FromResult(ActiveIds);
        public Task<string?> ExternalPhaseAsync(string id, NativeReadScope scope, JsonElement thread, string? turnId, CancellationToken ct)
        {
            Read.Enqueue(id);
            if (id == "unavailable") throw new ApiFault(503, "codex_read_failed", "Synthetic lookup failure.");
            if (Phase is not null) return Task.FromResult(Phase(id));
            return Task.FromResult<string?>(id == "running" ? "running" : "idle");
        }
        public Task<DesktopOwnerObservation?> OwnerAsync(string id, NativeReadScope scope, JsonElement? metadata, CancellationToken ct) =>
            throw new InvalidOperationException("The catalog cannot acquire a mutation owner.");
        public Task<DesktopPendingObservation> PendingAsync(string id, CancellationToken ct) => throw new NotSupportedException();
    }

    internal sealed class DesktopProjectHistory(IReadOnlyDictionary<string, string> assignments) : IDesktopThreadActivityTool
    {
        public ConcurrentQueue<(string Thread, string Turn)> Callers { get; } = new();
        public ConcurrentQueue<(string Thread, string Turn)> AssignmentCallers { get; } = new();
        public bool Unavailable { get; init; }
        public bool IncompleteHistory { get; set; }
        public string? IncompleteCaller { get; init; }
        public DesktopProject[] Projects { get; init; } = [];
        public string[] Projectless { get; init; } = [];
        public Task<string?> PhaseAsync(string threadId, string turnId, CancellationToken ct) => throw new NotSupportedException();
        public Task<DesktopProjectAssignment?> ReadProjectAssignmentAsync(string threadId, string turnId, CancellationToken ct)
        {
            AssignmentCallers.Enqueue((threadId, turnId));
            if (Unavailable) throw new ApiFault(503, "desktop_projects_unavailable", "Synthetic Desktop project history failure.");
            if (assignments.TryGetValue(threadId, out var project)) return Task.FromResult<DesktopProjectAssignment?>(new(project));
            return Task.FromResult<DesktopProjectAssignment?>(Projectless.Contains(threadId) ? new(null) : null);
        }
        public Task<DesktopProjectSnapshot> ProjectHistoryAsync(string threadId, string turnId, CancellationToken ct)
        {
            Callers.Enqueue((threadId, turnId));
            if (Unavailable) throw new ApiFault(503, "desktop_projects_unavailable", "Synthetic Desktop project history failure.");
            if (IncompleteHistory || threadId == IncompleteCaller) throw new ApiFault(503, "desktop_project_history_incomplete", "Synthetic incomplete Desktop project history.");
            return Task.FromResult(new DesktopProjectSnapshot(Projects, assignments));
        }
    }

    [Fact(Timeout = 30000)]
    public async Task RecentProjectMembershipUsesExactDesktopReadWhenHistoryScanFails()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var state = new CatalogState(directory.Root)
        {
            Saved = JsonSerializer.SerializeToElement(new Dictionary<string, object>
            {
                ["local-projects"] = new { },
                ["thread-project-assignments"] = new { saved = new { projectKind = "local", projectId = "p2" } },
                ["projectless-thread-ids"] = new[] { "explicit-none" },
                ["app-server-project-id-by-legacy-project-id-by-host"] = new Dictionary<string, object>
                {
                    ["local:" + directory.Root] = new { legacy = "p1" }
                }
            })
        };
        var history = new DesktopProjectHistory(new Dictionary<string, string>
            { ["target"] = "legacy", ["saved"] = "legacy", ["explicit-none"] = "legacy" });
        await using var peer = new CatalogPeer(state, projectAssignments: history)
        {
            Threads = [Row("target", null), Row("native", "p1"), Row("unassigned", null), Row("saved", null), Row("explicit-none", null)],
            CatalogCallerTurn = id => id + "-turn"
        };
        peer.Projects = [.. peer.Projects, JsonSerializer.SerializeToElement(new { id = "p2", name = "Saved" })];
        var epoch = await peer.Source.IdentityAsync(ct);
        var first = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Equal("p1", first.Recent.Single(row => row.Id == "target").ProjectId);

        history.IncompleteHistory = true;
        peer.Native.Clock.Now += TimeSpan.FromSeconds(16);
        var refreshed = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        var target = refreshed.Recent.Single(row => row.Id == "target");
        Assert.Equal("p1", target.ProjectId);
        Assert.Equal("Project Ω🙂", target.Project);
        Assert.Equal("p1", refreshed.Recent.Single(row => row.Id == "native").ProjectId);
        Assert.Equal("p2", refreshed.Recent.Single(row => row.Id == "saved").ProjectId);
        Assert.Null(refreshed.Recent.Single(row => row.Id == "explicit-none").ProjectId);
        Assert.Null(refreshed.Recent.Single(row => row.Id == "unassigned").ProjectId);
        Assert.Contains(("target", "target-turn"), history.AssignmentCallers);
        Assert.DoesNotContain(history.AssignmentCallers, caller => caller.Thread is "native" or "saved" or "explicit-none");

        static JsonElement Row(string id, string? projectId) => JsonSerializer.SerializeToElement(new
        { id, name = id, updatedAt = 100, source = "appServer", projectId });
    }

    [Fact(Timeout = 30000)]
    public async Task IncompleteDesktopHistoryTriesAnotherVerifiedCaller()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var history = new DesktopProjectHistory(new Dictionary<string, string> { ["target"] = "p1" }) { IncompleteCaller = "target" };
        await using var peer = new CatalogPeer(new CatalogState(directory.Root), projectAssignments: history)
        {
            Threads = [Row("target"), Row("other")], CatalogCallerTurn = id => id + "-turn"
        };
        var epoch = await peer.Source.IdentityAsync(ct);
        var recents = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Equal("p1", recents.Recent.Single(row => row.Id == "target").ProjectId);
        Assert.Equal(new[] { ("target", "target-turn"), ("other", "other-turn") }, history.Callers);
        Assert.Empty(history.AssignmentCallers);
        var folder = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        Assert.Equal("target", Assert.Single(folder.Recent).Id);

        static JsonElement Row(string id) => JsonSerializer.SerializeToElement(new
        { id, name = id, updatedAt = 100, source = "appServer", projectId = (string?)null });
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DesktopOnlyProjectMembershipAppearsInRecentAndFilteredCatalogs(bool shared)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var state = new CatalogState(directory.Root);
        state.Saved = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["local-projects"] = new { },
            ["thread-project-assignments"] = new { saved = new { projectKind = "local", projectId = "p2" } },
            ["projectless-thread-ids"] = new[] { "explicit-none" },
            ["app-server-project-id-by-legacy-project-id-by-host"] = new Dictionary<string, object>
            {
                ["local:" + directory.Root] = new { legacy = "p1" },
                ["remote:elsewhere"] = new { foreign = "p1" }
            }
        });
        var projectHistory = new DesktopProjectHistory(new Dictionary<string, string>
        {
            ["recovered"] = "legacy", ["explicit-none"] = "legacy", ["native"] = "legacy",
            ["saved"] = "legacy", ["remote"] = "foreign", ["deleted"] = "missing"
        });
        await using var peer = new CatalogPeer(state, shared ? rpc => new SessionThreadObservations(rpc) : null,
            desktop: shared ? null : new SeparateDesktop(), projectAssignments: projectHistory);
        peer.Projects = [.. peer.Projects, JsonSerializer.SerializeToElement(new { id = "p2", name = "Preserved" })];
        peer.Threads = [Row("recovered"), Row("explicit-none"), Row("native", "p2"), Row("saved"), Row("remote"), Row("deleted")];
        peer.CatalogCallerTurn = id => id == "explicit-none" ? "exact-turn" : null;
        var epoch = await peer.Source.IdentityAsync(ct);

        var recent = (await peer.Source.ThreadsAsync(epoch, null, new(), ct)).Recent.ToDictionary(row => row.Id);
        Assert.Equal("p1", recent["recovered"].ProjectId);
        Assert.Equal("Project Ω🙂", recent["recovered"].Project);
        Assert.Equal("p2", recent["native"].ProjectId);
        Assert.Equal("p2", recent["saved"].ProjectId);
        Assert.Null(recent["explicit-none"].ProjectId);
        Assert.Null(recent["remote"].ProjectId);
        Assert.Null(recent["deleted"].ProjectId);
        var project = Assert.Single((await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct)).Recent);
        Assert.Equal("recovered", project.Id);
        Assert.Equal("p1", project.ProjectId);
        var projectless = (await peer.Source.ThreadsAsync(epoch, null, new(null, true), ct)).Recent;
        Assert.DoesNotContain(projectless, row => row.Id == "recovered");
        Assert.Contains(projectless, row => row.Id == "explicit-none");
        Assert.Equal(("explicit-none", "exact-turn"), Assert.Single(projectHistory.Callers));
        Assert.Equal(2, peer.Calls("thread/turns/list"));

        static JsonElement Row(string id, string? projectId = null) =>
            JsonSerializer.SerializeToElement(new { id, name = id, updatedAt = 100, source = "appServer", projectId });
    }

    [Fact(Timeout = 30000)]
    public async Task SharedPrioritySurvivesUnavailableDesktopProjectHistoryAndKeepsNativeMembership()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var projectHistory = new DesktopProjectHistory(new Dictionary<string, string>()) { Unavailable = true };
        await using var peer = new CatalogPeer(new CatalogState(directory.Root), rpc => new SessionThreadObservations(rpc), projectAssignments: projectHistory);
        peer.Loaded = ["active"];
        peer.Threads = [Row("active", "active"), Row("recent-native", "idle", "p1"), Row("unknown", "idle"), Row("not-probed", "idle")];
        peer.CatalogCallerTurn = id => id + "-turn";
        var epoch = await peer.Source.IdentityAsync(ct);

        var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        var active = Assert.Single(page.Priority);
        Assert.Equal("active", active.Id);
        Assert.Equal("running", active.Phase);
        Assert.Null(active.ProjectId);
        Assert.Equal("Project Ω🙂", Assert.Single(page.Recent, row => row.Id == "recent-native").Project);
        Assert.Equal(new[] { ("active", "active-turn"), ("recent-native", "recent-native-turn"), ("unknown", "unknown-turn") }, projectHistory.Callers);

        var folder = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        Assert.Equal("recent-native", Assert.Single(folder.Recent).Id);
        Assert.Equal(3, projectHistory.AssignmentCallers.Count);
        Assert.Equal(6, peer.Calls("thread/turns/list"));

        static JsonElement Row(string id, string phase, string? projectId = null) => JsonSerializer.SerializeToElement(new
        { id, name = id, updatedAt = 100, source = "appServer", projectId, status = new { type = phase, activeFlags = System.Array.Empty<string>() } });
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IdleSeparateDesktopJoinsPriorityOnlyWhileItsSharedQueueIsObserved(bool filtered)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var desktop = new SeparateDesktop();
        await using var peer = new CatalogPeer(new CatalogState(directory.Root), desktop: desktop);
        peer.Threads = [Row("idle-desktop", "notLoaded"), Row("idle-native", "idle")];
        var reply = JsonSerializer.SerializeToElement(new
        {
            data = new[] { new { id = "queue-item", clientUserMessageId = "operation", input = new[] { new { type = "text", text = "synthetic-private-input" } } } },
            nextCursor = "1"
        });
        peer.NativeQueueForId = id => id == "idle-desktop" ? reply : throw new InvalidOperationException("Unexpected queue observation target.");
        var epoch = await peer.Source.IdentityAsync(ct);
        var filter = filtered ? new ThreadFilter("p1") : new();

        var queued = await peer.Source.ThreadsAsync(epoch, null, filter, ct);
        var item = filtered ? Assert.Single(queued.Recent, row => row.Id == "idle-desktop") : Assert.Single(queued.Priority);
        Assert.Equal("idle-desktop", item.Id);
        Assert.Equal("idle", item.Phase);
        Assert.True(item.Queued);
        if (filtered) Assert.Empty(queued.Priority);
        else Assert.Equal("idle-native", Assert.Single(queued.Recent).Id);
        Assert.DoesNotContain("synthetic-private-input", JsonSerializer.Serialize(queued, ApiJson.Wire));

        reply = JsonSerializer.SerializeToElement(new { data = System.Array.Empty<object>(), nextCursor = (string?)null });
        peer.Native.Clock.Now += TimeSpan.FromSeconds(3);
        var drained = await peer.Source.ThreadsAsync(epoch, null, filter, ct);
        Assert.Empty(drained.Priority);
        Assert.False(Assert.Single(drained.Recent, row => row.Id == "idle-desktop").Queued);
        Assert.NotEqual(queued.Revision, drained.Revision);
        Assert.Equal(2, peer.Calls("thread/queue/list"));

        static JsonElement Row(string id, string type) =>
            JsonSerializer.SerializeToElement(new { id, name = id, projectId = "p1", source = "appServer", updatedAt = 100, status = new { type } });
    }

    [Fact(Timeout = 30000)]
    public async Task IdleQueueObservationChecksAtMostTwoConfirmedCandidatesAndRequiresAValidRow()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var desktop = new SeparateDesktop { Phase = id => id == "unknown" ? null : "idle" };
        await using var peer = new CatalogPeer(new CatalogState(directory.Root), desktop: desktop);
        peer.Threads = new[] { "unknown", "bad-cursor", "empty-prefix", "beyond-budget" }.Select((id, index) =>
            JsonSerializer.SerializeToElement(new { id, source = "appServer", updatedAt = 100 - index, status = new { type = "notLoaded" } })).ToArray();
        peer.NativeQueueForId = id => id switch
        {
            "bad-cursor" => JsonSerializer.SerializeToElement(new
            {
                data = new[] { new { id = "queue-item", clientUserMessageId = "operation", input = System.Array.Empty<object>() } },
                nextCursor = 1
            }),
            "empty-prefix" => JsonSerializer.SerializeToElement(new { data = System.Array.Empty<object>(), nextCursor = "1" }),
            _ => throw new InvalidOperationException("Unexpected queue observation target.")
        };
        var epoch = await peer.Source.IdentityAsync(ct);
        var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Empty(page.Priority);
        Assert.Equal(4, page.Recent.Length);
        Assert.DoesNotContain(page.Recent, row => row.Queued);
        Assert.Equal(new[] { "bad-cursor", "empty-prefix" }, peer.Native.Requests
            .Where(request => request.GetProperty("method").GetString() == "thread/queue/list")
            .Select(request => request.GetProperty("params").GetProperty("threadId").GetString()).Order(StringComparer.Ordinal).ToArray());
    }
    [Fact(Timeout = 30000)]
    public async Task ListedDesktopActivityRechecksAnUnconfirmedRecentRowBeforeReplying()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var reads = 0;
        var desktop = new SeparateDesktop { ActiveIds = ["running"], Phase = _ => Interlocked.Increment(ref reads) == 1 ? null : "running" };
        await using var peer = new CatalogPeer(new CatalogState(directory.Root), desktop: desktop);
        peer.Threads = [JsonSerializer.SerializeToElement(new { id = "running", updatedAt = 100, source = "appServer", status = new { type = "notLoaded" } })];
        var epoch = await peer.Source.IdentityAsync(ct);
        var result = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Equal("running", Assert.Single(result.Priority).Id);
        Assert.Empty(result.Recent);
        Assert.Equal(new[] { "running", "running" }, desktop.Read.ToArray());
    }

    [Fact(Timeout = 30000)]
    public async Task ListedDesktopActivityOutsideTheRecentPageNeedsCurrentOwnerConfirmation()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var desktop = new SeparateDesktop { ActiveIds = ["running", "stale", "missing", "child", "unsupported", "malformed", "running"] };
        await using var peer = new CatalogPeer(new CatalogState(directory.Root), desktop: desktop);
        peer.Threads = Enumerable.Range(0, 10).Select(index => Row("recent-" + index, "idle", 100 - index))
            .Concat([Row("running", "notLoaded", 2), Row("stale", "notLoaded", 1),
                Row("child", "notLoaded", 1, new { subAgent = "threadSpawn" }), Row("unsupported", "notLoaded", 1, "exec"),
                JsonSerializer.SerializeToElement(new { id = "malformed", source = "appServer", status = new { type = "notLoaded" } })]).ToArray();
        var epoch = await peer.Source.IdentityAsync(ct);
        var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        var active = Assert.Single(page.Priority);
        Assert.Equal("running", active.Id);
        Assert.Equal("running", active.Phase);
        Assert.Equal(10, page.Recent.Length);
        Assert.NotNull(page.NextCursor);
        Assert.Equal(new[] { "running", "stale" }, desktop.Read.Order(StringComparer.Ordinal).ToArray());
        AssertMetadataOnlyCatalog(peer);

        // Keep the fixture's native recent source-filter behavior equivalent to
        // production. Its unfiltered metadata can still find the negative rows.
        peer.Threads = peer.Threads[..12];
        var next = await peer.Source.ThreadsAsync(epoch, page.NextCursor, new(), ct);
        Assert.Equal("running", Assert.Single(next.Priority).Id);
        Assert.Equal("stale", Assert.Single(next.Recent).Id);
        Assert.Equal("idle", next.Recent[0].Phase);
        var queueRead = Assert.Single(peer.Native.Requests, request => request.GetProperty("method").GetString() == "thread/queue/list");
        Assert.Equal("stale", queueRead.GetProperty("params").GetProperty("threadId").GetString());

        static JsonElement Row(string id, string type, int updatedAt, object? source = null) =>
            JsonSerializer.SerializeToElement(new { id, name = id, source = source ?? "appServer", updatedAt, status = new { type } });
    }

    [Fact(Timeout = 30000)]
    public async Task SeparateDesktopRuntimePromotesOnlyMatchingNativeRowsAndLookupFailurePreservesHistory()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var desktop = new SeparateDesktop();
        await using var peer = new CatalogPeer(new CatalogState(directory.Root), desktop: desktop);
        peer.Threads = [
            Row("running", "notLoaded", 4),
            Row("unavailable", "notLoaded", 3),
            Row("legacy", "notLoaded", 2),
            Row("managed", "idle", 1)
        ];
        var epoch = await peer.Source.IdentityAsync(ct);
        peer.Observations.Rows = [new("legacy", "Legacy owner", 2000, "waiting", false, null)];
        var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Equal(new[] { ("running", "running"), ("legacy", "waiting") }, page.Priority.Select(row => (row.Id, row.Phase)).ToArray());
        Assert.Equal(new[] { ("unavailable", "unknown"), ("managed", "idle") }, page.Recent.Select(row => (row.Id, row.Phase)).ToArray());
        Assert.Equal(new[] { "running", "unavailable" }, desktop.Read.Order(StringComparer.Ordinal).ToArray());
        AssertMetadataOnlyCatalog(peer);

        static JsonElement Row(string id, string type, int updatedAt) =>
            JsonSerializer.SerializeToElement(new { id, name = id, source = "appServer", updatedAt, status = new { type } });
    }

    private static void InterceptMetadata(CatalogPeer peer, Action<FixtureRpcTransport, JsonElement> reply)
    {
        var transport = peer.Native.Stream; var previous = transport.OnSend;
        transport.OnSend = request =>
        {
            if (request.GetProperty("method").GetString() != "thread/read") { previous?.Invoke(request); return; }
            peer.Native.Requests.Enqueue(request); reply(transport, request);
        };
    }

    [Theory(Timeout = 30000)]
    [InlineData(-32600)]
    [InlineData(-32000)]
    public async Task LoadedMetadataReadFailurePreservesHealthyLoadedAndRecentChats(int code)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root));
        var healthy = JsonSerializer.SerializeToElement(new { id = "healthy", name = "Healthy", updatedAt = 1, source = "cli", status = new { type = "active" } });
        peer.Loaded = ["unavailable", "healthy"];
        peer.Threads = Enumerable.Range(0, 10).Select(index => JsonSerializer.SerializeToElement(new { id = "recent-" + index, name = "Recent", updatedAt = 100 - index, status = new { type = "idle" } })).ToArray();
        var epoch = await peer.Source.IdentityAsync(ct);
        InterceptMetadata(peer, (stream, request) =>
        {
            if (request.GetProperty("params").GetProperty("threadId").GetString() == "unavailable") stream.Error(request, code, "Synthetic metadata unavailable.");
            else stream.Reply(request, new { thread = healthy });
        });
        var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Equal("healthy", Assert.Single(page.Priority).Id); Assert.Equal("running", page.Priority[0].Phase);
        Assert.Equal(10, page.Recent.Length); Assert.Equal("observed", page.ActivityCoverage);
        Assert.DoesNotContain(page.Priority.Concat(page.Recent), row => row.Id == "unavailable");
        Assert.Equal(2, peer.Calls("thread/read")); AssertMetadataOnlyCatalog(peer);
    }

    [Fact(Timeout = 30000)]
    public async Task LoadedMetadataTimeoutPreservesHealthyChatsAndDoesNotPublishLateMetadata()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root));
        var healthy = JsonSerializer.SerializeToElement(new { id = "healthy", name = "Healthy", updatedAt = 1, source = "cli", status = new { type = "active" } });
        var slow = JsonSerializer.SerializeToElement(new { id = "slow", name = "Slow", updatedAt = 2, source = "cli", status = new { type = "active" } });
        peer.Loaded = ["slow", "healthy"]; peer.Threads = [Thread("recent")];
        var epoch = await peer.Source.IdentityAsync(ct); var held = Channel.CreateUnbounded<JsonElement>();
        InterceptMetadata(peer, (stream, request) =>
        {
            if (request.GetProperty("params").GetProperty("threadId").GetString() == "slow") held.Writer.TryWrite(request);
            else stream.Reply(request, new { thread = healthy });
        });
        var reading = peer.Source.ThreadsAsync(epoch, null, new(), ct); var delayed = await held.Reader.ReadAsync(ct);
        try
        {
            // An individual native RPC can wait twelve seconds. Optional discovery
            // must finish sooner and keep metadata already acquired from other IDs.
            var page = await reading.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal("healthy", Assert.Single(page.Priority).Id); Assert.Equal("recent", Assert.Single(page.Recent).Id);
            Assert.Equal("observed", page.ActivityCoverage);
            peer.Native.Stream.Reply(delayed, new { thread = slow });
            await peer.Native.Rpc.ReadAsync("account/read", new { refreshToken = false }, ct);
            var cached = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
            Assert.Equal(page.Revision, cached.Revision); Assert.DoesNotContain(cached.Priority, row => row.Id == "slow");
            AssertMetadataOnlyCatalog(peer);
        }
        finally
        {
            peer.Native.Stream.Reply(delayed, new { thread = slow });
            try { await reading; } catch { /* Retain the original assertion or read failure. */ }
        }
    }

    [Fact(Timeout = 30000)]
    public async Task LoadedMetadataFailureCannotHideASourceChange()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root));
        peer.Loaded = ["unavailable"]; peer.Threads = [Thread("recent")]; peer.Native.HoldThreads = true;
        var epoch = await peer.Source.IdentityAsync(ct);
        var reading = peer.Source.ThreadsAsync(epoch, null, new(), ct); var held = await peer.Native.HeldThreads.Reader.ReadAsync(ct);
        peer.Native.AccountId = "workspace-two"; await peer.Source.IdentityAsync(ct);
        peer.Native.Stream.Error(held, -32000, "Synthetic old-source read failure.");
        await Fault("source_changed", () => reading); AssertMetadataOnlyCatalog(peer);
    }

    [Theory(Timeout = 30000)]
    [InlineData("identity", "catalog_source_invalid")]
    [InlineData("oversized", "source_budget_exceeded")]
    public async Task LoadedMetadataIsolationPreservesIdentityAndByteBudgetFailures(string kind, string expected)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root));
        peer.Loaded = ["loaded"]; peer.Threads = [Thread("recent")];
        peer.Native.ThreadForId = _ => JsonSerializer.SerializeToElement(new { id = kind == "identity" ? "different" : "loaded", name = "Loaded", updatedAt = 1, source = "cli", padding = kind == "oversized" ? new string('x', 1024 * 1024) : "" });
        var epoch = await peer.Source.IdentityAsync(ct);
        await Fault(expected, () => peer.Source.ThreadsAsync(epoch, null, new(), ct)); AssertMetadataOnlyCatalog(peer);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PriorityChatsKeepNativeProjectMembershipAcrossActivityChanges(bool loaded)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root));
        var status = "active";
        JsonElement Metadata() => JsonSerializer.SerializeToElement(new { id = "native-project", name = "Native project", updatedAt = 100, projectId = "p1", source = "cli", status = new { type = status } });
        peer.Threads = [Metadata()]; peer.Loaded = loaded ? ["native-project"] : []; peer.Native.ThreadForId = _ => Metadata();
        var epoch = await peer.Source.IdentityAsync(ct);
        var running = await peer.Source.ThreadsAsync(epoch, null, new(), ct); var priority = Assert.Single(running.Priority);
        Assert.Equal("p1", priority.ProjectId); Assert.Equal("Project Ω🙂", priority.Project); Assert.Empty(running.Recent);
        status = "idle"; peer.Threads = [Metadata()]; peer.Native.Clock.Now += TimeSpan.FromSeconds(3);
        var settled = await peer.Source.ThreadsAsync(epoch, null, new(), ct); var recent = Assert.Single(settled.Recent);
        Assert.Empty(settled.Priority); Assert.Equal("p1", recent.ProjectId); Assert.Equal(priority.Project, recent.Project);
        Assert.Equal("observed", running.ActivityCoverage); Assert.Equal("observed", settled.ActivityCoverage); AssertMetadataOnlyCatalog(peer);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PriorityNativeMembershipPreservesExplicitDesktopAssignmentAndProjectlessIntent(bool projectless)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); var state = new CatalogState(directory.Root);
        state.Saved = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["local-projects"] = new { }, ["thread-project-assignments"] = new { chat = new { projectKind = "local", projectId = "p2" } },
            ["projectless-thread-ids"] = projectless ? new[] { "chat" } : []
        });
        await using var peer = new CatalogPeer(state);
        peer.Projects = [JsonSerializer.SerializeToElement(new { id = "p1", name = "Native" }), JsonSerializer.SerializeToElement(new { id = "p2", name = "Desktop" })];
        peer.Threads = [JsonSerializer.SerializeToElement(new { id = "chat", name = "Chat", updatedAt = 100, projectId = "p1", status = new { type = "active" } })];
        var epoch = await peer.Source.IdentityAsync(ct); var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        var row = Assert.Single(page.Priority); Assert.Equal(projectless ? null : "p2", row.ProjectId); Assert.Equal(projectless ? null : "Desktop", row.Project);
        AssertMetadataOnlyCatalog(peer);
    }

    // Intentional baseline extension: filtered rows discarded native status and
    // could stay unknown until selection. Current native phase now fills absent
    // Desktop authority; legacy fixture rows without status still remain unknown.
    [Theory(Timeout = 30000)]
    [InlineData(false, "active", null, null, "running")]
    [InlineData(true, "active", null, null, "running")]
    [InlineData(false, "active", "waitingForInput", null, "waiting")]
    [InlineData(true, "active", "waitingForApproval", null, "waiting")]
    [InlineData(false, "idle", null, null, "idle")]
    [InlineData(true, "notLoaded", null, null, "unknown")]
    [InlineData(false, "active", null, "unknown", "running")]
    [InlineData(true, "active", null, "unknown", "running")]
    [InlineData(false, "active", null, "idle", "idle")]
    [InlineData(true, "idle", null, "running", "running")]
    public async Task FilteredCatalogPreservesNativeActivityWithoutOpeningTheChat(bool projectless, string runtime, string? flag, string? desktopPhase, string expected)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root));
        var metadata = JsonSerializer.SerializeToElement(new { id = "unopened", name = "Unopened", updatedAt = 100, projectId = projectless ? null : "p1", source = "cli", status = new { type = runtime, activeFlags = flag is null ? System.Array.Empty<string>() : [flag] } });
        peer.Threads = [metadata]; peer.Native.ThreadForId = _ => metadata;
        var epoch = await peer.Source.IdentityAsync(ct);
        if (desktopPhase is not null) peer.Observations.Rows = [new("unopened", "Unopened", 100000, desktopPhase, false, null)];
        var page = await peer.Source.ThreadsAsync(epoch, null, projectless ? new(null, true) : new("p1"), ct);
        var row = Assert.Single(page.Recent); Assert.Equal(expected, row.Phase); Assert.Equal(projectless ? null : "p1", row.ProjectId);
        Assert.Empty(page.Priority); Assert.Equal("observed", page.ActivityCoverage); AssertMetadataOnlyCatalog(peer);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FilteredNativeActivityRefreshesWithinTheCachedMembershipSnapshot(bool projectless)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root));
        var status = "active";
        JsonElement Metadata() => JsonSerializer.SerializeToElement(new { id = "unopened", name = "Unopened", updatedAt = 100, projectId = projectless ? null : "p1", source = "cli", status = new { type = status } });
        peer.Threads = [Metadata()]; peer.Native.ThreadForId = _ => Metadata(); var filter = projectless ? new ThreadFilter(null, true) : new("p1");
        var epoch = await peer.Source.IdentityAsync(ct);
        var running = await peer.Source.ThreadsAsync(epoch, null, filter, ct); Assert.Equal("running", Assert.Single(running.Recent).Phase);
        status = "idle"; peer.Threads = [Metadata()]; peer.Native.Clock.Now += TimeSpan.FromSeconds(3);
        var idle = await peer.Source.ThreadsAsync(epoch, null, filter, ct); Assert.Equal("idle", Assert.Single(idle.Recent).Phase);
        Assert.NotEqual(running.Revision, idle.Revision);
        Assert.Equal(1, peer.Native.Requests.Count(request => request.GetProperty("method").GetString() == "thread/list" && request.GetProperty("params").GetProperty("limit").GetInt32() == 100));
        AssertMetadataOnlyCatalog(peer);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstFilteredCatalogObtainsDesktopActivityBeforeReplying(bool projectless)
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory();
        await using var desktop = await DesktopPeerFixture.CreateAsync();
        await using var peer = new CatalogPeer(new CatalogState(directory.Root), _ => new DesktopThreadObservations(desktop.Subscriptions));
        var metadata = JsonSerializer.SerializeToElement(new { id = "unopened", name = "Unopened", updatedAt = 100, projectId = projectless ? null : "p1", source = "cli", status = new { type = "notLoaded" } });
        peer.Threads = [metadata]; peer.Native.ThreadForId = _ => metadata;
        var epoch = await peer.Source.IdentityAsync(ct);
        var page = await peer.Source.ThreadsAsync(epoch, null, projectless ? new(null, true) : new("p1"), ct);
        Assert.Equal("running", Assert.Single(page.Recent).Phase); Assert.Empty(page.Priority); Assert.Equal("observed", page.ActivityCoverage);
        Assert.False(desktop.Operations.Reader.TryRead(out _)); AssertMetadataOnlyCatalog(peer);
    }

    [Theory(Timeout = 30000)]
    [InlineData("cli")]
    [InlineData("vscode")]
    [InlineData("appServer")]
    public async Task LoadedNativeActivityOutsideTheRecentPageIsReturnedInTheFirstPriorityResponse(string source)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root));
        var active = JsonSerializer.SerializeToElement(new { id = "older-active", name = "Older active", updatedAt = 1, source, status = new { type = "active" }, privateNative = "private-native-only" });
        peer.Threads = Enumerable.Range(0, 10).Select(index => JsonSerializer.SerializeToElement(new { id = "idle-" + index, name = "Idle " + index, updatedAt = 100 - index, source, status = new { type = "idle" } })).Append(active).ToArray();
        peer.Loaded = ["older-active"]; peer.Native.ThreadForId = _ => active;
        var epoch = await peer.Source.IdentityAsync(ct);
        var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        var priority = Assert.Single(page.Priority);
        Assert.Equal("older-active", priority.Id); Assert.Equal("running", priority.Phase);
        Assert.Equal(10, page.Recent.Length); Assert.DoesNotContain(page.Recent, row => row.Id == priority.Id);
        Assert.Equal("observed", page.ActivityCoverage);
        Assert.Equal("thread/loaded/list", peer.Native.Requests.First(request => request.GetProperty("method").GetString()!.StartsWith("thread/", StringComparison.Ordinal)).GetProperty("method").GetString());
        Assert.Equal(1, peer.Calls("thread/read")); AssertMetadataOnlyCatalog(peer);
        Assert.DoesNotContain("private-native-only", JsonSerializer.Serialize(page, ApiJson.Wire));
    }

    [Fact(Timeout = 30000)]
    public async Task LoadedSubagentsStayOutsideTheOrdinaryPriorityCatalog()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root));
        var parent = JsonSerializer.SerializeToElement(new { id = "parent", name = "Parent", updatedAt = 100, source = "cli", status = new { type = "active" } });
        var child = JsonSerializer.SerializeToElement(new { id = "child", name = "Child", updatedAt = 200, source = new { subAgent = new { thread_spawn = new { parent_thread_id = "parent" } } }, status = new { type = "active" } });
        peer.Loaded = ["child", "parent"]; peer.Threads = [child, parent];
        peer.Native.ThreadForId = id => id == "child" ? child : parent;
        var epoch = await peer.Source.IdentityAsync(ct);
        peer.Observations.Rows = [new("child", "Child", 200000, "running", false, null)];
        var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Equal("parent", Assert.Single(page.Priority).Id);
        Assert.DoesNotContain(page.Priority.Concat(page.Recent), row => row.Id == "child"); AssertMetadataOnlyCatalog(peer);
    }

    [Fact(Timeout = 30000)]
    public async Task LoadedNativeCompletionClearsPriorityWithoutOpeningTheChat()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root));
        var status = "active";
        JsonElement Metadata() => JsonSerializer.SerializeToElement(new { id = "unopened", name = "Unopened", updatedAt = 100, source = "cli", status = new { type = status } });
        peer.Loaded = ["unopened"]; peer.Native.ThreadForId = _ => Metadata(); peer.Threads = [Metadata()];
        var epoch = await peer.Source.IdentityAsync(ct);
        var running = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Equal("running", Assert.Single(running.Priority).Phase); Assert.Empty(running.Recent);
        status = "idle"; peer.Threads = [Metadata()]; peer.Native.Clock.Now += TimeSpan.FromSeconds(3);
        var completed = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Empty(completed.Priority); Assert.Equal("idle", Assert.Single(completed.Recent).Phase);
        Assert.NotEqual(running.Revision, completed.Revision); AssertMetadataOnlyCatalog(peer);
    }

    [Fact]
    public async Task OnlyAnObservedPhaseCanReplaceActivityAndNewerUpdatesWin()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer();
        var epoch = await peer.Source.IdentityAsync(ct);
        var version = peer.Context.Capture(epoch).Version;
        var sessions = Assert.IsType<SessionThreadObservations>(peer.Observations);
        ThreadSummary[] unknown = [new("chat", "Title", 1, "unknown", false, null)];
        var slow = sessions.BeginCatalogRead();
        sessions.Update(JsonSerializer.SerializeToElement(new { id = "chat", status = new { type = "active" } }), version);
        sessions.ObserveCatalog(unknown, version, slow);
        Assert.Equal("running", Assert.Single(sessions.Observed()).Phase);
        var missed = sessions.BeginCatalogRead();
        missed.Missing.Add("chat");
        sessions.ObserveCatalog(unknown, version, missed);
        Assert.Equal("running", Assert.Single(sessions.Observed()).Phase);
        sessions.ObserveCatalog(unknown, version, sessions.BeginCatalogRead());
        Assert.Equal("unknown", Assert.Single(sessions.Observed()).Phase);
    }

    [Theory(Timeout = 15000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SupersededSessionReadsCannotCrossAccountsOrOverwriteAVisiblePage(bool switchAccount)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer { HoldThreads = true };
        var epoch = await peer.Source.IdentityAsync(ct);
        var version = peer.Context.Capture(epoch).Version;
        var sessions = Assert.IsType<SessionThreadObservations>(peer.Observations);
        var rows = Enumerable.Range(0, 32).Select(i => new ThreadSummary($"chat-{i}", $"Title {i}", 1, "idle", false, null)).ToArray();
        foreach (var row in rows) sessions.Track(row, version);
        var pending = new List<JsonElement>();
        for (var i = 0; i < NativeRpc.BackgroundLimit; i++) pending.Add(await peer.HeldThreads.Reader.ReadAsync(ct));
        Assert.Equal(epoch, await peer.Source.IdentityAsync(ct));
        Assert.False(peer.HeldThreads.Reader.TryRead(out _));

        // Wait for the actual pending workers, including queued admissions.
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var gate = typeof(SessionThreadObservations).GetField("gate", flags)!.GetValue(sessions)!;
        Task[] workers;
        lock (gate) workers = ((HashSet<Task>)typeof(SessionThreadObservations).GetField("workers", flags)!.GetValue(sessions)!).ToArray();
        Assert.Equal(32, workers.Length);
        if (switchAccount)
        {
            peer.AccountId = "workspace-two";
            Assert.NotEqual(epoch, await peer.Source.IdentityAsync(ct));
            Assert.Equal("source_changed", Assert.Throws<ApiFault>(() => sessions.ObserveCatalog(rows, version, sessions.BeginCatalogRead())).Code);
        }
        else sessions.ObserveCatalog(rows, version, sessions.BeginCatalogRead());
        peer.HoldThreads = false;
        foreach (var request in pending)
        {
            var id = request.GetProperty("params").GetProperty("threadId").GetString();
            peer.Stream.Reply(request, new { thread = new { id, status = new { type = "active" } } });
        }
        await Task.WhenAll(workers).WaitAsync(ct);
        Assert.Equal(NativeRpc.BackgroundLimit, peer.Requests.Count(request => request.GetProperty("method").GetString() == "thread/read"));
        if (switchAccount) Assert.Empty(sessions.Observed());
        else Assert.Equal(rows, sessions.Observed());
    }

    [Theory(Timeout = 30000)]
    [InlineData(true, false, "idle", "active", "idle")]
    [InlineData(false, false, "notLoaded", "notLoaded", "unknown")]
    [InlineData(false, true, "idle", "active", "idle")]
    [InlineData(false, true, "notLoaded", "active", "unknown")]
    public async Task DirectCatalogUsesFreshNativePhaseInsteadOfOldRunningObservation(bool loaded, bool filtered,
        string exactStatus, string listStatus, string expectedPhase)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        await using var peer = new CatalogPeer(new CatalogState(directory.Root), rpc => new SessionThreadObservations(rpc));
        const string id = "settled-chat";
        const string cachedOnly = "previously-observed";
        peer.Loaded = loaded ? [id] : [];
        peer.Threads = [Metadata(id, listStatus)];
        peer.Native.ThreadForId = _ => Metadata(id, exactStatus);
        var epoch = await peer.Source.IdentityAsync(ct);
        var observations = Assert.IsType<SessionThreadObservations>(peer.Native.Observations);
        var version = peer.Native.Context.Capture(epoch).Version;
        observations.Update(Metadata(id, "active"), version);
        observations.Update(Metadata(cachedOnly, "active"), version);
        Assert.All(observations.Observed(), row => Assert.Equal("running", row.Phase));

        var page = await peer.Source.ThreadsAsync(epoch, null, filtered ? new("p1") : new(), ct);

        Assert.Empty(page.Priority);
        var settled = Assert.Single(page.Recent);
        Assert.Equal(id, settled.Id);
        Assert.Equal(expectedPhase, settled.Phase);
        Assert.Equal("p1", settled.ProjectId);
        Assert.Equal(expectedPhase, Assert.Single(observations.Observed(), row => row.Id == id).Phase);
        Assert.Equal(loaded || filtered ? 1 : 0, peer.Calls("thread/read"));
        if (!filtered)
        {
            var recent = Assert.Single(peer.Native.Requests, request => request.GetProperty("method").GetString() == "thread/list");
            Assert.Equal(0, recent.GetProperty("params").GetProperty("excludedThreadIds").GetArrayLength());
        }
        AssertMetadataOnlyCatalog(peer);

        static JsonElement Metadata(string id, string status) => JsonSerializer.SerializeToElement(new
        { id, name = id, updatedAt = 100, source = "appServer", projectId = "p1", status = new { type = status } });
    }

    [Theory(Timeout = 30000)]
    [InlineData("active", "notLoaded", "running")]
    [InlineData("idle", "active", "idle")]
    public async Task ContinuationKeepsFreshLoadedPhaseWhenRecentPageHasOlderMetadata(string liveStatus, string recentStatus, string phase)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var desktop = new SeparateDesktop { Phase = _ => "idle" };
        await using var peer = new CatalogPeer(new CatalogState(directory.Root), desktop: desktop);
        const string target = "older-vscode-chat";
        var initial = Enumerable.Range(0, 10).Select(index => Metadata("chat-" + index, 100 - index, "idle")).ToArray();
        peer.Threads = [.. initial, Metadata(target, 1, "idle")];
        peer.Loaded = [target];
        var live = Metadata(target, 1, "idle");
        peer.Native.ThreadForId = _ => live;
        var epoch = await peer.Source.IdentityAsync(ct);
        var first = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Empty(first.Priority);
        Assert.Equal(10, first.Recent.Length);
        Assert.NotNull(first.NextCursor);

        live = Metadata(target, 1, liveStatus);
        peer.Threads = [.. initial, Metadata(target, 1, recentStatus)];
        var next = await peer.Source.ThreadsAsync(epoch, first.NextCursor, new(), ct);
        var result = Assert.Single(next.Priority.Concat(next.Recent));
        Assert.Equal(target, result.Id);
        Assert.Equal(phase, result.Phase);
        Assert.Equal(liveStatus == "active" ? 1 : 0, next.Priority.Length);
        Assert.Null(next.NextCursor);
        Assert.DoesNotContain(target, desktop.Read);
        AssertMetadataOnlyCatalog(peer);

        static JsonElement Metadata(string id, int updatedAt, string status) =>
            JsonSerializer.SerializeToElement(new { id, name = id, updatedAt, source = "vscode", status = new { type = status } });
    }

    [Fact(Timeout = 30000)]
    public async Task CatalogDiscardsAnAbsentDesktopsOldIdlePhaseBeforeProjectingNativeActivity()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory();
        await using var desktop = await DesktopPeerFixture.CreateAsync();
        var idle = desktop.Snapshot(); idle["threadRuntimeStatus"]!["type"] = "idle"; idle["turns"]![0]!["status"] = "completed";
        desktop.SetSnapshot(idle, 1);
        await using var peer = new CatalogPeer(new CatalogState(directory.Root), _ => new DesktopThreadObservations(desktop.Subscriptions));
        var metadata = JsonSerializer.SerializeToElement(new { id = "unopened", name = "Unopened", updatedAt = 100, source = "cli", status = new { type = "active" } });
        peer.Loaded = ["unopened"]; peer.Threads = [metadata]; peer.Native.ThreadForId = _ => metadata;
        var epoch = await peer.Source.IdentityAsync(ct);
        peer.Native.Observations.Track(new("unopened", "Unopened", 100000, "unknown", false, null), peer.Native.Context.Capture(epoch).Version);
        await desktop.Changes.Reader.ReadAsync(ct); Assert.Equal("idle", Assert.Single(peer.Native.Observations.Observed()).Phase);
        desktop.HasOwner = false; desktop.Clock.Now += TimeSpan.FromSeconds(4);
        var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Equal("running", Assert.Single(page.Priority).Phase); Assert.Empty(page.Recent);
        Assert.Equal("unknown", Assert.Single(peer.Native.Observations.Observed()).Phase); AssertMetadataOnlyCatalog(peer);
        Assert.False(desktop.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task LoadedCatalogRejectsSourceChangesDuringMetadataAcquisition()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root));
        var metadata = JsonSerializer.SerializeToElement(new { id = "unopened", name = "Unopened", updatedAt = 100, source = "cli", status = new { type = "active" } });
        peer.Loaded = ["unopened"]; peer.Native.ThreadForId = _ => metadata; peer.Native.HoldThreads = true;
        var epoch = await peer.Source.IdentityAsync(ct);
        var reading = peer.Source.ThreadsAsync(epoch, null, new(), ct); var held = await peer.Native.HeldThreads.Reader.ReadAsync(ct);
        peer.Native.AccountId = "workspace-two"; var nextEpoch = await peer.Source.IdentityAsync(ct);
        peer.Native.Stream.Reply(held, new { thread = metadata });
        await Fault("source_changed", () => reading);
        peer.Native.HoldThreads = false;
        var current = await peer.Source.ThreadsAsync(nextEpoch, null, new(), ct);
        Assert.Equal("unopened", Assert.Single(current.Priority).Id); AssertMetadataOnlyCatalog(peer);
    }

    [Fact(Timeout = 30000)]
    public async Task LoadedCatalogRejectsAnOversizedNativePageBeforeReadingMetadata()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root));
        peer.Loaded = Enumerable.Range(0, 33).Select(index => "loaded-" + index).ToArray();
        var epoch = await peer.Source.IdentityAsync(ct);
        await Fault("source_budget_exceeded", () => peer.Source.ThreadsAsync(epoch, null, new(), ct));
        Assert.Equal(0, peer.Calls("thread/read")); AssertMetadataOnlyCatalog(peer);
    }

    [Fact(Timeout = 30000)]
    public async Task RecentCatalogPromotesUnopenedNativeActivityToPriority()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root));
        peer.Threads =
        [
            JsonSerializer.SerializeToElement(new { id = "active", name = "Unopened active", updatedAt = 300, status = new { type = "active" } }),
            JsonSerializer.SerializeToElement(new { id = "waiting", name = "Unopened waiting", updatedAt = 200, status = new { type = "active", activeFlags = new[] { "waitingForInput" } } }),
            JsonSerializer.SerializeToElement(new { id = "idle", name = "Idle", updatedAt = 100, status = new { type = "idle" } })
        ];
        var epoch = await peer.Source.IdentityAsync(ct);
        var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Equal(new[] { "active", "waiting" }, page.Priority.Select(row => row.Id));
        Assert.Equal(new[] { "running", "waiting" }, page.Priority.Select(row => row.Phase));
        Assert.Equal("idle", Assert.Single(page.Recent).Id);
        Assert.Equal(0, peer.Calls("thread/read")); Assert.Equal(0, peer.Calls("thread/turns/list"));
    }

    [Fact(Timeout = 30000)]
    public async Task FirstRecentCatalogObtainsDesktopActivityBeforeReplying()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory();
        await using var desktop = await DesktopPeerFixture.CreateAsync();
        await using var peer = new CatalogPeer(new CatalogState(directory.Root), _ => new DesktopThreadObservations(desktop.Subscriptions));
        peer.Threads = [JsonSerializer.SerializeToElement(new { id = "unopened", name = "Unopened Desktop chat", updatedAt = 100, status = new { type = "notLoaded" } })];
        var epoch = await peer.Source.IdentityAsync(ct);
        var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        var active = Assert.Single(page.Priority);
        Assert.Equal("unopened", active.Id); Assert.Equal("running", active.Phase); Assert.Empty(page.Recent);
        Assert.Equal(0, peer.Calls("thread/read")); Assert.Equal(0, peer.Calls("thread/turns/list"));
        Assert.False(desktop.Operations.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData(null, "running")]
    [InlineData("unknown", "running")]
    [InlineData("idle", "idle")]
    [InlineData("waiting", "waiting")]
    [InlineData("running", "running")]
    public async Task RecentCatalogPreservesNativeActivityWithoutOpeningTheChat(string? desktopPhase, string expected)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root));
        peer.Threads = [JsonSerializer.SerializeToElement(new { id = "unopened", name = "Unopened", updatedAt = 100, status = new { type = "active", activeFlags = System.Array.Empty<string>() } })];
        var epoch = await peer.Source.IdentityAsync(ct);
        if (desktopPhase is not null) peer.Observations.Rows = [new("unopened", "Unopened", 100000, desktopPhase, false, null)];
        var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Equal(expected, Assert.Single(page.Priority.Concat(page.Recent)).Phase);
        Assert.Equal("observed", page.ActivityCoverage);
        Assert.Equal(0, peer.Calls("thread/read")); Assert.Equal(0, peer.Calls("thread/turns/list"));
    }

    [Theory(Timeout = 30000)]
    [InlineData("idle", null, "idle")]
    [InlineData("active", "waitingForInput", "waiting")]
    [InlineData("active", "waitingForApproval", "waiting")]
    [InlineData("notLoaded", null, "unknown")]
    public async Task RecentCatalogUsesCurrentNativeStatusWithoutGuessingFromHistory(string type, string? flag, string expected)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root));
        peer.Threads = [JsonSerializer.SerializeToElement(new { id = "unopened", name = "Unopened", updatedAt = 100, status = new { type, activeFlags = flag is null ? System.Array.Empty<string>() : [flag] } })];
        var epoch = await peer.Source.IdentityAsync(ct);
        var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Equal(expected, Assert.Single(page.Priority.Concat(page.Recent)).Phase);
        Assert.Equal(expected is "running" or "waiting", page.Priority.Length == 1);
        Assert.Equal(0, peer.Calls("thread/read"));
    }

    [Fact(Timeout = 30000)]
    public async Task ActiveFirstRecentCatalogDoesNotRetainNativeFallbackAsDesktopAuthority()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory();
        await using var desktop = await DesktopPeerFixture.CreateAsync(); desktop.HoldDiscovery = _ => true;
        await using var peer = new CatalogPeer(new CatalogState(directory.Root), _ => new DesktopThreadObservations(desktop.Subscriptions));
        void Status(string type) => peer.Threads = [JsonSerializer.SerializeToElement(new { id = "unopened", name = "Unopened", updatedAt = 100, status = new { type } })];
        Status("active"); var epoch = await peer.Source.IdentityAsync(ct);
        Assert.Equal("running", Assert.Single((await peer.Source.ThreadsAsync(epoch, null, new(), ct)).Priority).Phase);
        await desktop.HeldDiscoveries.Reader.ReadAsync(ct);
        Assert.Equal("unknown", Assert.Single(peer.Native.Observations.Observed()).Phase);
        Status("idle"); peer.Native.Clock.Now += TimeSpan.FromSeconds(3);
        var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Empty(page.Priority); Assert.Equal("idle", Assert.Single(page.Recent).Phase);
        Assert.Equal(0, peer.Calls("thread/read")); Assert.False(desktop.Operations.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task UnopenedNativeActivityChangesTheHttpCatalogEtagAndDoesNotSeedAStaleDesktopPhase()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory();
        await using var desktop = await DesktopPeerFixture.CreateAsync(); desktop.AutoSnapshot = false;
        await using var peer = new CatalogPeer(new CatalogState(directory.Root), _ => new DesktopThreadObservations(desktop.Subscriptions));
        void Status(string type) => peer.Threads = [JsonSerializer.SerializeToElement(new { id = "unopened", name = "Unopened", updatedAt = 100, status = new { type } })];
        Status("idle"); await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone(); using var client = phone;
        using var first = await client.GetAsync("/v1/threads", ct); first.EnsureSuccessStatusCode();
        var initial = (await first.Content.ReadFromJsonAsync<ThreadPage>(ApiJson.Wire, ct))!;
        Assert.Equal("idle", Assert.Single(initial.Recent).Phase);
        await desktop.Following.Reader.ReadAsync(ct); await desktop.BarrierAsync();
        Status("active"); peer.Native.Clock.Now += TimeSpan.FromSeconds(3);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/threads"); request.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var running = await client.SendAsync(request, ct); Assert.Equal(HttpStatusCode.OK, running.StatusCode);
        var active = (await running.Content.ReadFromJsonAsync<ThreadPage>(ApiJson.Wire, ct))!;
        Assert.Equal("running", Assert.Single(active.Priority.Concat(active.Recent)).Phase); Assert.NotEqual(first.Headers.ETag, running.Headers.ETag);
        Status("idle"); peer.Native.Clock.Now += TimeSpan.FromSeconds(3);
        using var last = await client.GetAsync("/v1/threads", ct); last.EnsureSuccessStatusCode();
        var idle = (await last.Content.ReadFromJsonAsync<ThreadPage>(ApiJson.Wire, ct))!;
        Assert.Equal("idle", Assert.Single(idle.Priority.Concat(idle.Recent)).Phase);
        Assert.Equal(0, peer.Calls("thread/read")); Assert.Equal(0, peer.Calls("thread/turns/list"));
        Assert.False(desktop.Operations.Reader.TryRead(out _));
    }

    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for actual legacy catalog fixtures.");
    private static void AssertMetadataOnlyCatalog(CatalogPeer peer)
    {
        Assert.All(peer.Native.Requests, request => Assert.Contains(request.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/loaded/list", "thread/read", "thread/list", "project/list", "project/read" }));
        Assert.All(peer.Native.Requests.Where(request => request.GetProperty("method").GetString() == "thread/read"), request => Assert.False(request.GetProperty("params").GetProperty("includeTurns").GetBoolean()));
        Assert.All(peer.Native.Requests.Where(request => request.GetProperty("method").GetString() == "thread/loaded/list"), request => Assert.Equal(32, request.GetProperty("params").GetProperty("limit").GetInt32()));
    }
    private static JsonElement[] Array(JsonElement value) => value.EnumerateArray().Select(row => row.Clone()).ToArray();
    private static JsonElement Thread(string id, string? projectId = "p1") => JsonSerializer.SerializeToElement(new { id, name = "Chat " + id, updatedAt = 100, projectId, privateNative = "private-native-only" });
    private static async Task<ApiFault> Fault(string code, Func<Task> action) { var error = await Assert.ThrowsAsync<ApiFault>(action); Assert.Equal(code, error.Code); return error; }
    private static void Equal(JsonElement expected, object actual, string name)
    {
        var observed = JsonSerializer.SerializeToElement(actual, ApiJson.Wire);
        Assert.True(JsonElement.DeepEquals(expected, observed), name + ":\nExpected: " + expected.GetRawText() + "\nActual: " + observed.GetRawText());
    }
    [Fact(Timeout = 30000)]
    public async Task NativeCatalogPagesMatchActualLegacyProjectsAndHistoryAdapters()
    {
        using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "catalog-cases.json"), TestContext.Current.CancellationToken));
        Assert.True(fixture.RootElement.GetArrayLength() >= 17);
        foreach (var row in fixture.RootElement.EnumerateArray())
        {
            var home = row.GetProperty("home").GetString()!; await using var peer = new CatalogPeer(new ProjectStateReader(home));
            peer.Projects = Array(row.GetProperty("projects")); peer.Threads = Array(row.GetProperty("threads"));
            peer.ProjectLoop = row.GetProperty("projectLoop").GetBoolean(); peer.MetadataLoop = row.GetProperty("metadataLoop").GetBoolean();
            peer.Roots = row.TryGetProperty("roots", out var roots) ? Array(roots) : [JsonSerializer.SerializeToElement(new { path = Path.Combine(home, "root") }), JsonSerializer.SerializeToElement(new { path = Path.Combine(home, "root") })];
            var epoch = await peer.Source.IdentityAsync(TestContext.Current.CancellationToken); peer.Observations.Rows = JsonSerializer.Deserialize<ThreadSummary[]>(row.GetProperty("observed"), ApiJson.Wire)!;
            var index = 0;
            foreach (var step in row.GetProperty("steps").EnumerateArray())
            {
                var action = step.GetProperty("action"); var kind = action.GetProperty("kind").GetString(); var cursor = action.TryGetProperty("cursor", out var token) && token.ValueKind == JsonValueKind.String ? token.GetString() : null;
                if (action.TryGetProperty("advanceMs", out var advance)) peer.Native.Clock.Now += TimeSpan.FromMilliseconds(advance.GetInt64());
                if (action.TryGetProperty("projects", out var projects)) peer.Projects = Array(projects);
                if (action.TryGetProperty("observed", out var observed)) peer.Observations.Rows = JsonSerializer.Deserialize<ThreadSummary[]>(observed, ApiJson.Wire)!;
                async Task<object> Run()
                {
                    if (kind == "projects") return await peer.Source.ProjectsAsync(epoch, cursor, action.TryGetProperty("query", out var query) ? query.GetString()! : "", TestContext.Current.CancellationToken);
                    if (kind == "creation") return await peer.Catalog.CreationProjectAsync(epoch, action.GetProperty("id").GetString()!, TestContext.Current.CancellationToken);
                    if (kind == "clear") { peer.Catalog.Invalidate(epoch); return new { cleared = true }; }
                    return await peer.Source.ThreadsAsync(epoch, cursor, action.TryGetProperty("filter", out var filter) ? JsonSerializer.Deserialize<ThreadFilter>(filter, ApiJson.Wire)! : new(), TestContext.Current.CancellationToken);
                }
                var label = row.GetProperty("name").GetString() + "/" + index++;
                if (step.TryGetProperty("error", out var error))
                {
                    var actual = await Assert.ThrowsAsync<ApiFault>(Run); Assert.True(error.GetProperty("code").GetString() == actual.Code, label + ": " + actual.Code); Assert.Equal(error.GetProperty("status").GetInt32(), actual.Status);
                }
                else if (label == "membership/3")
                {
                    // The frozen adapter emitted explicit null for an absent field and a foreign assignment.
                    // Pin both revisions and compare every other field against the unchanged oracle.
                    var expected = step.GetProperty("expected");
                    Assert.Equal("9d11f70d7155715efd4877d2", expected.GetProperty("revision").GetString());
                    var page = Assert.IsType<ThreadPage>(await Run());
                    Assert.Equal("0c23a26e6a3fdc24c76534a1", page.Revision);
                    Assert.Equal(new[] { "unknown", "remote" }, page.Recent.Where(r => !r.HasProjectId).Select(r => r.Id));
                    Equal(expected, page with
                    {
                        Revision = expected.GetProperty("revision").GetString()!,
                        Recent = page.Recent.Select(r => r.HasProjectId ? r : r with { ProjectId = null }).ToArray()
                    }, label);
                }
                else Equal(step.GetProperty("expected"), await Run(), label);
            }
            // Filtered pages now refresh visible metadata; the frozen response
            // assertions above remain exact, including unknown absent status.
            AssertMetadataOnlyCatalog(peer);
        }
    }
    [Fact(Timeout = 30000)]
    public async Task ProjectSearchCasingMatchesPinnedLegacyUnicodeIncludingContextualSigma()
    {
        using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "catalog-text-cases.json"), TestContext.Current.CancellationToken));
        Assert.True(fixture.RootElement.GetArrayLength() > 1400);
        static string Text(JsonElement value) => new(value.EnumerateArray().Select(unit => (char)unit.GetInt32()).ToArray());
        foreach (var row in fixture.RootElement.EnumerateArray()) Assert.Equal(Text(row.GetProperty("expected")), LegacyText.Lower(Text(row.GetProperty("input"))));
    }
    [Fact(Timeout = 30000)]
    public async Task CatalogHttpEnforcesAuthorizationClosedQueriesEtagsAndFreshAccountFences()
    {
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root)) { Threads = [Thread("one")] };
        await using var fixture = new ServerFixture { OverrideSource = peer.Source }; using var anonymous = fixture.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/v1/projects", TestContext.Current.CancellationToken)).StatusCode); Assert.Empty(peer.Native.Factory.Connections);
        var (phone, _) = await fixture.Phone(); using var client = phone;
        foreach (var path in new[] { "/v1/projects", "/v1/threads", "/v1/threads?projectId=p1" })
        {
            using var first = await client.GetAsync(path, TestContext.Current.CancellationToken); first.EnsureSuccessStatusCode(); var body = await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken); Assert.DoesNotContain("private-native-only", body);
            using var request = new HttpRequestMessage(HttpMethod.Get, path); request.Headers.IfNoneMatch.Add(first.Headers.ETag!);
            using var unchanged = await client.SendAsync(request, TestContext.Current.CancellationToken); Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode); Assert.Equal("", await unchanged.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
        var before = peer.Native.Requests.Count;
        foreach (var path in new[] { "/v1/projects?extra=1", "/v1/projects?q=a&q=b", "/v1/projects?Q=x", "/v1/projects?cursor=", "/v1/threads?ProjectId=p1", "/v1/threads?projectId=p1&projectless=true", "/v1/threads?projectless=false", "/v1/threads?projectId=invalid.id" }) Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(before, peer.Native.Requests.Count);
        // Even an empty304 response must reject an account switch during its final identity check.
        using var previous = await client.GetAsync("/v1/projects", TestContext.Current.CancellationToken); previous.EnsureSuccessStatusCode();
        using var held = new HttpRequestMessage(HttpMethod.Get, "/v1/projects"); held.Headers.IfNoneMatch.Add(previous.Headers.ETag!);
        var identityReads = 0; peer.Native.BeforeAccountRead = () => { if (++identityReads == 3) peer.Native.AccountId = "workspace-two"; };
        using var changed = await client.SendAsync(held, TestContext.Current.CancellationToken); Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        Assert.Equal("source_changed", (await changed.Content.ReadFromJsonAsync<ApiError>(cancellationToken: TestContext.Current.CancellationToken))!.Error); peer.Native.BeforeAccountRead = null;
        // A request admitted under a genuinely old native scope cannot read a replacement account.
        var epoch = await peer.Source.IdentityAsync(TestContext.Current.CancellationToken); peer.Native.AccountId = "workspace-three";
        await Fault("source_changed", () => peer.Source.ProjectsAsync(epoch, null, "", TestContext.Current.CancellationToken));
    }
    [Fact(Timeout = 30000)]
    public async Task CatalogCoalescesReadsAndCallerCancellationDoesNotCancelAnotherWaiter()
    {
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root)) { HoldProjects = true };
        var epoch = await peer.Source.IdentityAsync(TestContext.Current.CancellationToken); using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var canceled = peer.Source.ProjectsAsync(epoch, null, "", cancel.Token); var held = await peer.Held.Reader.ReadAsync(TestContext.Current.CancellationToken);
        var surviving = peer.Source.ProjectsAsync(epoch, null, "", TestContext.Current.CancellationToken); await cancel.CancelAsync(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
        peer.Native.Stream.Reply(held, new { data = peer.Projects, nextCursor = (string?)null });
        Assert.Single((await surviving).Projects); Assert.Equal(1, peer.Calls("project/list"));
        var repeated = await peer.Source.ProjectsAsync(epoch, null, "", TestContext.Current.CancellationToken); repeated.Projects[0] = new("tampered", "Tampered");
        Assert.Equal("p1", (await peer.Source.ProjectsAsync(epoch, null, "", TestContext.Current.CancellationToken)).Projects[0].Id);
        peer.HoldProjects = false; peer.Catalog.Invalidate(epoch);
        Assert.Single((await peer.Source.ProjectsAsync(epoch, null, "", TestContext.Current.CancellationToken)).Projects); Assert.Equal(2, peer.Calls("project/list"));
    }
    [Fact(Timeout = 30000)]
    public async Task CatalogInvalidationAndAccountChangesRejectLateReadsWithoutPoisoningNewCaches()
    {
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root)) { HoldProjects = true };
        var epoch = await peer.Source.IdentityAsync(TestContext.Current.CancellationToken); var old = peer.Source.ProjectsAsync(epoch, null, "", TestContext.Current.CancellationToken); var held = await peer.Held.Reader.ReadAsync(TestContext.Current.CancellationToken);
        peer.Catalog.Invalidate(epoch); peer.HoldProjects = false; peer.Projects = [JsonSerializer.SerializeToElement(new { id = "new", name = "Current" })];
        Assert.Equal("new", (await peer.Source.ProjectsAsync(epoch, null, "", TestContext.Current.CancellationToken)).Projects.Single().Id);
        peer.Native.Stream.Reply(held, new { data = new[] { new { id = "old", name = "Old" } }, nextCursor = (string?)null }); await Fault("source_changed", () => old);
        Assert.Equal("new", (await peer.Source.ProjectsAsync(epoch, null, "", TestContext.Current.CancellationToken)).Projects.Single().Id);
        peer.HoldMetadata = true; peer.Threads = [Thread("new-thread", "new")]; var oldList = peer.Source.ThreadsAsync(epoch, null, new("new"), TestContext.Current.CancellationToken); held = await peer.Held.Reader.ReadAsync(TestContext.Current.CancellationToken);
        peer.Native.AccountId = "workspace-two"; var nextEpoch = await peer.Source.IdentityAsync(TestContext.Current.CancellationToken); peer.HoldMetadata = false;
        var current = await peer.Source.ThreadsAsync(nextEpoch, null, new("new"), TestContext.Current.CancellationToken); Assert.Equal("new-thread", current.Recent.Single().Id);
        peer.Native.Stream.Reply(held, new { data = new[] { Thread("old-thread", "new") }, nextCursor = (string?)null }); await Fault("source_changed", () => oldList);
        Assert.Equal("new-thread", (await peer.Source.ThreadsAsync(nextEpoch, null, new("new"), TestContext.Current.CancellationToken)).Recent.Single().Id);
    }
    [Fact(Timeout = 30000)]
    public async Task ProjectAndMetadataBudgetsRejectBeforeMaterializingAnOversizedNativePage()
    {
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root)); var epoch = await peer.Source.IdentityAsync(TestContext.Current.CancellationToken);
        // One malformed tail must never be inspected after the admission budget is exhausted.
        peer.Native.ExtraSend = (stream, request) => stream.Reply(request, new { data = Enumerable.Range(0, 400).Select(index => JsonSerializer.SerializeToElement(new { id = "p" + index, name = "Project" })).Append(JsonSerializer.SerializeToElement(new { id = false })).ToArray() });
        await Fault("project_budget_exceeded", () => peer.Source.ProjectsAsync(epoch, null, "", TestContext.Current.CancellationToken));
        peer.Native.ExtraSend = (stream, request) => stream.Reply(request, request.GetProperty("method").GetString() == "project/list" ? new { data = peer.Projects } : new { data = Enumerable.Range(0, 1000).Select(index => Thread("t" + index)).Append(JsonSerializer.SerializeToElement(new { id = false })).ToArray() });
        peer.Catalog.Invalidate(epoch); await Fault("project_metadata_incomplete", () => peer.Source.ThreadsAsync(epoch, null, new("p1"), TestContext.Current.CancellationToken));
    }
    [Fact(Timeout = 30000)]
    public async Task RecentCatalogCacheIsBoundedAndRepliesAreIndependentWithoutPrivateMetadata()
    {
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root)) { Threads = [Thread("one")] }; var epoch = await peer.Source.IdentityAsync(TestContext.Current.CancellationToken);
        var first = await peer.Source.ThreadsAsync(epoch, null, new(), TestContext.Current.CancellationToken); Assert.Equal(1, peer.Calls("thread/list"));
        first.Recent[0] = first.Recent[0] with { Title = "Tampered", Additional = new() { ["injected"] = JsonSerializer.SerializeToElement(true) } };
        var again = await peer.Source.ThreadsAsync(epoch, null, new(), TestContext.Current.CancellationToken); Assert.Equal("Chat one", again.Recent.Single().Title); Assert.Null(again.Recent.Single().Additional);
        Assert.DoesNotContain("private-native-only", JsonSerializer.Serialize(again, ApiJson.Wire));
        for (var index = 1; index <= 8; index++) await peer.Source.ThreadsAsync(epoch, Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { cursor = "t:" + index, excluded = System.Array.Empty<string>() })), new(), TestContext.Current.CancellationToken);
        await peer.Source.ThreadsAsync(epoch, null, new(), TestContext.Current.CancellationToken); Assert.Equal(10, peer.Calls("thread/list"));
        peer.Native.Clock.Now += TimeSpan.FromMilliseconds(2001); await peer.Source.ThreadsAsync(epoch, null, new(), TestContext.Current.CancellationToken); Assert.Equal(11, peer.Calls("thread/list"));
    }
    [Fact(Timeout = 30000)]
    public async Task CatalogShutdownCancelsCoalescedReadsAndDoesNotWaitForAnyMutation()
    {
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root)) { HoldProjects = true }; var epoch = await peer.Source.IdentityAsync(TestContext.Current.CancellationToken);
        var read = peer.Source.ProjectsAsync(epoch, null, "", TestContext.Current.CancellationToken); await peer.Held.Reader.ReadAsync(TestContext.Current.CancellationToken);
        var first = peer.Catalog.DisposeAsync().AsTask(); var second = peer.Catalog.DisposeAsync().AsTask(); Assert.Same(first, second); await first;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read); await Fault("source_changed", () => peer.Source.ProjectsAsync(epoch, null, "", TestContext.Current.CancellationToken));
        Assert.All(peer.Native.Requests, request => Assert.Contains(request.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "project/list" }));
    }
    [Fact(Timeout = 30000)]
    public async Task NativeProjectsRemainAvailableWhenDesktopAssignmentsAreMissing()
    {
        using var directory = new TestDirectory(); var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(directory.Root);
        var file = Path.Combine(directory.Root, ".codex-global-state.json");
        var bytes = "{\"local-projects\":{}}"u8.ToArray();
        await File.WriteAllBytesAsync(file, bytes, ct);
        await using var peer = new CatalogPeer(new ProjectStateReader(directory.Root)) { Threads = [Thread("known-native-project")] };
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone(); using var client = phone;

        using var projects = await client.GetAsync("/v1/projects?q=PROJECT", ct);
        Assert.Equal(HttpStatusCode.OK, projects.StatusCode);
        var catalog = await projects.Content.ReadFromJsonAsync<ProjectPage>(cancellationToken: ct);
        Assert.NotNull(catalog);
        Assert.Equal("p1", Assert.Single(catalog.Projects).Id);
        using var unchanged = new HttpRequestMessage(HttpMethod.Get, "/v1/projects?q=PROJECT");
        unchanged.Headers.IfNoneMatch.Add(projects.Headers.ETag!);
        using var cached = await client.SendAsync(unchanged, ct);
        Assert.Equal(HttpStatusCode.NotModified, cached.StatusCode);

        var epoch = await peer.Source.IdentityAsync(ct);
        peer.Catalog.Invalidate(epoch);
        peer.HoldProjects = true;
        var projectChats = client.GetAsync("/v1/threads?projectId=p1", ct);
        var pending = await peer.Held.Reader.ReadAsync(ct);
        var projectsDuringChatRead = client.GetAsync("/v1/projects", ct);
        peer.Native.Stream.Reply(pending, new { data = peer.Projects, nextCursor = (string?)null });
        using var folder = await projectChats;
        Assert.Equal(HttpStatusCode.OK, folder.StatusCode);
        var threads = await folder.Content.ReadFromJsonAsync<ThreadPage>(cancellationToken: ct);
        Assert.NotNull(threads);
        var chat = Assert.Single(threads.Recent);
        Assert.Equal("known-native-project", chat.Id);
        Assert.Equal("p1", chat.ProjectId);
        using var visible = await projectsDuringChatRead;
        Assert.Equal(HttpStatusCode.OK, visible.StatusCode);
        Assert.Equal(2, peer.Calls("project/list"));
        Assert.Equal(1, peer.Calls("thread/list"));

        peer.HoldProjects = false;
        await Fault("projects_unavailable", () => peer.Catalog.CreationProjectAsync(epoch, "p1", ct));
        Assert.Equal(0, peer.Calls("project/read"));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(file, ct));
    }

    [Theory(Timeout = 30000)]
    [InlineData("legacy", null, true)]
    [InlineData("legacy", "unmapped-native-id", false)]
    [InlineData("unmapped-local-id", null, false)]
    [InlineData(null, null, false)]
    public async Task ProjectFolderWithoutSavedAssignmentsRequiresCompleteReconciliation(string? desktopProjectId, string? unrelatedNativeId, bool allowed)
    {
        using var directory = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var state = new CatalogState(directory.Root)
        {
            Saved = JsonSerializer.SerializeToElement(new Dictionary<string, object>
            {
                ["local-projects"] = new { },
                ["projectless-thread-ids"] = new[] { "explicit-none" },
                ["app-server-project-id-by-legacy-project-id-by-host"] = new Dictionary<string, object>
                {
                    ["local:" + directory.Root] = new { legacy = "p1" }
                }
            })
        };
        var projectHistory = new DesktopProjectHistory(new Dictionary<string, string>
        {
            ["reconciled"] = desktopProjectId ?? "legacy",
            ["explicit-none"] = "legacy"
        }) { Unavailable = desktopProjectId is null };
        await using var peer = new CatalogPeer(state, projectAssignments: projectHistory)
        {
            Threads = [Row("native-exact", "p1"), Row("native-alias", "legacy"), Row("reconciled", null),
                Row("explicit-none", "p1"), Row("unrelated", unrelatedNativeId)],
            CatalogCallerTurn = id => id == "native-exact" ? "exact-native-turn" : null
        };
        var epoch = await peer.Source.IdentityAsync(ct);

        if (allowed)
        {
            var folder = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
            Assert.Equal(new[] { "native-alias", "native-exact", "reconciled" }, folder.Recent.Select(chat => chat.Id));
            Assert.All(folder.Recent, chat => Assert.Equal("p1", chat.ProjectId));
        }
        else
        {
            await Fault("projects_unavailable", () => peer.Source.ThreadsAsync(epoch, null, new("p1"), ct));
        }
        Assert.Equal(("native-exact", "exact-native-turn"), Assert.Single(projectHistory.Callers));
        await Fault("projects_unavailable", () => peer.Source.ThreadsAsync(epoch, null, new(null, true), ct));

        static JsonElement Row(string id, string? projectId) =>
            JsonSerializer.SerializeToElement(new { id, name = id, updatedAt = 100, source = "appServer", projectId });
    }

    [Fact(Timeout = 30000)]
    public async Task MatchingDesktopProjectsAndHistoryRestoreFoldersWithIndependentNativeIds()
    {
        using var directory = new TestDirectory(); var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(directory.Root);
        var file = Path.Combine(directory.Root, ".codex-global-state.json");
        var bytes = "{\"local-projects\":{},\"projectless-thread-ids\":[\"explicit-none\"]}"u8.ToArray();
        await File.WriteAllBytesAsync(file, bytes, ct);
        var expected = Enumerable.Range(0, 11).Select(index => $"member-{index:D2}").ToArray();
        var assignments = expected.Concat(new[] { "desktop-only", "explicit-none" }).ToDictionary(id => id, _ => "desktop-project");
        assignments.Add("different-project", "desktop-project");
        var history = new DesktopProjectHistory(assignments)
        {
            Projects = [new("desktop-project", "local", "local") { Name = "Workspace" }, new("other-project", "local", "local") { Name = "Other" }]
        };
        await using var peer = new CatalogPeer(new ProjectStateReader(directory.Root), projectAssignments: history)
        {
            Projects = [JsonSerializer.SerializeToElement(new { id = "native-project", name = "Workspace" }),
                JsonSerializer.SerializeToElement(new { id = "native-other", name = "Other", metadata = new Dictionary<string, string> { ["codex.localProjectId"] = "other-project" } })],
            Threads = expected.Concat(new[] { "explicit-none", "same-directory", "different-project" }).Select(Row).ToArray(),
            CatalogCallerTurn = id => id == "member-00" ? "exact-native-turn" : null
        };
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone(); using var client = phone;
        var projects = await client.GetFromJsonAsync<ProjectPage>("/v1/projects?q=WORKSPACE", ct);
        var project = Assert.Single(projects!.Projects);
        Assert.Equal(new Project("desktop-project", "Workspace"), project);

        var folderPath = "/v1/threads?projectId=" + project.Id;
        var first = await client.GetFromJsonAsync<ThreadPage>(folderPath, ct);
        Assert.Equal(expected.Take(10), first!.Recent.Select(chat => chat.Id));
        Assert.NotNull(first.NextCursor);
        var second = await client.GetFromJsonAsync<ThreadPage>(folderPath + "&cursor=" + Uri.EscapeDataString(first.NextCursor), ct);
        Assert.Equal(expected[10], Assert.Single(second!.Recent).Id);
        Assert.Null(second.NextCursor);
        Assert.All(first.Recent.Concat(second.Recent), chat => { Assert.Equal(project.Id, chat.ProjectId); Assert.Equal(project.Name, chat.Project); });
        var other = await client.GetFromJsonAsync<ThreadPage>("/v1/threads?projectId=other-project", ct);
        Assert.Equal("different-project", Assert.Single(other!.Recent).Id);
        using var stale = await client.GetAsync("/v1/threads?projectId=native-project", ct);
        Assert.Equal(HttpStatusCode.NotFound, stale.StatusCode);
        Assert.Equal(("member-00", "exact-native-turn"), Assert.Single(history.Callers));
        var epoch = await peer.Source.IdentityAsync(ct);
        await Fault("desktop_project_changed", () => peer.Catalog.CreationProjectAsync(epoch, project.Id, ct));
        Assert.Equal(0, peer.Calls("project/read"));
        Assert.Equal(2, history.Callers.Count);

        peer.Projects[0] = JsonSerializer.SerializeToElement(new { id = "native-project", name = "Workspace", metadata = new Dictionary<string, string> { ["codex.localProjectId"] = project.Id } });
        peer.Catalog.Invalidate(epoch);
        var migrated = await client.GetFromJsonAsync<ProjectPage>("/v1/projects?q=WORKSPACE", ct);
        Assert.Equal(project, Assert.Single(migrated!.Projects));
        Assert.Equal(projects.Revision, migrated.Revision);
        var afterMigration = await client.GetFromJsonAsync<ThreadPage>(folderPath, ct);
        Assert.Equal(first.Recent.Select(chat => chat.Id), afterMigration!.Recent.Select(chat => chat.Id));
        var creation = await peer.Catalog.CreationProjectAsync(epoch, project.Id, ct);
        Assert.Equal(project, creation.Project);
        Assert.Equal("native-project", creation.NativeProjectId);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(file, ct));

        static JsonElement Row(string id) => JsonSerializer.SerializeToElement(new
        {
            id, name = id, source = "appServer", updatedAt = 100, projectId = id == "different-project" ? "native-other" : null, cwd = Path.GetTempPath()
        });
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecentAndPriorityUseTheSameProjectIdentityAsNamedFoldersWithoutSavedAssignments(bool desktopUnavailable)
    {
        using var directory = new TestDirectory(); var ct = TestContext.Current.CancellationToken;
        var state = new CatalogState(directory.Root)
        {
            Saved = JsonSerializer.SerializeToElement(new Dictionary<string, object>
            {
                ["local-projects"] = new { },
                ["projectless-thread-ids"] = new[] { "explicit-none" }
            })
        };
        var history = new DesktopProjectHistory(new Dictionary<string, string>
        {
            ["assigned"] = "desktop",
            ["desktop-only"] = "unlinked",
            ["recent-native"] = "unlinked",
            ["explicit-none"] = "desktop"
        })
        {
            Unavailable = desktopUnavailable,
            Projects = [new("desktop", "local", "local") { Name = "Desktop title" },
                new("unlinked", "local", "local") { Name = "Desktop-only title" }]
        };
        await using var peer = new CatalogPeer(state, projectAssignments: history)
        {
            Projects = [JsonSerializer.SerializeToElement(new { id = "native", name = "Native title",
                metadata = new Dictionary<string, string> { ["codex.localProjectId"] = "desktop" } })],
            Threads = [Row("active-native", "native", "active"), Row("recent-native", "native"),
                Row("assigned"), Row("desktop-only"), Row("explicit-none", "native"), Row("same-directory")],
            Loaded = ["active-native"],
            CatalogCallerTurn = id => id == "active-native" ? "active-turn" : null
        };
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone(); using var client = phone;

        var page = await client.GetFromJsonAsync<ThreadPage>("/v1/threads", ct);
        Assert.NotNull(page);
        Assert.Equal(1, peer.Calls("thread/list"));
        var active = Assert.Single(page.Priority);
        Assert.Equal("active-native", active.Id);
        var recent = page.Recent.ToDictionary(row => row.Id);
        var projects = await client.GetFromJsonAsync<ProjectPage>("/v1/projects", ct);
        Assert.NotNull(projects);
        var project = Assert.Single(projects.Projects, row => row.Id == (desktopUnavailable ? "native" : "desktop"));
        AssertProject(active, project);
        AssertProject(recent["recent-native"], project);
        Assert.False(recent["same-directory"].HasProjectId);
        Assert.Null(recent["same-directory"].Project);
        Assert.True(recent["explicit-none"].HasProjectId);
        Assert.Null(recent["explicit-none"].ProjectId);
        Assert.Null(recent["explicit-none"].Project);

        if (desktopUnavailable)
        {
            Assert.False(recent["assigned"].HasProjectId);
            Assert.False(recent["desktop-only"].HasProjectId);
        }
        else
        {
            AssertProject(recent["assigned"], project);
            var folder = await client.GetFromJsonAsync<ThreadPage>("/v1/threads?projectId=" + project.Id, ct);
            Assert.NotNull(folder);
            Assert.Equal(new[] { "active-native", "assigned", "recent-native" }, folder.Recent.Select(row => row.Id));
            Assert.All(folder.Recent, row => AssertProject(row, project));
            var unlinked = Assert.Single(projects.Projects, row => row.Id == "unlinked");
            AssertProject(recent["desktop-only"], unlinked);
            var unlinkedFolder = await client.GetFromJsonAsync<ThreadPage>("/v1/threads?projectId=" + unlinked.Id, ct);
            Assert.Equal("desktop-only", Assert.Single(unlinkedFolder!.Recent).Id);
        }
        Assert.Equal(("active-native", "active-turn"), Assert.Single(history.Callers));

        static void AssertProject(ThreadSummary row, Project expected)
        {
            Assert.True(row.HasProjectId);
            Assert.Equal(expected.Id, row.ProjectId);
            Assert.Equal(expected.Name, row.Project);
        }

        static JsonElement Row(string id, string? projectId = null, string phase = "idle") =>
            JsonSerializer.SerializeToElement(new { id, name = id, updatedAt = 100, source = "appServer",
                projectId, cwd = Path.GetTempPath(), status = new { type = phase } });
    }

    [Fact(Timeout = 30000)]
    public async Task CatalogFailureCachesExpireWithoutHidingReadableRecentChats()
    {
        using var directory = new TestDirectory(); var state = new CatalogState(directory.Root); var valid = state.Saved; state.Saved = JsonSerializer.SerializeToElement(new { });
        await using var peer = new CatalogPeer(state) { Threads = [Thread("one")] }; var ct = TestContext.Current.CancellationToken; var epoch = await peer.Source.IdentityAsync(ct);
        await Fault("projects_unavailable", () => peer.Source.ProjectsAsync(epoch, null, "", ct)); state.Saved = valid;
        await Fault("projects_unavailable", () => peer.Source.ProjectsAsync(epoch, null, "", ct)); Assert.Equal(0, peer.Calls("project/list"));
        var recent = await peer.Source.ThreadsAsync(epoch, null, new(), ct); Assert.Equal("one", recent.Recent.Single().Id); Assert.False(recent.Recent[0].HasProjectId);
        peer.Native.Clock.Now += TimeSpan.FromMilliseconds(30001); Assert.Single((await peer.Source.ProjectsAsync(epoch, null, "", ct)).Projects);
        peer.MetadataLoop = true; await Fault("project_metadata_incomplete", () => peer.Source.ThreadsAsync(epoch, null, new("p1"), ct)); var calls = peer.Calls("thread/list"); peer.MetadataLoop = false;
        await Fault("project_metadata_incomplete", () => peer.Source.ThreadsAsync(epoch, null, new("p1"), ct)); Assert.Equal(calls, peer.Calls("thread/list"));
        peer.Native.Clock.Now += TimeSpan.FromMilliseconds(30001); Assert.Equal("one", (await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct)).Recent.Single().Id);
    }
    [Fact(Timeout = 30000)]
    public async Task FilteredSnapshotsAreBoundedAndMetadataByteBudgetDoesNotReturnAPartialList()
    {
        using var directory = new TestDirectory(); await using var peer = new CatalogPeer(new CatalogState(directory.Root)); var ct = TestContext.Current.CancellationToken;
        peer.Projects = Enumerable.Range(0, 17).Select(index => JsonSerializer.SerializeToElement(new { id = "p" + index, name = "Project" })).ToArray();
        peer.Threads = Enumerable.Range(0, 17).SelectMany(index => Enumerable.Range(0, 11).Select(item => Thread("p" + index + "_" + item, "p" + index))).ToArray();
        var epoch = await peer.Source.IdentityAsync(ct); var first = await peer.Source.ThreadsAsync(epoch, null, new("p0"), ct); Assert.NotNull(first.NextCursor);
        for (var index = 1; index < 17; index++) await peer.Source.ThreadsAsync(epoch, null, new("p" + index), ct);
        await Fault("project_snapshot_expired", () => peer.Source.ThreadsAsync(epoch, first.NextCursor, new("p0"), ct));
        peer.Catalog.Invalidate(epoch); peer.Threads = [JsonSerializer.SerializeToElement(new { id = "one", name = "Title", updatedAt = 1, projectId = "p0", privateNative = new string('x', 8 * 1024 * 1024) })];
        await Fault("project_metadata_incomplete", () => peer.Source.ThreadsAsync(epoch, null, new("p0"), ct));
        peer.Catalog.Invalidate(epoch); peer.Threads = [Thread("ok", "p0")]; Assert.Equal("ok", (await peer.Source.ThreadsAsync(epoch, null, new("p0"), ct)).Recent.Single().Id);
    }
    [Fact(Timeout = 30000)]
    public async Task PendingCatalogQueriesHaveBoundedAdmissionAndReadOnlyProfileAccess()
    {
        using var directory = new TestDirectory(); var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(directory.Root);
        var file = Path.Combine(directory.Root, ".codex-global-state.json"); var bytes = "{\"local-projects\":{},\"thread-project-assignments\":{}}"u8.ToArray(); await File.WriteAllBytesAsync(file, bytes, ct);
        await using var peer = new CatalogPeer(new ProjectStateReader(directory.Root)) { Threads = [Thread("one")] }; var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Source.ThreadsAsync(epoch, null, new(), ct); Assert.Equal(bytes, await File.ReadAllBytesAsync(file, ct));
        peer.Catalog.Invalidate(epoch); peer.HoldProjects = true;
        var pending = new List<Task<ThreadPage>>();
        for (var index = 0; index < 8; index++) pending.Add(peer.Source.ThreadsAsync(epoch, index == 0 ? null : Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { cursor = "t:" + index, excluded = System.Array.Empty<string>() })), new(), ct));
        var held = await peer.Held.Reader.ReadAsync(ct);
        await Fault("source_busy", () => peer.Source.ThreadsAsync(epoch, Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { cursor = "t:9", excluded = System.Array.Empty<string>() })), new(), ct));
        peer.Native.Stream.Reply(held, new { data = peer.Projects, nextCursor = (string?)null }); await Task.WhenAll(pending);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(file, ct)); Assert.Equal(2, peer.Calls("project/list"));
    }
}
