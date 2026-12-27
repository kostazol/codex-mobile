using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Persistence;
using Xunit;

namespace CodexMobile.Tests;

public sealed partial class NativeCatalogTests
{
    private static ProjectCacheSettings SearchCache(string root) =>
        new(new(root), () => new(1, "server", "epoch"), "shared", () => { }, () => { }) { EnableCatalog = true };

    private static JsonElement SearchRow(string id, int updated, string? name = null, string? project = "p1", bool active = false) =>
        JsonSerializer.SerializeToElement(new { id, source = "appServer", name = name ?? id, projectId = project,
            updatedAt = updated, createdAt = 1, status = new { type = active ? "active" : "idle" } });

    [Theory(Timeout = 15000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThreadSearchCatalogColdPriorityConfirmsOnlyExtraIdsAgainstTheActiveAccount(bool enabled)
    {
        var ct = TestContext.Current.CancellationToken;
        using var root = new TestDirectory();
        var desktop = new SeparateDesktop { ActiveIds = ["external", "other-external"], Phase = _ => "running" };
        static JsonElement External(string id) => JsonSerializer.SerializeToElement(new { id, source = "appServer",
            name = "match", projectId = "p1", updatedAt = 2, createdAt = 1, status = new { type = "notLoaded" } });
        await using var peer = new CatalogPeer(new CatalogState(root.Root), desktop: desktop,
            cache: SearchCache(root.Root) with { EnableCatalog = enabled })
        {
            Threads = [SearchRow("listed", 201, "match", active: true),
                .. Enumerable.Range(0, 99).Select(i => SearchRow($"row-{i}", 200 - i)),
                SearchRow("older", 3, "match", active: true), External("external")],
            Loaded = ["listed", "older", "other-loaded"]
        };
        // Direct reads remain possible for IDs omitted by the local App Server's list.
        var read = peer.Native.ThreadForId!;
        peer.Native.ThreadForId = id => id switch
        {
            "other-loaded" => SearchRow(id, 4, "match", active: true),
            "other-external" => External(id),
            _ => read(id)
        };
        var epoch = await peer.Source.IdentityAsync(ct);
        var page = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new(), "match", ct);
        Assert.Null(page.CatalogState);
        Assert.Empty(page.Recent);
        Assert.Equal(new[] { "listed", "older", "external" }, page.Priority.Select(row => row.Id));
        var lookups = peer.Native.Requests.Where(r => r.GetProperty("method").GetString() == "thread/list")
            .Select(r => r.GetProperty("params")).Where(p => p.TryGetProperty("includedThreadIds", out _)).ToArray();
        Assert.All(lookups, input =>
        {
            // Priority needs native list visibility, regardless of the creator account.
            Assert.False(input.GetProperty("currentAccountOnly").GetBoolean());
            Assert.False(input.GetProperty("archived").GetBoolean());
            Assert.True(input.GetProperty("useStateDbOnly").GetBoolean());
        });
        var ids = lookups.SelectMany(input => input.GetProperty("includedThreadIds").EnumerateArray())
            .Select(id => id.GetString()!).Order(StringComparer.Ordinal);
        Assert.Equal(new[] { "external", "older", "other-external", "other-loaded" }, ids);
        AssertMetadataOnlyCatalog(peer);
    }

    [Theory(Timeout = 15000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DirectRecentPageRetiresItsCursorAndVerifiesLoadedRowsOnLoginChange(bool indexed)
    {
        var ct = TestContext.Current.CancellationToken;
        using var root = new TestDirectory();
        await using var peer = new CatalogPeer(new CatalogState(root.Root),
            cache: SearchCache(root.Root) with { EnableCatalog = indexed })
        {
            Threads = Enumerable.Range(0, 15).Select(i => SearchRow($"row-{i}", 20 - i)).ToArray()
        };
        var epoch = await peer.Source.IdentityAsync(ct);
        var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.NotNull(page.NextCursor);
        Assert.Equal(5, (await peer.Source.ThreadsAsync(epoch, page.NextCursor, new(), ct)).Recent.Length);
        var legacy = CatalogCodec.Encode(new { cursor = "t:10", excluded = System.Array.Empty<string>() });
        await Fault("project_snapshot_expired", () => peer.Source.ThreadsAsync(epoch, legacy, new(), ct));
        peer.Native.AccountId = "new-login";
        var next = await peer.Source.IdentityAsync(ct);
        Assert.NotEqual(epoch, next);
        var calls = peer.Calls("thread/list");
        await Fault("project_snapshot_expired", () => peer.Source.ThreadsAsync(next, page.NextCursor, new(), ct));
        Assert.Equal(calls, peer.Calls("thread/list"));
        peer.Loaded = ["removed"];
        peer.Native.ThreadForId = id => SearchRow(id, 22, active: true);
        Assert.Empty((await peer.Source.ThreadsAsync(next, null, new(), ct)).Priority);
    }

    [Theory(Timeout = 15000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThreadSearchCatalogKeepsOnlySourceVisiblePcHistoryAfterAccountSwitch(bool indexed)
    {
        var ct = TestContext.Current.CancellationToken;
        using var root = new TestDirectory();
        await using var peer = new CatalogPeer(new CatalogState(root.Root),
            cache: SearchCache(root.Root) with { EnableCatalog = indexed })
        {
            Threads = [SearchRow("removed", 3), SearchRow("working", 2, active: true), SearchRow("past", 1)],
            Loaded = ["working"]
        };
        var first = await peer.Source.IdentityAsync(ct);
        if (indexed) await peer.Catalog.SynchronizeCatalogAsync(first, ct);
        var original = await peer.Source.ThreadsAsync(first, null, new(), ct);
        Assert.Equal(new[] { "removed", "past" }, original.Recent.Select(row => row.Id));
        Assert.Equal("working", Assert.Single(original.Priority).Id);

        // All chats were created under the first login. Only two remain listed on this PC.
        peer.Threads = peer.Threads[1..];
        var send = peer.Native.ExtraSend!;
        peer.Native.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() == "thread/list" &&
                request.GetProperty("params").GetProperty("currentAccountOnly").GetBoolean())
                stream.Reply(request, new { data = System.Array.Empty<object>(), nextCursor = (string?)null });
            else send(stream, request);
        };
        peer.Native.AccountId = "workspace-two";
        var next = await peer.Source.IdentityAsync(ct);
        Assert.NotEqual(first, next);
        await Fault("source_changed", () => peer.Source.ThreadsAsync(first, null, new(), ct));
        if (indexed) await peer.Catalog.SynchronizeCatalogAsync(next, ct);

        var page = await peer.Source.ThreadsAsync(next, null, new(), ct);
        Assert.Equal("past", Assert.Single(page.Recent).Id);
        Assert.Equal("working", Assert.Single(page.Priority).Id);
        var folder = await peer.Source.ThreadsAsync(next, null, new("p1"), ct);
        Assert.Equal(new[] { "working", "past" }, folder.Recent.Select(row => row.Id));
        var match = await peer.Source.SearchThreadsAsync(next, "phone", null, new("p1"), "past", ct);
        Assert.Equal("past", Assert.Single(match.Recent).Id);
        var lookup = await peer.Source.LookupAsync(next, ["past", "removed"], ct);
        Assert.Equal("past", Assert.Single(lookup.Recent).Id);
        AssertMetadataOnlyCatalog(peer);
    }

    [Fact(Timeout = 15000)]
    public async Task ThreadSearchCatalogFindsOldFullNamesAndKeepsLivePriorityWithoutScanningAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        using var root = new TestDirectory();
        await using var peer = new CatalogPeer(new CatalogState(root.Root), cache: SearchCache(root.Root))
        {
            Threads = [.. Enumerable.Range(0, 123).Select(i => SearchRow($"row-{i}", 200 - i)),
                SearchRow("old", 2, new string('x', 170) + "Скрытый хвост", active: true)],
            Loaded = ["old", "row-1", "row-2"]
        };
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        var pages = peer.Calls("thread/list");
        var projects = peer.Calls("project/list");
        var reads = peer.Calls("thread/read");
        var title = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new(), "СКРЫТЫЙ", ct);
        Assert.Equal("current", title.CatalogState);
        Assert.Equal("complete", title.SearchCoverage);
        Assert.Equal("old", Assert.Single(title.Priority).Id);
        Assert.Empty(title.Recent);
        Assert.Equal(reads + 1, peer.Calls("thread/read"));

        peer.Observations.Rows = [new("row-122", "queued", 78, "idle", true, null)];
        var first = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new("p1"), "ω", ct);
        Assert.Equal("partial", first.SearchCoverage);
        Assert.Equal(new[] { "row-122", "old" }, first.Priority.Select(row => row.Id));
        Assert.True(first.Priority[0].Queued);
        Assert.Equal(Enumerable.Range(0, 8).Select(i => $"row-{i}"), first.Recent.Select(row => row.Id));
        var loaded = peer.Calls("thread/loaded/list");
        peer.Loaded = [];
        peer.Observations.Rows = [];
        var second = await peer.Source.SearchThreadsAsync(epoch, "phone", first.NextCursor, new("p1"), "Ω", ct);
        Assert.Empty(second.Priority);
        Assert.Equal(Enumerable.Range(8, 10).Select(i => $"row-{i}"), second.Recent.Select(row => row.Id));
        var replay = await peer.Source.SearchThreadsAsync(epoch, "phone", first.NextCursor, new("p1"), "Ω", ct);
        Assert.Equal(second.Revision, replay.Revision);
        await Fault("thread_search_expired", () => peer.Source.SearchThreadsAsync(epoch, "other", second.NextCursor, new("p1"), "Ω", ct));
        Assert.Equal(loaded, peer.Calls("thread/loaded/list"));
        Assert.Equal(pages, peer.Calls("thread/list"));
        Assert.Equal(projects, peer.Calls("project/list"));
        AssertMetadataOnlyCatalog(peer);
    }

