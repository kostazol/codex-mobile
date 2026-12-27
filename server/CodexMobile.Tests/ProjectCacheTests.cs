using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Codex.Chats;
using Xunit;

namespace CodexMobile.Tests;

public sealed class ProjectCacheTests
{
    private static JsonElement Row(string id = "target") => JsonSerializer.SerializeToElement(new
        { id, name = id, updatedAt = 120, source = "appServer", projectId = (string?)null });

    private sealed class History : IDesktopThreadActivityTool
    {
        public bool Offline, Delayed, Unknown;
        public string? Assignment = "p1";
        public int Reads;
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<string?> PhaseAsync(string threadId, string turnId, CancellationToken ct) => throw new NotSupportedException();
        public async Task<DesktopProjectSnapshot> ProjectHistoryAsync(string threadId, string turnId, CancellationToken ct)
        {
            Interlocked.Increment(ref Reads);
            var project = Assignment;
            Started.TrySetResult();
            if (Delayed) await Release.Task.WaitAsync(ct);
            if (Offline) throw new ApiFault(503, "desktop_projects_unavailable", "Offline");
            if (Unknown) return new([], new Dictionary<string, string>()) { Unknown = new HashSet<string> { "target" } };
            if (project is null) return new([], new Dictionary<string, string>()) { Projectless = new HashSet<string> { "target" } };
            return new([], new Dictionary<string, string> { ["target"] = project });
        }
    }

    private static CatalogPeer Make(string root, IDesktopThreadActivityTool history, Action? notify = null, string host = "server") =>
        new(new CatalogState(root), projectAssignments: history, cache: new(new(root), () => new(1, host, "epoch"),
            "shared", notify ?? (() => { }), () => { }))
        {
            Threads = [Row()], CatalogCallerTurn = id => id + "-turn",
            Projects = [JsonSerializer.SerializeToElement(new { id = "p1", name = "One" }),
                JsonSerializer.SerializeToElement(new { id = "p2", name = "Two" })]
        };

    private static async Task<ThreadSummary> Read(CatalogPeer peer)
    {
        var epoch = await peer.Source.IdentityAsync(TestContext.Current.CancellationToken);
        return Assert.Single((await peer.Source.ThreadsAsync(epoch, null, new(), TestContext.Current.CancellationToken)).Recent);
    }

