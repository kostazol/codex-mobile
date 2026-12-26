using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using Xunit;

namespace CodexMobile.Tests;

public sealed partial class NativeCatalogTests
{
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
            Assert.True(input.GetProperty("currentAccountOnly").GetBoolean());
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