    [Fact(Timeout = 15000)]
    public async Task ThreadSearchCatalogConfirmsExternalActivityBeforePromotingAnOlderResult()
    {
        var ct = TestContext.Current.CancellationToken;
        using var root = new TestDirectory();
        var desktop = new SeparateDesktop { ActiveIds = ["running"] };
        await using var peer = new CatalogPeer(new CatalogState(root.Root), desktop: desktop, cache: SearchCache(root.Root))
        {
            Threads = [.. Enumerable.Range(0, 12).Select(i => SearchRow($"match-{i}", 100 - i)),
                JsonSerializer.SerializeToElement(new { id = "running", source = "appServer", name = "match", updatedAt = 50,
                    createdAt = 1, projectId = "p1", status = new { type = "notLoaded" } })]
        };
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        var pages = peer.Calls("thread/list");
        var active = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new(), "match", ct);
        Assert.Equal("running", Assert.Single(active.Priority).Id);
        Assert.Contains("running", desktop.Read);
        desktop.Phase = _ => "idle";
        var settled = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new(), "match", ct);
        Assert.Empty(settled.Priority);
        Assert.Equal(pages, peer.Calls("thread/list"));
        AssertMetadataOnlyCatalog(peer);
    }

    [Fact(Timeout = 15000)]
    public async Task ThreadSearchCatalogPreservesColdPagingAndMarksTheLastSnapshotDuringRefresh()
    {
        var ct = TestContext.Current.CancellationToken;
        using var root = new TestDirectory();
        await using var peer = new CatalogPeer(new CatalogState(root.Root), cache: SearchCache(root.Root))
        {
            Threads = Enumerable.Range(0, 11).Select(i => SearchRow($"match-{i}", 100 - i)).ToArray()
        };
        var epoch = await peer.Source.IdentityAsync(ct);
        var cold = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new(), "match", ct);
        Assert.Null(cold.CatalogState);
        Assert.NotNull(cold.NextCursor);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        var last = await peer.Source.SearchThreadsAsync(epoch, "phone", cold.NextCursor, new(), "match", ct);
        Assert.Null(last.CatalogState);
        Assert.Equal("match-10", Assert.Single(last.Recent).Id);

        peer.HoldMetadata = true;
        var update = peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        var request = await peer.Held.Reader.ReadAsync(ct);
        ThreadPage during;
        try
        {
            during = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new(), "match-10", ct);
            Assert.Equal("refreshing", during.CatalogState);
            Assert.Equal("incomplete", during.SearchCoverage);
            Assert.Equal("match-10", Assert.Single(during.Recent).Id);
            Assert.Null(during.NextCursor);
        }
        finally
        {
            peer.HoldMetadata = false;
            peer.Native.Stream.Reply(request, new { data = peer.Threads, nextCursor = (string?)null });
            await update;
        }
        var fresh = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new(), "match-10", ct);
        Assert.Equal("current", fresh.CatalogState);
        Assert.Equal("complete", fresh.SearchCoverage);
        Assert.NotEqual(during.Revision, fresh.Revision);
    }

    [Fact(Timeout = 15000)]
    public async Task ThreadSearchCatalogBindsTheCursorAndItsReplayToOneVersion()
    {
        var ct = TestContext.Current.CancellationToken;
        using var root = new TestDirectory();
        await using var peer = new CatalogPeer(new CatalogState(root.Root), cache: SearchCache(root.Root))
        {
            Threads = Enumerable.Range(0, 25).Select(i => SearchRow($"match-{i}", 100 - i)).ToArray()
        };
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        var first = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new(), "match", ct);
        Assert.Equal("current", first.CatalogState);
        Assert.NotNull(first.NextCursor);
        var second = await peer.Source.SearchThreadsAsync(epoch, "phone", first.NextCursor, new(), "match", ct);
        Assert.NotNull(second.NextCursor);
        peer.Threads = [SearchRow("match-new", 110), .. peer.Threads.Skip(1)];
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        await Fault("thread_search_expired", () => peer.Source.SearchThreadsAsync(epoch, "phone", first.NextCursor, new(), "match", ct));
        await Fault("thread_search_expired", () => peer.Source.SearchThreadsAsync(epoch, "phone", second.NextCursor, new(), "match", ct));
        var current = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new(), "match", ct);
        Assert.Equal("match-new", current.Recent[0].Id);
    }

    [Fact(Timeout = 15000)]
    public async Task ThreadSearchCatalogDistinguishesUnresolvedAndExplicitlyProjectlessChats()
    {
        var ct = TestContext.Current.CancellationToken;
        using var root = new TestDirectory();
        var state = new CatalogState(root.Root)
        {
            Saved = JsonSerializer.SerializeToElement(new Dictionary<string, object>
            {
                ["local-projects"] = new { }, ["thread-project-assignments"] = new { }, ["projectless-thread-ids"] = new[] { "none" }
            })
        };
        await using var peer = new CatalogPeer(state, cache: SearchCache(root.Root))
        {
            Threads = [SearchRow("named", 103, "known"), SearchRow("none", 102, "target", null),
                JsonSerializer.SerializeToElement(new { id = "unresolved", name = "target", source = "cli", updatedAt = 101, createdAt = 1 })]
        };
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        var page = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new(null, true), "target", ct);
        Assert.Equal("current", page.CatalogState);
        Assert.Equal("incomplete", page.SearchCoverage);
        Assert.Null(page.NextCursor);
        var none = Assert.Single(page.Recent);
        Assert.Equal("none", none.Id);
        Assert.True(none.HasProjectId);
        Assert.Null(none.ProjectId);
        var named = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new("p1"), "known", ct);
        Assert.Equal("complete", named.SearchCoverage);
        Assert.Equal("named", Assert.Single(named.Recent).Id);
        var project = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new(), "project", ct);
        Assert.Equal("incomplete", project.SearchCoverage);
        Assert.Equal("named", Assert.Single(project.Recent).Id);
        await Fault("project_unavailable", () => peer.Source.SearchThreadsAsync(epoch, "phone", null, new("removed"), "target", ct));
    }

    [Theory(Timeout = 15000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ThreadSearchCatalogUsesOnlyVerifiedScheduledLabelsAndReportsMissingCoverage(bool available)
    {
        var ct = TestContext.Current.CancellationToken;
        using var root = new TestDirectory();
        using var db = available ? DesktopAutomationStoreTests.Create(root.Root, true) : null;
        if (db is not null) DesktopAutomationStoreTests.Execute(db, """
            INSERT INTO automations(id) VALUES('daily');
            INSERT INTO automation_runs(thread_id, automation_id, created_at) VALUES('run', 'daily', 1797000000000);
            """);
        var state = new CatalogState(root.Root);
        await using var peer = new CatalogPeer(state) { Threads = [SearchRow("run", 120), SearchRow("other", 110)] };
        var native = peer.Native;
        var scheduler = new NativeScheduledTasks(native.Context, new DesktopAutomationStore(root.Root),
            new ManualAutomationRuns(new PrivateDocuments(Path.Combine(root.Root, "manual"))),
            new DesktopProjectTools(new FixtureDesktopFactory()), native.Clock, state);
        await using var catalog = new NativeCatalog(native.Context, native.Observations, native.Clock, state,
            projectCache: SearchCache(root.Root)) { Scheduler = scheduler };
        var epoch = await peer.Source.IdentityAsync(ct);
        await catalog.SynchronizeCatalogAsync(epoch, ct);
        var pages = peer.Calls("thread/list");
        if (db is not null) DesktopAutomationStoreTests.Execute(db, "UPDATE automations SET name='renamed'");
        var matches = await catalog.SearchThreadsAsync(epoch, "phone", null, new(), "LOCAL SCHEDULE", ct);
        Assert.Equal("current", matches.CatalogState);
        Assert.Equal(available ? "complete" : "incomplete", matches.SearchCoverage);
        if (available) Assert.Equal("run", Assert.Single(matches.Recent).Id);
        else Assert.Empty(matches.Recent);
        Assert.Equal(pages, peer.Calls("thread/list"));
    }

    [Fact(Timeout = 30000)]
    public async Task ThreadSearchUsesIndexedInteractiveDefaultsAndDoesNotWaitForOlderPagesAfterAMatch()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        await using var peer = new CatalogPeer(new CatalogState(directory.Root))
        {
            Threads = [Thread("needle-one"), .. Enumerable.Range(1, 99).Select(i => Thread($"other-{i}")), Thread("needle-two")]
        };
        var send = peer.Native.ExtraSend!;
        peer.Native.ExtraSend = (stream, request) =>
        {
            // Reproduce a slow explicit source-kind query exceeding the first page budget.
            if (request.GetProperty("method").GetString() == "thread/list" &&
                request.GetProperty("params").TryGetProperty("sourceKinds", out _)) return;
            send(stream, request);
        };
        var epoch = await peer.Source.IdentityAsync(ct);
        var page = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new("p1"), "needle", ct);
        Assert.Equal("needle-one", Assert.Single(page.Recent).Id);
        Assert.Equal("partial", page.SearchCoverage);
        Assert.NotNull(page.NextCursor);
        Assert.Equal(1, peer.Calls("thread/list"));
        var more = await peer.Source.SearchThreadsAsync(epoch, "phone", page.NextCursor, new("p1"), "needle", ct);
        Assert.Equal("needle-two", Assert.Single(more.Recent).Id);
        Assert.Equal("complete", more.SearchCoverage);
        Assert.All(peer.Native.Requests.Where(request => request.GetProperty("method").GetString() == "thread/list"), request =>
        {
            var input = request.GetProperty("params");
            // Native search covers the same PC history as the feed.
            Assert.False(input.GetProperty("currentAccountOnly").GetBoolean());
            Assert.True(input.GetProperty("useStateDbOnly").GetBoolean());
            Assert.False(input.GetProperty("archived").GetBoolean());
            Assert.False(input.TryGetProperty("sourceKinds", out _));
        });
    }

    [Fact(Timeout = 15000)]
    public async Task ThreadSearchRejectsNonInteractiveOriginsAndMatchesFullNamesBeforeClipping()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        static JsonElement Row(string id, object source) => JsonSerializer.SerializeToElement(new
            { id, source, name = new string('x', 170) + "needle", projectId = "p1", updatedAt = 123 });
        await using var peer = new CatalogPeer(new CatalogState(root.Root))
        {
            Threads = [Row("cli", "cli"), Row("editor", "vscode"), Row("server", "appServer"),
                Row("unknown", "unknown"), Row("script", "exec"), Row("agent", new { subAgent = "review" }),
                Row("custom", new { custom = "other" })]
        };
        var epoch = await peer.Source.IdentityAsync(ct);
        var results = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new("p1"), "NEEDLE", ct);
        Assert.Equal(new[] { "cli", "editor", "server" }, results.Recent.Select(row => row.Id));
        Assert.Equal("complete", results.SearchCoverage);
    }

    [Fact(Timeout = 30000)]
    public async Task ThreadSearchFindsOldMatchesAcrossEmptyNativePagesAndContinuesPastMetadataSnapshot()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        await using var peer = new CatalogPeer(new CatalogState(directory.Root));
        peer.Threads =
        [
            .. Enumerable.Range(0, 1100).Select(index => Thread("recent-" + index)),
            .. Enumerable.Range(0, 15).Select(index => Thread("Graylog-" + index))
        ];
        var epoch = await peer.Source.IdentityAsync(ct);
        var first = await peer.Source.SearchThreadsAsync(epoch, "phone-a", null, new(), " grayLOG ", ct);
        Assert.Equal("partial", first.SearchCoverage);
        Assert.Empty(first.Priority);
        Assert.Empty(first.Recent);
        Assert.NotNull(first.NextCursor);
        var history = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Null(history.SearchCoverage);
        Assert.Equal("recent-0", history.Recent[0].Id);
        await Fault("thread_search_expired", () => peer.Source.SearchThreadsAsync(epoch, "phone-a", first.NextCursor, new(), "different", ct));
        await Fault("thread_search_expired", () => peer.Source.SearchThreadsAsync(epoch, "phone-b", first.NextCursor, new(), "graylog", ct));
        await Fault("thread_search_expired", () => peer.Source.SearchThreadsAsync(epoch, "phone-a", first.NextCursor, new("p1"), "graylog", ct));
        await Fault("invalid_cursor", () => peer.Source.SearchThreadsAsync(epoch, "phone-a", history.NextCursor, new(), "graylog", ct));
        Assert.NotEqual(first.Revision, history.Revision);

        var current = first;
        var found = new List<string>();
        var scans = 1;
        while (current.NextCursor is { } cursor)
        {
            current = await peer.Source.SearchThreadsAsync(epoch, "phone-a", cursor, new(), "Graylog", ct);
            Assert.Empty(current.Priority);
            found.AddRange(current.Recent.Select(row => row.Id));
            Assert.True(++scans <= 7);
        }
        Assert.Equal("complete", current.SearchCoverage);
        Assert.Equal(Enumerable.Range(0, 15).Select(index => "Graylog-" + index), found);
        Assert.Single(peer.Native.Requests, request => request.GetProperty("method").GetString() == "project/list");
        AssertMetadataOnlyCatalog(peer);
    }

    [Fact(Timeout = 30000)]
    public async Task ThreadSearchUsesExactVerifiedScopeIncludesPriorityAndExcludesArchivedAndDuplicateRows()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var state = new CatalogState(directory.Root)
        {
            Saved = JsonSerializer.SerializeToElement(new Dictionary<string, object>
            {
                ["local-projects"] = new { },
                ["thread-project-assignments"] = new { assigned = new { projectId = "p1", projectKind = "local" } },
                ["projectless-thread-ids"] = new[] { "explicit-none" }
            })
        };
        await using var peer = new CatalogPeer(state);
        var active = JsonSerializer.SerializeToElement(new
        {
            id = "active", name = "Priority", updatedAt = 101, source = "appServer", projectId = "p1", status = new { type = "active" }
        });
        peer.Loaded = ["active"];
        peer.Threads =
        [
            active, active,
            Thread("assigned", null),
            Thread("unrelated", "p2"),
            Thread("explicit-none", "p1"),
            Thread("native-none", null),
            JsonSerializer.SerializeToElement(new { id = "unknown", name = "Chat unknown", updatedAt = 100 }),
            JsonSerializer.SerializeToElement(new { id = "archived", name = "Chat archived", updatedAt = 100, projectId = "p1", archived = true })
        ];
        peer.Projects = [.. peer.Projects, JsonSerializer.SerializeToElement(new { id = "p2", name = "Second project" })];
        var epoch = await peer.Source.IdentityAsync(ct);
        var project = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new("p1"), "Ω", ct);
        Assert.Equal("complete", project.SearchCoverage);
        Assert.Equal("active", Assert.Single(project.Priority).Id);
        Assert.Equal("assigned", Assert.Single(project.Recent).Id);
        Assert.Equal("p1", project.Recent[0].ProjectId);
        var projectless = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new(null, true), "Chat", ct);
        Assert.Equal("complete", projectless.SearchCoverage);
        Assert.Empty(projectless.Priority);
        Assert.Equal(new[] { "explicit-none", "native-none" }, projectless.Recent.Select(row => row.Id));
        Assert.All(projectless.Recent, row => { Assert.True(row.HasProjectId); Assert.Null(row.ProjectId); });
    }

    [Fact(Timeout = 30000)]
    public async Task ThreadSearchCancelsBlockedSourceAndReportsCursorLoopsAsIncomplete()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        await using var peer = new CatalogPeer(new CatalogState(directory.Root)) { HoldMetadata = true };
        var epoch = await peer.Source.IdentityAsync(ct);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var read = peer.Source.SearchThreadsAsync(epoch, "phone", null, new(), "find", cancel.Token);
        var held = await peer.Held.Reader.ReadAsync(ct);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
        peer.Native.Stream.Reply(held, new { data = new[] { Thread("find-late") }, nextCursor = (string?)null });
        peer.HoldMetadata = false;
        peer.MetadataLoop = true;
        var loop = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new(), "find", ct);
        Assert.Empty(loop.Recent);
        Assert.Equal("incomplete", loop.SearchCoverage);
        Assert.Null(loop.NextCursor);
        peer.MetadataLoop = false;
        var exhausted = await peer.Source.SearchThreadsAsync(epoch, "phone", null, new(), "find", ct);
        Assert.Empty(exhausted.Recent);
        Assert.Equal("complete", exhausted.SearchCoverage);
        Assert.Null(exhausted.NextCursor);
    }

    [Fact(Timeout = 30000)]
    public async Task ThreadSearchHttpReplaysExactContinuationAndRejectsChangedSource()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        await using var peer = new CatalogPeer(new CatalogState(directory.Root))
        {
            Threads = Enumerable.Range(0, 24).Select(index => Thread("match-" + index)).ToArray()
        };
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        fixture.UseRealHttp();
        using var anonymous = fixture.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/v1/threads?q=match", ct)).StatusCode);
        var (phone, _) = await fixture.Phone();
        using var client = phone;
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/v1/threads?q=match&q=other", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/v1/threads?q=" + new string('a', 161), ct)).StatusCode);
        var page = (await client.GetFromJsonAsync<ThreadPage>("/v1/threads?q=match", ApiJson.Wire, ct))!;
        Assert.Equal("partial", page.SearchCoverage);
        Assert.Equal(10, page.Recent.Length);
        var next = "/v1/threads?q=MATCH&cursor=" + page.NextCursor;
        using var response = await client.GetAsync(next, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var second = (await response.Content.ReadFromJsonAsync<ThreadPage>(ApiJson.Wire, ct))!;
        Assert.Equal(10, second.Recent.Length);
        using var retry = new HttpRequestMessage(HttpMethod.Get, next);
        retry.Headers.IfNoneMatch.Add(response.Headers.ETag!);
        using var unchanged = await client.SendAsync(retry, ct);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        var last = (await client.GetFromJsonAsync<ThreadPage>("/v1/threads?q=match&cursor=" + second.NextCursor, ApiJson.Wire, ct))!;
        Assert.Equal("complete", last.SearchCoverage);
        Assert.Equal(4, last.Recent.Length);
        Assert.Null(last.NextCursor);

        peer.Native.AccountId = "replacement";
        using var expired = await client.GetAsync("/v1/threads?q=match&cursor=" + second.NextCursor, ct);
        Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
        var fault = await expired.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct);
        Assert.Contains(fault!.Error, new[] { "source_changed", "thread_search_expired" });
    }
}