    [Fact(Timeout = 15000)]
    public async Task NewMissPrecedesConfirmedRowsWithinExactReadBudget()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var history = new NativeCatalogTests.DesktopProjectHistory(new Dictionary<string, string>
            { ["a"] = "p1", ["b"] = "p1", ["c"] = "p1", ["target"] = "p1" });
        await using var peer = Make(root.Root, history);
        var epoch = await peer.Source.IdentityAsync(ct);
        peer.Catalog.ObserveCatalog(epoch);
        peer.Threads = [Row("a"), Row("b"), Row("c")];
        Assert.All((await peer.Source.ThreadsAsync(epoch, null, new(), ct)).Recent, row => Assert.Equal("p1", row.ProjectId));
        peer.Native.Clock.Now += TimeSpan.FromSeconds(16);
        history.IncompleteHistory = true;
        peer.Threads = [.. peer.Threads, Row()];
        var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Equal("p1", Assert.Single(page.Recent, row => row.Id == "target").ProjectId);
        Assert.Contains(("target", "target-turn"), history.AssignmentCallers);
        Assert.InRange(history.AssignmentCallers.Count, 1, 3);
    }

    [Fact(Timeout = 15000)]
    public async Task DelayedNativeListCannotRestoreAnArchivedMembership()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        await using var peer = Make(root.Root, new History { Offline = true });
        var epoch = await peer.Source.IdentityAsync(ct);
        var pending = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = peer.Native.ExtraSend!;
        peer.Native.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() == "thread/list" &&
                request.GetProperty("params").GetProperty("limit").GetInt32() == 10) pending.TrySetResult(request.Clone());
            else send(stream, request);
        };
        var old = peer.Source.ThreadsAsync(epoch, null, new(), ct);
        var request = await pending.Task.WaitAsync(ct);
        peer.Catalog.ForgetArchived(epoch, "target");
        peer.Native.ExtraSend = send;
        peer.Native.Stream.Reply(request, new { data = new[] { new { id = "target", source = "appServer", name = "old",
            updatedAt = 123, projectId = "p1" } }, nextCursor = (string?)null });
        await Assert.ThrowsAsync<ApiFault>(() => old);
        Assert.Null((await Read(peer)).Project);
    }

    private static CatalogState NoAssignments(string home) => new(home)
    {
        Saved = JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["local-projects"] = new { } })
    };

    [Theory(Timeout = 15000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnresolvedDesktopEvidenceCannotAppearInProjectlessSearch(bool unknown)
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var history = new History { Assignment = "unmapped", Unknown = unknown };
        await using var peer = new CatalogPeer(NoAssignments(root.Root), projectAssignments: history)
            { Threads = [Row()], CatalogCallerTurn = id => id + "-turn" };
        var epoch = await peer.Source.IdentityAsync(ct);
        var search = await peer.Source.SearchThreadsAsync(epoch, "device", null, new(null, true), "target", ct);
        Assert.Empty(search.Recent);
        Assert.Equal("incomplete", search.SearchCoverage);
    }

    [Fact(Timeout = 15000)]
    public async Task BackgroundPollingWithoutATableDoesNotScanDesktop()
    {
        using var root = new TestDirectory();
        var history = new History();
        await using var peer = new CatalogPeer(NoAssignments(root.Root), projectAssignments: history,
            cache: new(new(root.Root), () => new(1, "server", "epoch"), "shared", () => { }, () => { }))
            { Threads = [Row()], CatalogCallerTurn = id => id + "-turn" };
        var epoch = await peer.Source.IdentityAsync(TestContext.Current.CancellationToken);
        Assert.Null((await Read(peer)).Project);
        Assert.Equal(0, history.Reads);
        peer.Native.Clock.Now += TimeSpan.FromSeconds(3);
        peer.Catalog.ObserveCatalog(epoch);
        Assert.Equal("p1", (await Read(peer)).ProjectId);
        peer.Native.Clock.Now += TimeSpan.FromSeconds(90);
        await Read(peer);
        Assert.Equal(1, history.Reads);
    }

    [Fact(Timeout = 15000)]
    public async Task ProfileChangeRetiresInFlightDesktopHistoryEvenWithinTheSameAccount()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var history = new History { Delayed = true };
        var state = NoAssignments(root.Root);
        await using var peer = new CatalogPeer(state, projectAssignments: history)
            { Threads = [Row()], CatalogCallerTurn = id => id + "-turn" };
        var epoch = await peer.Source.IdentityAsync(ct);
        var old = peer.Source.ProjectsAsync(epoch, null, "", ct);
        try
        {
            await history.Started.Task.WaitAsync(ct);
            state.Saved = new CatalogState(root.Root).Saved;
            peer.Native.Clock.Now += TimeSpan.FromSeconds(31);
            await Assert.ThrowsAsync<ApiFault>(() => peer.Source.ProjectsAsync(epoch, null, "", ct));
            history.Assignment = null;
        }
        finally { history.Release.TrySetResult(); }
        await Assert.ThrowsAsync<ApiFault>(() => old);
        var current = await Read(peer);
        Assert.True(current.HasProjectId);
        Assert.Null(current.ProjectId);
        Assert.Equal(2, history.Reads);
    }

    private sealed class PartialHistory(bool missing, bool delayed = false) : IDesktopThreadActivityTool
    {
        public int FullReads;
        public int TargetedReads;
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<string?> PhaseAsync(string threadId, string turnId, CancellationToken ct) => throw new NotSupportedException();
        public async Task<DesktopProjectSnapshot> ProjectHistoryForAsync(string threadId, string turnId, IReadOnlySet<string> wanted,
            int maxPages, CancellationToken ct)
        {
            Assert.Equal("target", Assert.Single(wanted));
            TargetedReads++;
            var assignments = new Dictionary<string, string>();
            if (!missing) assignments["target"] = delayed ? "p2" : "p1";
            Started.TrySetResult();
            if (delayed) await Release.Task.WaitAsync(ct);
            return new([], assignments) { Complete = false };
        }
        public Task<DesktopProjectSnapshot> ProjectHistoryAsync(string threadId, string turnId, CancellationToken ct)
        {
            FullReads++;
            return Task.FromResult(new DesktopProjectSnapshot([], new Dictionary<string, string> { ["target"] = "p1", ["other"] = "p1" }));
        }
    }

    [Fact(Timeout = 15000)]
    public async Task LateTitleSearchCannotReplaceNewerFullDesktopMembership()
    {
        var ct = TestContext.Current.CancellationToken;
        using var root = new TestDirectory();
        var history = new PartialHistory(false, delayed: true);
        await using var peer = Make(root.Root, history);
        var epoch = await peer.Source.IdentityAsync(ct);
        var pending = peer.Source.SearchThreadsAsync(epoch, "device", null, new(), "target", ct);
        await history.Started.Task.WaitAsync(ct);
        try
        {
            var fresh = await peer.Source.SearchThreadsAsync(epoch, "device", null, new("p1"), "One", ct);
            Assert.Equal("p1", Assert.Single(fresh.Recent).ProjectId);
        }
        finally { history.Release.TrySetResult(); }
        Assert.Equal("p1", Assert.Single((await pending).Recent).ProjectId);
        var again = await peer.Source.SearchThreadsAsync(epoch, "device", null, new(), "target", ct);
        Assert.Equal("p1", Assert.Single(again.Recent).ProjectId);
        Assert.Equal(1, history.TargetedReads);
    }

    [Theory(Timeout = 15000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ColdTitleSearchStopsAtExactDesktopEvidenceWithoutPublishingAPartialFolder(bool missing)
    {
        var ct = TestContext.Current.CancellationToken;
        using var root = new TestDirectory();
        var history = new PartialHistory(missing);
        await using var peer = Make(root.Root, history);
        peer.Threads = [Row(), Row("other")];
        var epoch = await peer.Source.IdentityAsync(ct);
        var result = await peer.Source.SearchThreadsAsync(epoch, "device", null, new("p1"), "target", ct);
        Assert.Equal(1, history.TargetedReads);
        Assert.Equal(0, history.FullReads);
        if (missing)
        {
            Assert.Empty(result.Recent);
            Assert.Equal("incomplete", result.SearchCoverage);
        }
        else
        {
            Assert.Equal("target", Assert.Single(result.Recent).Id);
            Assert.Equal("complete", result.SearchCoverage);
            await peer.Source.SearchThreadsAsync(epoch, "device", null, new("p1"), "target", ct);
            Assert.Equal(1, history.TargetedReads);
        }
        var folder = await peer.Source.SearchThreadsAsync(epoch, "device", null, new("p1"), "One", ct);
        Assert.Equal(1, history.FullReads);
        Assert.Equal(new[] { "target", "other" }, folder.Recent.Select(row => row.Id));
        Assert.Equal("complete", folder.SearchCoverage);
    }

    [Fact(Timeout = 15000)]
    public async Task SearchDoesNotRescanDesktopForUnrelatedRowsWhenTheTitleHasVerifiedMembership()
    {
        var ct = TestContext.Current.CancellationToken;
        using var root = new TestDirectory();
        var history = new NativeCatalogTests.DesktopProjectHistory(new Dictionary<string, string> { ["target"] = "p1" })
            { IncompleteHistory = true };
        await using var peer = Make(root.Root, history);
        var epoch = await peer.Source.IdentityAsync(ct);
        peer.Catalog.ObserveCatalog(epoch);
        Assert.Equal("p1", (await Read(peer)).ProjectId);
        peer.Native.Clock.Now += TimeSpan.FromSeconds(16);
        peer.Threads = [Row(), Row("unrelated")];
        var reads = history.Callers.Count;
        var result = await peer.Source.SearchThreadsAsync(epoch, "device", null, new("p1"), "target", ct);
        Assert.Equal("target", Assert.Single(result.Recent).Id);
        Assert.Equal("complete", result.SearchCoverage);
        Assert.Equal(reads, history.Callers.Count);
        var byName = await peer.Source.SearchThreadsAsync(epoch, "device", null, new("p1"), "One", ct);
        Assert.Equal("incomplete", byName.SearchCoverage);
        Assert.True(history.Callers.Count > reads);
    }

    [Fact(Timeout = 15000)]
    public async Task WarmRowsAvoidDesktopAndOrdinaryPageInvalidationPreservesMembership()
    {
        using var root = new TestDirectory();
        var history = new History();
        await using var peer = Make(root.Root, history);
        var epoch = await peer.Source.IdentityAsync(TestContext.Current.CancellationToken);
        for (var i = 0; i < 100; i++)
        {
            peer.Catalog.Invalidate(epoch, refreshProjects: false);
            var page = await peer.Source.ThreadsAsync(epoch, null, new(), TestContext.Current.CancellationToken);
            Assert.Equal("p1", Assert.Single(page.Recent).ProjectId);
        }
        Assert.Equal(1, history.Reads);
    }

    [Fact(Timeout = 15000)]
    public async Task RestartCanShowLabelDuringAnOutageButCannotAuthorizeCreationOrLeakToAnotherHost()
    {
        using var root = new TestDirectory();
        await using (var first = Make(root.Root, new History())) Assert.Equal("p1", (await Read(first)).ProjectId);
        await using (var next = Make(root.Root, new History { Offline = true }))
        {
            var row = await Read(next);
            Assert.Equal("One", row.Project);
            Assert.False(row.HasProjectId);
            Assert.False(JsonSerializer.SerializeToElement(row, ApiJson.Wire).TryGetProperty("projectId", out _));
            var epoch = await next.Source.IdentityAsync(TestContext.Current.CancellationToken);
            var scope = next.Native.Context.Capture(epoch);
            await Assert.ThrowsAsync<ApiFault>(() => next.Catalog.RequireProjectlessAsync(scope, "target", Row(), TestContext.Current.CancellationToken));
            var project = await next.Catalog.CreationProjectAsync(epoch, "p1", TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<ApiFault>(() => next.Catalog.RequireCreationProjectAsync(scope, project, "target", Row(), TestContext.Current.CancellationToken));
            Assert.Equal(0, next.Calls("thread/start"));
            next.Native.AccountId = "other-workspace";
            Assert.Null((await Read(next)).Project);
        }
        await using var other = Make(root.Root, new History { Offline = true }, host: "other");
        Assert.Null((await Read(other)).Project);
    }

    [Fact(Timeout = 15000)]
    public async Task PendingRefreshDoesNotBlockStaleDisplayOrTurnItIntoProjectless()
    {
        using var root = new TestDirectory();
        var history = new History { Offline = true, Delayed = true };
        await using (var first = Make(root.Root, new History())) Assert.Equal("p1", (await Read(first)).ProjectId);
        await using var peer = Make(root.Root, history);
        try
        {
            var page = await Read(peer);
            await history.Started.Task.WaitAsync(TestContext.Current.CancellationToken);
            Assert.Equal("One", page.Project);
            Assert.False(page.HasProjectId);
            Assert.Equal(1, history.Reads);
        }
        finally { history.Release.TrySetResult(); }
        var epoch = await peer.Source.IdentityAsync(TestContext.Current.CancellationToken);
        var failure = await Assert.ThrowsAsync<ApiFault>(() => peer.Source.ThreadsAsync(epoch, null, new(null, true), TestContext.Current.CancellationToken));
        Assert.Equal("projects_unavailable", failure.Code);
        var search = await peer.Source.SearchThreadsAsync(epoch, "device", null, new(null, true), "target", TestContext.Current.CancellationToken);
        Assert.Empty(search.Recent);
        Assert.Equal("incomplete", search.SearchCoverage);
    }

    [Fact(Timeout = 15000)]
    public async Task ExactEvidenceIsConsistentAcrossRecentFoldersAndSearch()
    {
        using var root = new TestDirectory();
        var history = new NativeCatalogTests.DesktopProjectHistory(new Dictionary<string, string> { ["target"] = "p1" })
            { IncompleteHistory = true };
        await using var peer = Make(root.Root, history);
        Assert.Equal("p1", (await Read(peer)).ProjectId);
        var epoch = await peer.Source.IdentityAsync(TestContext.Current.CancellationToken);
        Assert.Equal("target", Assert.Single((await peer.Source.ThreadsAsync(epoch, null, new("p1"), TestContext.Current.CancellationToken)).Recent).Id);
        Assert.Empty((await peer.Source.ThreadsAsync(epoch, null, new(null, true), TestContext.Current.CancellationToken)).Recent);
        Assert.Empty((await peer.Source.SearchThreadsAsync(epoch, "device", null, new(null, true), "target", TestContext.Current.CancellationToken)).Recent);
        Assert.Equal("p1", Assert.Single((await peer.Source.SearchThreadsAsync(epoch, "device", null, new("p1"), "target", TestContext.Current.CancellationToken)).Recent).ProjectId);
    }

    [Fact(Timeout = 15000)]
    public async Task ExplicitDesktopNullAndUnknownHaveDistinctWireShapes()
    {
        using var root = new TestDirectory();
        await using var peer = Make(root.Root, new History { Assignment = null });
        peer.Threads = [Row(), JsonSerializer.SerializeToElement(new { id = "unknown", name = "Unknown", updatedAt = 1, source = "cli" })];
        var epoch = await peer.Source.IdentityAsync(TestContext.Current.CancellationToken);
        var page = await peer.Source.ThreadsAsync(epoch, null, new(), TestContext.Current.CancellationToken);
        var rows = JsonSerializer.SerializeToElement(page.Recent, ApiJson.Wire);
        Assert.Equal(JsonValueKind.Null, rows[0].GetProperty("projectId").ValueKind);
        Assert.False(rows[1].TryGetProperty("projectId", out _));
        Assert.Equal("target", Assert.Single((await peer.Source.ThreadsAsync(epoch, null, new(null, true), TestContext.Current.CancellationToken)).Recent).Id);
    }

    [Fact(Timeout = 15000)]
    public async Task ConfirmedArchiveEvictsTheRowAcrossRestarts()
    {
        using var root = new TestDirectory();
        await using (var first = Make(root.Root, new History()))
        {
            Assert.Equal("p1", (await Read(first)).ProjectId);
            first.Threads = [];
            var epoch = await first.Source.IdentityAsync(TestContext.Current.CancellationToken);
            first.Catalog.ForgetArchived(epoch, "target");
            Assert.Empty((await first.Source.ThreadsAsync(epoch, null, new(), TestContext.Current.CancellationToken)).Recent);
        }
        await using var restored = Make(root.Root, new History { Offline = true });
        Assert.Null((await Read(restored)).Project);
    }

    [Fact(Timeout = 15000)]
    public async Task ChangesRefreshProjectNameAndMembershipAndRetireDeletedRows()
    {
        using var root = new TestDirectory();
        var history = new History();
        var signals = Channel.CreateUnbounded<bool>();
        await using var peer = Make(root.Root, history, () => signals.Writer.TryWrite(true));
        Assert.Equal("One", (await Read(peer)).Project);
        async Task Signal(string method, object parameters)
        {
            while (signals.Reader.TryRead(out _)) { }
            peer.Native.Stream.Feed(JsonSerializer.Serialize(new { method, @params = parameters }));
            await signals.Reader.ReadAsync(TestContext.Current.CancellationToken);
        }
        peer.Projects[0] = JsonSerializer.SerializeToElement(new { id = "p1", name = "Renamed" });
        await Signal("project/changed", new { projectId = "p1", changeType = "updated" });
        Assert.Equal("Renamed", (await Read(peer)).Project);
        history.Assignment = "p2";
        await Signal("thread/project/updated", new { threadId = "target", projectId = "p2" });
        Assert.Equal("Two", (await Read(peer)).Project);
        history.Assignment = null;
        await Signal("thread/project/updated", new { threadId = "target", projectId = (string?)null });
        var none = await Read(peer);
        Assert.True(none.HasProjectId); Assert.Null(none.Project);
        var epoch = await peer.Source.IdentityAsync(TestContext.Current.CancellationToken);
        peer.Threads = [];
        await Signal("thread/archived", new { threadId = "target" });
        Assert.Empty((await peer.Source.ThreadsAsync(epoch, null, new(), TestContext.Current.CancellationToken)).Recent);
        peer.Threads = [Row()]; history.Assignment = "p1";
        await Signal("thread/unarchived", new { threadId = "target" });
        Assert.Equal("Renamed", (await Read(peer)).Project);
        peer.Threads = [];
        await Signal("thread/deleted", new { threadId = "target" });
        Assert.Empty((await peer.Source.ThreadsAsync(epoch, null, new(), TestContext.Current.CancellationToken)).Recent);
    }

    [Fact(Timeout = 15000)]
    public async Task RevertRetainsDisplayEvidenceAndDeletingTheProjectRemovesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        using var root = new TestDirectory();
        var signals = Channel.CreateUnbounded<bool>();
        var history = new History();
        await using var peer = Make(root.Root, history, () => signals.Writer.TryWrite(true));
        Assert.Equal("p1", (await Read(peer)).ProjectId);
        while (signals.Reader.TryRead(out _)) { }
        peer.CatalogCallerTurn = _ => null;
        peer.Native.Stream.Feed("""{"method":"thread/reverted","params":{"threadId":"target"}}""");
        await signals.Reader.ReadAsync(ct);
        var reverted = await Read(peer);
        Assert.Equal("One", reverted.Project);
        Assert.False(reverted.HasProjectId);
        peer.Projects = [peer.Projects[1]];
        peer.Native.Stream.Feed("""{"method":"project/changed","params":{"projectId":"p1","changeType":"deleted"}}""");
        await signals.Reader.ReadAsync(ct);
        Assert.Null((await Read(peer)).Project);
    }

    [Fact(Timeout = 15000)]
    public async Task MissedArchiveIsReconciledByExactNativeIdsAndCannotReturnFromDisk()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        await using (var original = Make(root.Root, new History())) Assert.Equal("One", (await Read(original)).Project);
        await using (var next = Make(root.Root, new History { Offline = true }))
        {
            next.Threads = [];
            var epoch = await next.Source.IdentityAsync(ct);
            await next.Source.ProjectsAsync(epoch, null, "", ct);
            Assert.Empty((await next.Source.LookupAsync(epoch, ["target"], ct)).Recent);
        }
        await using var restored = Make(root.Root, new History { Offline = true });
        Assert.Null((await Read(restored)).Project);
    }

    [Fact(Timeout = 15000)]
    public async Task LateDesktopReplyCannotUndoAConcurrentMove()
    {
        using var root = new TestDirectory();
        var history = new History { Delayed = true };
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var peer = Make(root.Root, history, () => changed.TrySetResult());
        var old = Read(peer);
        await history.Started.Task.WaitAsync(TestContext.Current.CancellationToken);
        history.Assignment = "p2";
        peer.Native.Stream.Feed("""{"method":"thread/project/updated","params":{"threadId":"target","projectId":"p2"}}""");
        await changed.Task.WaitAsync(TestContext.Current.CancellationToken);
        history.Release.TrySetResult();
        await Assert.ThrowsAsync<ApiFault>(() => old);
        Assert.Equal("p2", (await Read(peer)).ProjectId);
    }

    [Fact(Timeout = 15000)]
    public async Task HttpLookupRestrictsIdsAndRequiresACompleteNativeResponse()
    {
        using var root = new TestDirectory();
        await using var peer = Make(root.Root, new History());
        peer.Threads = [Row(), Row("hidden")];
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone(); using var client = phone;
        const string url = "/v1/threads/lookup?ids=";
        foreach (var invalid in new[] { "", "target,target", "a,b!", "a&ids=b", "a&cursor=x", string.Join(",", Enumerable.Range(1, 51)) })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(url + invalid, TestContext.Current.CancellationToken)).StatusCode);
        var page = await client.GetFromJsonAsync<ThreadPage>(url + "target,missing", TestContext.Current.CancellationToken);
        Assert.Equal("p1", Assert.Single(page!.Recent).ProjectId);
        Assert.Empty(page.Priority);
        Assert.Null(page.NextCursor);
        var input = peer.Native.Requests.Last(q => q.GetProperty("method").GetString() == "thread/list").GetProperty("params");
        // A visible chat must survive exact lookup even if its creator account changed.
        Assert.False(input.GetProperty("currentAccountOnly").GetBoolean());
        Assert.False(input.GetProperty("archived").GetBoolean());
        peer.MetadataLoop = true;
        Assert.Equal(HttpStatusCode.BadGateway, (await client.GetAsync(url + "target", TestContext.Current.CancellationToken)).StatusCode);
    }
}
