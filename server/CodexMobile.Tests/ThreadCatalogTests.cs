using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Catalog;
using Xunit;

namespace CodexMobile.Tests;

public sealed class ThreadCatalogTests
{
    private static JsonElement Thread(string id, string? project = "p1", int time = 100, string? name = null) =>
        JsonSerializer.SerializeToElement(new { id, source = "appServer", name = name ?? id, projectId = project, updatedAt = time, createdAt = 1 });

    private static CatalogPeer Create(string root, Action? changed = null, bool shared = false) =>
        new(new CatalogState(root), shared ? rpc => new SessionThreadObservations(rpc) : null,
            cache: new(new(root), () => new(1, "server", "epoch"), "shared",
            changed ?? (() => { }), () => { }) { EnableCatalog = true })
        { Threads = [Thread("target", time: 200), Thread("second", null)] };

    [Theory]
    [InlineData("workspace", false, false)]
    [InlineData(null, false, true)]
    [InlineData(null, true, true)]
    [InlineData("workspace", true, true)]
    public void CatalogScopeSurvivesBackgroundRefresh(string? account, bool localProvider, bool restricted)
    {
        var scope = new NativeReadScope("epoch", account, 1, 1) { VerifiedLocalCodexLb = localProvider };
        Assert.Equal(restricted, scope.LimitCatalogToCurrentAccount);
        Assert.Equal(restricted, scope.AsBackground().LimitCatalogToCurrentAccount);
    }

    [Fact(Timeout = 15000)]
    public async Task FolderReadsOnlyActiveAccountMetadata()
    {
        using var root = new TestDirectory();
        await using var peer = Create(root.Root);
        var ct = TestContext.Current.CancellationToken;
        var epoch = await peer.Source.IdentityAsync(ct);
        var folder = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        Assert.Equal("target", Assert.Single(folder.Recent).Id);
        Assert.All(peer.Native.Requests.Where(r => r.GetProperty("method").GetString() == "thread/list"), r =>
        {
            var input = r.GetProperty("params");
            // Folder navigation follows the local App Server's visible history across sign-ins.
            Assert.False(input.GetProperty("currentAccountOnly").GetBoolean());
            Assert.False(input.GetProperty("archived").GetBoolean());
        });
    }

    [Fact(Timeout = 15000)]
    public async Task SharedCatalogReadsEachPhaseOncePerPageAndRefreshesItForTheNextFolder()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        await using var peer = Create(root.Root, shared: true);
        peer.Threads = Enumerable.Range(0, 11).Select(i => Thread($"chat-{i}", time: 200 - i)).ToArray();
        peer.Loaded = ["chat-0", "chat-1", "chat-2"];
        var running = "chat-1";
        peer.Native.ThreadForId = id => JsonSerializer.SerializeToElement(new
        {
            id, source = "appServer", name = id, updatedAt = 200,
            status = new { type = id == running ? "active" : id == "chat-2" ? "notLoaded" : "idle", activeFlags = new[] { "waitingOnApproval" } }
        });
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        await peer.Native.PublishUsageAsync(JsonSerializer.SerializeToElement(new
        {
            modelContextWindow = 200000, last = new { totalTokens = 42000 }
        }), "chat-0");
        var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Equal("current", page.CatalogState);
        var priority = Assert.Single(page.Priority);
        Assert.Equal(("chat-1", "waiting"), (priority.Id, priority.Phase));
        Assert.Equal(peer.Threads.Where((_, i) => i != 1).Select(row => row.GetProperty("id").GetString()!), page.Recent.Select(row => row.Id));
        Assert.Equal("idle", page.Recent[0].Phase);
        Assert.Equal("unknown", page.Recent[1].Phase);
        Assert.Equal(11, peer.Calls("thread/read"));
        Assert.Equal(page.Recent.Select(row => (row.Id, row.Phase)), peer.Native.Observations.Observed().Select(row => (row.Id, row.Phase)));

        running = "chat-0";
        var folder = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        Assert.Empty(folder.Priority);
        Assert.Equal(10, folder.Recent.Length);
        Assert.Equal("waiting", folder.Recent[0].Phase);
        Assert.Equal("idle", folder.Recent[1].Phase);
        Assert.Equal(21, peer.Calls("thread/read"));
        var current = Assert.Single(peer.Native.Observations.Observed(), row => row.Id == "chat-0");
        Assert.Equal("waiting", current.Phase);
        var version = peer.Native.Context.Capture(epoch).Version;
        Assert.Equal(42000L, (await peer.Native.Observations.ContextAsync(current, version, ct))?.TotalTokens);
    }

    [Fact(Timeout = 15000)]
    public async Task ConcurrentFoldersShareMetadataCapacityWithoutDroppingVisiblePhases()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        await using var peer = Create(root.Root, shared: true);
        var projects = Enumerable.Range(1, 6).Select(i => $"p{i}").ToArray();
        peer.Projects = projects.Select(id => JsonSerializer.SerializeToElement(new { id, name = id })).ToArray();
        peer.Threads = projects.SelectMany(id => Enumerable.Range(0, 10).Select(i => Thread($"{id}-{i}", id, 100 - i))).ToArray();
        static JsonElement Idle(string id) => JsonSerializer.SerializeToElement(new { id, status = new { type = "idle" } });
        peer.Native.ThreadForId = Idle;
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);

        peer.Native.HoldThreads = true;
        var pages = projects.Select(id => peer.Source.ThreadsAsync(epoch, null, new(id), ct)).ToArray();
        var pending = new List<JsonElement>();
        for (var i = 0; i < 8; i++) pending.Add(await peer.Native.HeldThreads.Reader.ReadAsync(ct));
        Assert.Equal(epoch, await peer.Source.IdentityAsync(ct));
        Assert.Equal(8, peer.Calls("thread/read"));
        peer.Native.HoldThreads = false;
        foreach (var request in pending)
            peer.Native.Stream.Reply(request, new { thread = Idle(request.GetProperty("params").GetProperty("threadId").GetString()!) });
        var result = await Task.WhenAll(pages);
        Assert.All(result, page =>
        {
            Assert.Equal(10, page.Recent.Length);
            Assert.All(page.Recent, row => Assert.Equal("idle", row.Phase));
        });
        Assert.Equal(60, peer.Calls("thread/read"));
    }

    [Fact(Timeout = 15000)]
    public async Task FullGenerationPinsOlderRowsAndDoesNotReadTheCatalogPerFolder()
    {
        using var root = new TestDirectory();
        await using var peer = Create(root.Root);
        peer.Threads = Enumerable.Range(0, 1101).Select(i => Thread($"chat-{i}", time: 2000 - i)).ToArray();
        var ct = TestContext.Current.CancellationToken;
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        var count = peer.Calls("thread/list");
        Assert.Equal(12, count);
        var page = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        Assert.Equal("current", page.CatalogState);
        Assert.Equal(10, page.Recent.Length);
        Assert.NotNull(page.NextCursor);
        var general = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        peer.Native.Clock.Now += TimeSpan.FromSeconds(75);
        var again = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        Assert.Equal(page.Revision, again.Revision);
        Assert.NotEqual(page.NextCursor, again.NextCursor);
        var older = await peer.Source.ThreadsAsync(epoch, page.NextCursor, new("p1"), ct);
        Assert.Equal("chat-10", older.Recent[0].Id);
        Assert.Equal(count, peer.Calls("thread/list"));
        peer.Threads[^1] = Thread("chat-1100", time: 900, name: "Changed behind the first page");
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        Assert.NotEqual(general.Revision, (await peer.Source.ThreadsAsync(epoch, null, new(), ct)).Revision);
        var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Source.ThreadsAsync(epoch, page.NextCursor, new("p1"), ct));
        Assert.Equal("project_snapshot_expired", error.Code);
        Assert.Equal(409, error.Status);
    }

    [Fact(Timeout = 20000)]
    public async Task TargetedEventsHandleCreationRenameMoveArchiveRestoreAndDeletion()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var signals = Channel.CreateUnbounded<bool>();
        await using var peer = Create(root.Root, () => signals.Writer.TryWrite(true));
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        async Task Changed(string method, object args, string? title, string? membership)
        {
            while (signals.Reader.TryRead(out _)) { }
            peer.Native.Stream.Feed(JsonSerializer.Serialize(new { method, @params = args }));
            while (await signals.Reader.ReadAsync(ct))
            {
                try
                {
                    var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
                    if (page.CatalogState != "current") continue;
                    var item = page.Recent.SingleOrDefault(r => r.Id == "created");
                    if (item?.Title == title && item?.ProjectId == membership) return;
                }
                catch (ApiFault e) when (e.Status == 409) { }
            }
        }
        var id = new { threadId = "created" };
        peer.Threads = [Thread("created"), .. peer.Threads];
        await Changed("thread/started", new { thread = new { id = "created" } }, "created", "p1");
        peer.Threads[0] = Thread("created", name: "Renamed");
        await Changed("thread/name/updated", id, "Renamed", "p1");
        Assert.Equal(1, peer.Native.Requests.Count(r => r.GetProperty("method").GetString() == "thread/list" &&
            !r.GetProperty("params").TryGetProperty("includedThreadIds", out _)));
        peer.Threads[0] = Thread("created", null);
        await Changed("thread/project/updated", id, "created", null);
        Assert.Contains((await peer.Source.ThreadsAsync(epoch, null, new(null, true), ct)).Recent, t => t.Id == "created");
        peer.Threads = peer.Threads[1..];
        await Changed("thread/archived", id, null, null);
        peer.Threads = [Thread("created"), .. peer.Threads];
        await Changed("thread/unarchived", id, "created", "p1");
        peer.Threads = peer.Threads[1..];
        await Changed("thread/deleted", id, null, null);
    }

    [Theory(Timeout = 15000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActiveHeadRechecksATurnThatStartedBeforeItsCatalogRowWasVisible(bool failedProbe)
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var signals = Channel.CreateUnbounded<bool>();
        await using var peer = Create(root.Root, () => signals.Writer.TryWrite(true), shared: true);
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        async Task InvalidateHeadAsync()
        {
            // Unrelated activity clears the page cache after the worker finishes
            // the preceding batch, without asking it for any metadata.
            while (signals.Reader.TryRead(out _)) { }
            peer.Native.Stream.Feed("""{"method":"thread/status/changed","params":{"threadId":"target"}}""");
            await signals.Reader.ReadAsync(ct);
        }

        peer.HoldMetadata = true;
        peer.Native.Stream.Feed("""{"method":"turn/started","params":{"threadId":"late"}}""");
        var early = await peer.Held.Reader.ReadAsync(ct);
        peer.Native.Stream.Reply(early, new { data = Array.Empty<object>(), nextCursor = (string?)null });
        await InvalidateHeadAsync();
        peer.Loaded = ["late", "unlisted", "child", "archived", "temporary", "idle"];
        peer.Native.ThreadForId = id => JsonSerializer.SerializeToElement(new
        {
            id, name = id, updatedAt = 300,
            source = id == "child" ? (object)new { subAgent = new { } } : "appServer",
            archived = id == "archived", ephemeral = id == "temporary",
            status = new
            {
                type = id is "target" or "second" or "idle" ? "idle" : "active",
                activeFlags = id == "unlisted" ? new[] { "waitingOnApproval" } : Array.Empty<string>()
            }
        });

        var first = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Empty(first.Priority);
        var probe = await peer.Held.Reader.ReadAsync(ct);
        var input = probe.GetProperty("params");
        Assert.Equal(new[] { "late", "unlisted" }, input.GetProperty("includedThreadIds").EnumerateArray()
            .Select(value => value.GetString()!).Order(StringComparer.Ordinal));
        Assert.Equal(peer.Native.Context.Capture(epoch).LimitCatalogToCurrentAccount, input.GetProperty("currentAccountOnly").GetBoolean());
        Assert.False(input.GetProperty("archived").GetBoolean());
        Assert.True(input.GetProperty("useStateDbOnly").GetBoolean());
        peer.Native.Stream.Reply(probe, new { data = Array.Empty<object>(), nextCursor = failedProbe ? "" : null });
        await InvalidateHeadAsync();
        var attempts = peer.Calls("thread/list");
        var unchanged = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Empty(unchanged.Priority);
        Assert.Equal("current", unchanged.CatalogState);
        await InvalidateHeadAsync();
        Assert.Equal(attempts, peer.Calls("thread/list"));

        peer.Native.Clock.Now += TimeSpan.FromSeconds(3);
        var late = Thread("late", time: 300);
        peer.Threads = [late, .. peer.Threads];
        Assert.Empty((await peer.Source.ThreadsAsync(epoch, null, new(), ct)).Priority);
        var retry = await peer.Held.Reader.ReadAsync(ct);
        peer.HoldMetadata = false;
        peer.Native.Stream.Reply(retry, new { data = new[] { late }, nextCursor = (string?)null });
        await signals.Reader.ReadAsync(ct);
        var recovered = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        var active = Assert.Single(recovered.Priority);
        Assert.Equal(("late", "running", "p1"), (active.Id, active.Phase, active.ProjectId));
        Assert.Equal(new[] { "target", "second" }, recovered.Recent.Select(row => row.Id));
        Assert.NotEqual(first.Revision, recovered.Revision);
        Assert.Equal(attempts + 1, peer.Calls("thread/list"));

        // A persistent unlisted session backs off without delaying a fresh ID.
        peer.Native.Clock.Now += TimeSpan.FromSeconds(3);
        peer.HoldMetadata = true;
        peer.Loaded = [.. peer.Loaded, "another"];
        await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        var next = await peer.Held.Reader.ReadAsync(ct);
        Assert.Equal("another", Assert.Single(next.GetProperty("params").GetProperty("includedThreadIds").EnumerateArray()).GetString());
        peer.Native.Stream.Reply(next, new { data = Array.Empty<object>(), nextCursor = (string?)null });
    }

    [Fact(Timeout = 15000)]
    public async Task FailedScanKeepsTheLastCompleteGenerationAndDoesNotDeleteRows()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        await using var peer = Create(root.Root);
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        var current = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        peer.MetadataLoop = true;
        await Assert.ThrowsAsync<ApiFault>(() => peer.Catalog.SynchronizeCatalogAsync(epoch, ct));
        var prior = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        Assert.Equal("refreshing", prior.CatalogState);
        Assert.NotEqual(prior.Revision, current.Revision);
        Assert.Equal("target", Assert.Single(prior.Recent).Id);
        peer.MetadataLoop = false;
        peer.Threads = [Thread("second", null)];
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        var corrected = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        Assert.Equal("current", corrected.CatalogState);
        Assert.Empty(corrected.Recent);
    }

    [Fact(Timeout = 15000)]
    public async Task OrdinaryEventsRespectFailedScanDelayAndRecoveryCoversEveryChangedThread()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var signals = Channel.CreateUnbounded<bool>();
        await using var peer = Create(root.Root, () => signals.Writer.TryWrite(true));
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        peer.MetadataLoop = true;
        await Assert.ThrowsAsync<ApiFault>(() => peer.Catalog.SynchronizeCatalogAsync(epoch, ct));
        var attempts = peer.Calls("thread/list");
        peer.MetadataLoop = false;
        peer.Threads = [Thread("target", name: "After failure"), Thread("second", null, name: "Also changed")];
        void Notify(string method, string id) =>
            peer.Native.Stream.Feed(JsonSerializer.Serialize(new { method, @params = new { threadId = id } }));
        while (signals.Reader.TryRead(out _)) { }
        peer.Native.Clock.Now += TimeSpan.FromSeconds(29);
        Notify("thread/name/updated", "target");
        Notify("turn/completed", "second");
        // Wait for two sequential activity notifications. The second runs after
        // the worker finishes the batch containing the ordinary changes.
        for (var i = 0; i < 2; i++)
        {
            Notify("thread/queue/changed", "target");
            await signals.Reader.ReadAsync(ct);
        }
        Assert.Equal(attempts, peer.Calls("thread/list"));
        peer.Native.Clock.Now += TimeSpan.FromSeconds(1);
        Notify("thread/name/updated", "target");
        while (await signals.Reader.ReadAsync(ct))
        {
            var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
            if (page.CatalogState != "current") continue;
            Assert.Contains(page.Recent, row => row.Id == "target" && row.Title == "After failure");
            Assert.Contains(page.Recent, row => row.Id == "second" && row.Title == "Also changed");
            Assert.Equal(attempts + 1, peer.Calls("thread/list"));
            break;
        }
    }

    [Fact(Timeout = 15000)]
    public async Task RestartChecksTheSavedHeadAgainstTheCurrentAccountBeforeServingIt()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        await using (var first = Create(root.Root))
        {
            var initial = await first.Source.IdentityAsync(ct);
            await first.Catalog.SynchronizeCatalogAsync(initial, ct);
        }
        await using var peer = Create(root.Root);
        peer.Threads = [Thread("second", null, name: "Renamed offline"), Thread("new")];
        var epoch = await peer.Source.IdentityAsync(ct);
        var send = peer.Native.ExtraSend!;
        peer.Native.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() == "thread/list" &&
                !request.GetProperty("params").TryGetProperty("includedThreadIds", out _))
                peer.Held.Writer.TryWrite(request);
            else send(stream, request);
        };
        var loading = peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        var pending = await peer.Held.Reader.ReadAsync(ct);
        try
        {
            var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
            Assert.Equal("refreshing", page.CatalogState);
            Assert.Equal("Renamed offline", Assert.Single(page.Recent).Title);
        }
        finally { peer.Native.Stream.Reply(pending, new { data = peer.Threads, nextCursor = (string?)null }); }
        await loading;
        var complete = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Equal("current", complete.CatalogState);
        Assert.Equal(new[] { "new", "second" }, complete.Recent.Select(row => row.Id));
    }

    [Fact(Timeout = 15000)]
    public async Task ExactLookupCorrectsASilentMoveWithoutWaitingForTheNextScan()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var signals = Channel.CreateUnbounded<bool>();
        await using var peer = Create(root.Root, () => signals.Writer.TryWrite(true));
        peer.Projects = [.. peer.Projects, JsonSerializer.SerializeToElement(new { id = "p2", name = "Two" })];
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        await signals.Reader.ReadAsync(ct);
        peer.Threads[0] = Thread("target", "p2", time: 200);
        Assert.Equal("p2", Assert.Single((await peer.Source.LookupAsync(epoch, ["target"], ct)).Recent).ProjectId);
        await signals.Reader.ReadAsync(ct);
        Assert.Empty((await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct)).Recent);
        Assert.Equal("target", Assert.Single((await peer.Source.ThreadsAsync(epoch, null, new("p2"), ct)).Recent).Id);
    }

    [Fact(Timeout = 15000)]
    public async Task BadCursorsCannotSwitchFoldersOrLoopPastExhaustion()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        await using var peer = Create(root.Root);
        peer.Threads = Enumerable.Range(0, 30).Select(i => Thread($"chat-{i}", i < 12 ? "p1" : null)).ToArray();
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        var invalid = await Assert.ThrowsAsync<ApiFault>(() => peer.Source.ThreadsAsync(epoch, "!", new("p1"), ct));
        Assert.Equal("invalid_cursor", invalid.Code);
        var first = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        var wrong = await Assert.ThrowsAsync<ApiFault>(() => peer.Source.ThreadsAsync(epoch, first.NextCursor, new(null, true), ct));
        Assert.Equal("project_snapshot_expired", wrong.Code);
        peer.Native.Clock.Now += TimeSpan.FromMinutes(6);
        var old = await Assert.ThrowsAsync<ApiFault>(() => peer.Source.ThreadsAsync(epoch, first.NextCursor, new("p1"), ct));
        Assert.Equal("project_snapshot_expired", old.Code);
    }

    [Fact(Timeout = 15000)]
    public async Task OverlappingArchivesCannotRepublishAnInvalidatedChat()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var signals = Channel.CreateUnbounded<bool>();
        await using var peer = Create(root.Root, () => signals.Writer.TryWrite(true));
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        peer.HoldMetadata = true;
        peer.Threads = [Thread("second", null)];
        peer.Native.Stream.Feed("""{"method":"thread/archived","params":{"threadId":"target"}}""");
        var pending = await peer.Held.Reader.ReadAsync(ct);
        peer.Threads = [];
        peer.HoldMetadata = false;
        peer.Native.Stream.Feed("""{"method":"thread/deleted","params":{"threadId":"second"}}""");
        peer.Native.Stream.Reply(pending, new { data = Array.Empty<object>(), nextCursor = (string?)null });
        while (await signals.Reader.ReadAsync(ct))
        {
            try
            {
                var response = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
                if (response.CatalogState != "current") continue;
                Assert.Empty(response.Recent);
                return;
            }
            catch (ApiFault e) when (e.Status == 409) { }
        }
    }
}
