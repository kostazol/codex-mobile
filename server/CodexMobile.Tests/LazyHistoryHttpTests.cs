using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.History;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Server.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CodexMobile.Tests;

public sealed class LazyHistoryHttpTests
{
    [Fact(Timeout = 30000)]
    public async Task ColdEventLookupSkipsRolloutObservationAcrossPagesButDisplayedHistoryStillReadsIt()
    {
        var ct = TestContext.Current.CancellationToken;
        using var profile = new TestDirectory();
        var directory = Directory.CreateDirectory(Path.Combine(profile.Root, "sessions"));
        var path = Path.Combine(directory.FullName, "rollout-chat.jsonl");
        await File.WriteAllLinesAsync(path, [
            """{"type":"session_meta","payload":{"id":"chat"}}""",
            """{"type":"turn_context","payload":{"turn_id":"older","model":"historical-model","effort":"medium"}}"""
        ], ct);
        await using var peer = new NativeSourcePeer();
        peer.Thread = JsonSerializer.SerializeToElement(new { id = "chat", path });
        var answer = new { id = "answer", type = "agentMessage", phase = "final_answer", text = "Response" };
        peer.ExtraSend = (stream, request) =>
        {
            var input = request.GetProperty("params");
            switch (request.GetProperty("method").GetString())
            {
                case "thread/turns/list":
                    var earlier = input.TryGetProperty("cursor", out var cursor) && cursor.GetString() == "previous";
                    stream.Reply(request, new
                    {
                        data = new[] { new { id = earlier ? "older" : "recent", status = "completed", items = new[] { answer } } },
                        nextCursor = earlier ? null : "previous"
                    });
                    break;
                case "thread/items/list":
                    stream.Reply(request, new { data = new[] { new { turnId = input.GetProperty("turnId").GetString(), item = answer } } });
                    break;
                default: throw new InvalidOperationException("Unexpected native method.");
            }
        };
        var native = new NativeCodexSource(peer.Context, peer.Observations, peer.Clock,
            timeline: new NativeTimeline(peer.Context, peer.Observations, peer.Clock),
            history: new NativeHistory(peer.Context, peer.Clock, storedContext: new NativeStoredContext(profile.Root)));
        await using var server = new ServerFixture { OverrideSource = native };
        var (phone, _) = await server.Phone();
        using var client = phone;
        var outline = await Read<TimelinePage>(client, "/v1/threads/chat/turns/older/events?view=desktop", ct);
        Assert.Equal("Response", Assert.Single(outline.Events).Message?.Text);
        Assert.Equal(2, peer.Requests.Count(request => request.GetProperty("method").GetString() == "thread/turns/list"));
        Assert.DoesNotContain(peer.Requests, request => request.GetProperty("method").GetString() == "thread/read");
        var history = await Read<HistoryPage>(client, "/v1/threads/chat/turns?view=desktop&cursor=previous", ct);
        Assert.Equal(new HistoryTurnSettings("historical-model", "medium"), Assert.Single(history.Turns).Settings);
        Assert.Single(peer.Requests, request => request.GetProperty("method").GetString() == "thread/read");
        Assert.Single(peer.Requests, request => request.GetProperty("method").GetString() == "thread/items/list");
    }

    [Fact(Timeout = 30000)]
    public async Task ObservedTurnSettingsRefreshTheHistoryETagWithoutResettingCompletedEventWindows()
    {
        var ct = TestContext.Current.CancellationToken;
        var peer = new LazyHistoryPeer();
        HistoryTurnSettings? observed = null;
        peer.History = (id, _, _) => Task.FromResult(LazyHistoryPeer.Page(id, [LazyHistoryPeer.Turn() with { Settings = observed }]));
        await using var server = new ServerFixture { OverrideSource = peer };
        var (phone, _) = await server.Phone();
        using var client = phone;
        const string route = "/v1/threads/chat/turns?view=desktop";
        using var first = await client.GetAsync(route, ct);
        first.EnsureSuccessStatusCode();
        var before = (await first.Content.ReadFromJsonAsync<HistoryPage>(ApiJson.Wire, ct))!;
        var root = Assert.Single(before.Turns).Outline!;
        var groupId = Assert.Single(root.Events, value => value.Kind == "group").Id;
        var originalReads = peer.EventCalls;
        observed = new("model-a", "medium", "priority");
        using var refresh = new HttpRequestMessage(HttpMethod.Get, route);
        refresh.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var second = await client.SendAsync(refresh, ct);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.NotEqual(first.Headers.ETag, second.Headers.ETag);
        var after = (await second.Content.ReadFromJsonAsync<HistoryPage>(ApiJson.Wire, ct))!;
        Assert.NotEqual(before.Revision, after.Revision);
        Assert.Equal(observed, Assert.Single(after.Turns).Settings);
        Assert.Equal(root.Revision, after.Turns[0].Outline!.Revision);
        using var poll = new HttpRequestMessage(HttpMethod.Get, route);
        poll.Headers.IfNoneMatch.Add(second.Headers.ETag!);
        using var unchanged = await client.SendAsync(poll, ct);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        var group = await Read<TimelinePage>(client, "/v1/threads/chat/turns/turn/groups/" + groupId, ct);
        Assert.Equal(groupId, group.GroupId);
        Assert.Equal(originalReads, peer.EventCalls);
    }

    [Theory(Timeout = 30000)]
    [InlineData("interrupted")]
    [InlineData("failed")]
    [InlineData("inProgress")]
    public async Task ReobservingAnUnchangedOutlinePreservesTheHistoryETag(string status)
    {
        var ct = TestContext.Current.CancellationToken;
        var peer = new LazyHistoryPeer();
        peer.History = (id, _, _) => Task.FromResult(LazyHistoryPeer.Page(id, [LazyHistoryPeer.Turn(status: status)]));
        await using var server = new ServerFixture { OverrideSource = peer, ConfigureServices = services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(peer.Clock);
        } };
        var (phone, _) = await server.Phone();
        using var client = phone;
        const string route = "/v1/threads/chat/turns?view=desktop";
        using var first = await client.GetAsync(route, ct);
        first.EnsureSuccessStatusCode();
        var reads = peer.EventCalls;
        peer.Clock.Elapsed += 3000;
        using var poll = new HttpRequestMessage(HttpMethod.Get, route);
        poll.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var unchanged = await client.SendAsync(poll, ct);
        Assert.True(peer.EventCalls > reads);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);

        peer.Clock.Elapsed += 3000;
        peer.Events = (id, turn, _, _) => Task.FromResult(LazyHistoryPeer.EventPage(id, turn,
            [new("user", "message") { Message = new("user", "user", "Changed", false) }]));
        using var refresh = new HttpRequestMessage(HttpMethod.Get, route);
        refresh.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var changed = await client.SendAsync(refresh, ct);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.NotEqual(first.Headers.ETag, changed.Headers.ETag);
    }

    private static async Task<T> Read<T>(HttpClient client, string path, CancellationToken ct)
    { using var response = await client.GetAsync(path, ct); response.EnsureSuccessStatusCode(); return (await response.Content.ReadFromJsonAsync<T>(ApiJson.Wire, ct))!; }
    [Theory(Timeout = 30000)]
    [InlineData("inProgress")]
    [InlineData("completed")]
    public async Task DesktopHistorySeparatesComputerStepsAndKeepsCompactionVisible(string status)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer();
        var user = new { id = "u", type = "userMessage", content = new[] { new { type = "text", text = "Request" } } };
        var answer = new { id = "a", type = "agentMessage", phase = "final_answer", text = "Result" };
        var active = status == "inProgress";
        object Computer(string id, string title, string state) => new
        {
            id, type = "mcpToolCall", server = "cua_repl", tool = "js", status = state,
            arguments = new { code = "hidden-implementation", title }, result = new { content = "hidden-output" }
        };
        object[] source = [
            user,
            new { id = "cmd", type = "commandExecution", command = "hidden-command", status = "completed" },
            Computer("first", "Opening settings", "completed"),
            Computer("second", "Reviewing settings", active ? "inProgress" : "completed"),
            new { id = "compact", type = "contextCompaction" },
            new { id = "gh", type = "mcpToolCall", server = "codex_apps", tool = "github_read", status = "completed" },
            new { id = "cmd2", type = "commandExecution", command = "hidden-command", status = "completed" }
        ];
        if (!active) source = [..source, answer];
        peer.ExtraSend = (stream, request) =>
        {
            switch (request.GetProperty("method").GetString())
            {
                case "thread/turns/list":
                    stream.Reply(request, new { data = new[] { new { id = "turn", status, items = active ? new object[] { user } : [user, answer] } } });
                    break;
                case "thread/items/list":
                    var rows = source.Select((item, index) => new { turnId = "turn", item, startedAtMs = index + 10, completedAtMs = index == 4 && active ? (int?)null : index + 11 });
                    stream.Reply(request, new { data = rows.Reverse().ToArray() });
                    break;
                default: throw new InvalidOperationException("Unexpected native method.");
            }
        };
        var native = new NativeCodexSource(peer.Context, peer.Observations, peer.Clock,
            timeline: new NativeTimeline(peer.Context, peer.Observations, peer.Clock), history: new NativeHistory(peer.Context, peer.Clock));
        await using var server = new ServerFixture { OverrideSource = native };
        var (phone, _) = await server.Phone(); using var client = phone;
        var page = await Read<HistoryPage>(client, "/v1/threads/chat/turns?view=desktop", ct);
        var root = Assert.Single(page.Turns).Outline!;
        Assert.False(root.Truncated);
        Assert.DoesNotContain("hidden-", JsonSerializer.Serialize(root, ApiJson.Wire));
        var marker = Assert.Single(root.Events, e => e.Id == "compact");
        Assert.Equal("contextCompaction", marker.Activity?.ActionKind);
        Assert.Equal(active ? "running" : "completed", marker.Activity?.Status);
        var rows = root.Events;
        if (!active)
        {
            var work = Assert.Single(rows, e => e.Group?.Kind == "work");
            Assert.Equal(5, work.Group!.Count);
            Assert.Equal(new[] { "u", work.Id, "compact", "a" }, rows.Select(e => e.Id));
            Assert.Equal(work.Id, marker.FoldedBy);
            Assert.DoesNotContain("Reviewing settings", JsonSerializer.Serialize(root, ApiJson.Wire));
            rows = (await Read<TimelinePage>(client, "/v1/threads/chat/turns/turn/groups/" + work.Id, ct)).Events;
        }
        var computer = Assert.Single(rows, e => e.Group?.ActionKind == "computerUse");
        Assert.Equal(2, computer.Group!.Count);
        Assert.Equal(active ? "Reviewing settings" : null, computer.Group.ActionTitle);
        var github = Assert.Single(rows, e => e.Group?.ActionKind == "github");
        Assert.Equal(new[] { "tools", "commands" }, github.Group!.Categories);
        Assert.Equal(new[] { computer.Id, "compact", github.Id }, rows.TakeLast(3).Select(e => e.Id));
        var steps = await Read<TimelinePage>(client, "/v1/threads/chat/turns/turn/groups/" + computer.Id, ct);
        Assert.Equal(new[] { "first", "second" }, steps.Events.Select(e => e.Id));
        Assert.Equal("Opening settings", steps.Events[0].Activity?.ActionTitle);
        Assert.DoesNotContain("hidden-", JsonSerializer.Serialize(steps, ApiJson.Wire));
    }

    [Fact(Timeout = 30000)]
    public async Task HistoryHttpUsesDesktopOutlinesAndExplicitNestedDisclosure()
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer();
        await using var server = new ServerFixture { OverrideSource = peer }; var (phone, _) = await server.Phone(); using var client = phone;
        using (var anonymous = server.CreateClient()) Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/v1/threads/chat/turns?view=desktop", ct)).StatusCode);
        var desktop = await Read<HistoryPage>(client, "/v1/threads/chat/turns?view=desktop", ct); var outline = desktop.Turns[0].Outline!; Assert.True(outline.Grouped); Assert.Empty(desktop.Turns[0].Activity!); Assert.DoesNotContain(outline.Events, value => value.Activity is not null);
        var group = outline.Events.Single(value => value.Kind == "group").Id; var count = peer.EventCalls;
        var disclosed = await Read<TimelinePage>(client, "/v1/threads/chat/turns/turn/groups/" + group, ct); Assert.Equal(group, disclosed.GroupId); Assert.Equal("Private tool detail", disclosed.Events.Single().Activity!.Text); Assert.Equal(count, peer.EventCalls);
        var desktopEvents = await Read<TimelinePage>(client, "/v1/threads/chat/turns/turn/events?view=desktop", ct); Assert.Equal(outline.Revision, desktopEvents.Revision);
        Assert.DoesNotContain(desktopEvents.Events, value => value.Activity is not null);
        using var conditional = new HttpRequestMessage(HttpMethod.Get, "/v1/threads/chat/turns/turn/events?view=desktop"); conditional.Headers.IfNoneMatch.ParseAdd("\"" + outline.Revision + "\""); using var unchanged = await client.SendAsync(conditional, ct); Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode); Assert.Empty(await unchanged.Content.ReadAsByteArrayAsync(ct));
        using var stale = await client.GetAsync("/v1/threads/chat/turns/turn/groups/" + new string('a', 64), ct); Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        peer.History = (id, _, _) => Task.FromResult(LazyHistoryPeer.Page(id, [LazyHistoryPeer.Turn(status: "inProgress")])); peer.Version++;
        var live = await Read<HistoryPage>(client, "/v1/threads/chat/turns?view=desktop", ct); Assert.True(live.Turns[0].Outline!.Grouped); Assert.Contains(live.Turns[0].Outline!.Events, value => value.Group?.Kind == "actions");
    }
    [Fact(Timeout = 30000)]
    public async Task SlowActiveTurnKeepsLatestQuestionAndDisclosesOlderActionsThroughHttp()
    {
        const string eventsRoute = "/v1/threads/chat/turns/turn/events?view=desktop";
        var ct = TestContext.Current.CancellationToken;
        var peer = new LazyHistoryPeer();
        var user = new HistoryMessage("user", "user", "Request", false);
        var question = new HistoryMessage("latest", "assistant", "", false)
        {
            Questions = [new("choose", "Which version?", ["First", "Second"], false)]
        };
        static TimelineEvent Command(string id) => new(id, "activity")
        {
            Activity = new(id, "tool", "Terminal", "hidden-" + id, "completed", false)
        };
        peer.History = (id, _, _) => Task.FromResult(LazyHistoryPeer.Page(id,
            [LazyHistoryPeer.Turn(status: "inProgress") with { Messages = [user] }]));
        peer.Events = (id, turn, cursor, _) =>
        {
            if (cursor is null)
            {
                // The newest page alone takes longer than the full indexing budget.
                peer.Clock.Elapsed += 8001;
                return Task.FromResult(LazyHistoryPeer.EventPage(id, turn, [
                    new("update", "message") { Message = new("update", "assistant", "Comparing versions", false) },
                    Command("recent"), new(question.Id, "message") { Message = question }
                ], "older"));
            }
            Assert.Equal("older", cursor);
            return Task.FromResult(LazyHistoryPeer.EventPage(id, turn, [
                new(user.Id, "message") { Message = user }, Command("first"), Command("second")
            ]));
        };
        await using var server = new ServerFixture { OverrideSource = peer, ConfigureServices = services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(peer.Clock);
        } };
        var (phone, _) = await server.Phone();
        using var client = phone;
        static void AssertLatest(TimelinePage outline)
        {
            Assert.Equal("latest", outline.Events[^1].Id);
            Assert.Equal("Which version?", Assert.Single(outline.Events[^1].Message!.Questions!).Question);
            Assert.Contains(outline.Events, item => item.Group?.Kind == "actions");
            Assert.NotNull(outline.OlderCursor);
            Assert.DoesNotContain("hidden-", JsonSerializer.Serialize(outline, ApiJson.Wire));
        }
        var history = await Read<HistoryPage>(client, "/v1/threads/chat/turns?view=desktop", ct);
        AssertLatest(Assert.Single(history.Turns).Outline!);
        var latest = await Read<TimelinePage>(client, eventsRoute, ct);
        AssertLatest(latest);
        var earlier = await Read<TimelinePage>(client, eventsRoute + "&cursor=" + Uri.EscapeDataString(latest.OlderCursor!), ct);
        Assert.DoesNotContain("hidden-", JsonSerializer.Serialize(earlier, ApiJson.Wire));
        var group = Assert.Single(earlier.Events, item => item.Group?.Kind == "actions");
        var details = await Read<TimelinePage>(client, "/v1/threads/chat/turns/turn/groups/" + group.Id, ct);
        Assert.Equal(group.Id, details.GroupId);
        Assert.Equal(new[] { "hidden-first", "hidden-second" }, details.Events.Select(item => item.Activity!.Text));
    }

    [Fact(Timeout = 30000)]
    public async Task InvalidHistoryQueriesAreRejectedBeforeSourceReadsAndRevocationAppliesToCachedGroups()
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer(); await using var server = new ServerFixture { OverrideSource = peer }; var (phone, session) = await server.Phone(); using var client = phone;
        foreach (var path in new[] { "/v1/threads/chat/turns", "/v1/threads/chat/turns/turn/events", "/v1/threads/chat/turns?view=other", "/v1/threads/chat/turns?view=", "/v1/threads/chat/turns?view=desktop&cursor=", "/v1/threads/chat/turns?view=desktop&cursor=a&cursor=b", "/v1/threads/chat/turns?view=desktop&unknown=true", "/v1/threads/bad.id/turns?view=desktop", "/v1/threads/chat/turns?view=grouped", "/v1/threads/chat/turns/turn/events?view=grouped", "/v1/threads/chat/turns/turn/events?view=desktop&view=desktop", "/v1/threads/chat/turns/turn/groups/" + new string('A', 64), "/v1/threads/chat/turns/turn/groups/" + new string('a', 64) + "?view=desktop" })
        { using var response = await client.GetAsync(path, ct); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); }
        Assert.Equal(0, peer.IdentityReads); Assert.Empty(peer.Calls);
        var page = await Read<HistoryPage>(client, "/v1/threads/chat/turns?view=desktop", ct); var group = page.Turns[0].Outline!.Events.Single(value => value.Kind == "group").Id;
        await server.Services.GetRequiredService<DeviceAuthorization>().RevokeAsync(session.DeviceId, ct);
        using var denied = await client.GetAsync("/v1/threads/chat/turns/turn/groups/" + group, ct); Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }
    [Fact(Timeout = 30000)]
    public async Task SameAccountReconnectBeforeHttp304CannotPublishAStaleSuccess()
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer(); await using var server = new ServerFixture { OverrideSource = peer }; var (phone, _) = await server.Phone(); using var client = phone;
        const string route = "/v1/threads/chat/turns?view=desktop&cursor=older";
        using var first = await client.GetAsync(route, ct); first.EnsureSuccessStatusCode();
        peer.IdentityReads = 0; peer.OnIdentity = number => { if (number == 4) peer.Version++; };
        using var request = new HttpRequestMessage(HttpMethod.Get, route); request.Headers.IfNoneMatch.Add(first.Headers.ETag!); using var response = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode); var text = await response.Content.ReadAsStringAsync(ct); Assert.Contains("source_changed", text); Assert.DoesNotContain("Published", text); Assert.Equal(4, peer.IdentityReads);
    }
    [Fact(Timeout = 30000)]
    public async Task NativeSourceHistoryAndEventReadersComposeIntoAuthenticatedDesktopViews()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); await using var peer = new NativeSourcePeer();
        peer.ExtraSend = (stream, request) =>
        {
            var method = request.GetProperty("method").GetString();
            if (method == "thread/turns/list") stream.Reply(request, new { data = new[] { new { id = "turn", status = "inProgress", items = new[] { new { id = "u", type = "userMessage", content = new[] { new { type = "text", text = "Request" } } } } } } });
            else if (method == "thread/items/list") stream.Reply(request, new { data = new object[] { new { turnId = "turn", item = new { id = "failed", type = "commandExecution", command = "private-command", status = "failed", aggregatedOutput = "private-output", exitCode = 1 } }, new { turnId = "turn", item = new { id = "u", type = "userMessage", content = new[] { new { type = "text", text = "Request" } } } } } });
            else throw new InvalidOperationException("Unexpected native method.");
        };
        var source = new NativeCodexSource(peer.Context, peer.Observations, peer.Clock, timeline: new NativeTimeline(peer.Context, peer.Observations, peer.Clock), history: new NativeHistory(peer.Context, peer.Clock));
        await using var server = new ServerFixture { OverrideSource = source }; var (phone, _) = await server.Phone(); using var client = phone;
        using var response = await client.GetAsync("/v1/threads/chat/turns?view=desktop", ct); response.EnsureSuccessStatusCode(); var text = await response.Content.ReadAsStringAsync(ct); Assert.DoesNotContain("private-command", text); Assert.DoesNotContain("private-output", text);
        var page = (await response.Content.ReadFromJsonAsync<HistoryPage>(ApiJson.Wire, ct))!; var group = page.Turns[0].Outline!.Events.Single(value => value.Kind == "group").Group!; Assert.Equal("actions", group.Kind); Assert.Equal(1, group.Count); Assert.Equal(new[] { "commands" }, group.Categories);
        var details = await Read<TimelinePage>(client, "/v1/threads/chat/turns/turn/groups/" + group.Id, ct); Assert.Equal("failed", details.Events.Single().Activity!.Status); Assert.Contains("private-command", details.Events.Single().Activity!.Title + details.Events.Single().Activity!.Text);
        Assert.All(peer.Requests, request => Assert.Contains(request.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/turns/list", "thread/items/list" }));
    }
    [Fact(Timeout = 30000)]
    public async Task ReopeningCompletedHistoryDoesNotReuseEventsReadWhileTheTurnWasRunning()
    {
        const string historyRoute = "/v1/threads/chat/turns?view=desktop";
        const string eventsRoute = "/v1/threads/chat/turns/turn/events?view=desktop";
        const string answerText = "The completed response";
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer();
        var user = new { id = "request", type = "userMessage", content = new[] { new { type = "text", text = "Request" } } };
        var reasoning = new { id = "reasoning", type = "reasoning", summary = new[] { "Estimating cache memory" } };
        var answer = new { id = "final", type = "agentMessage", phase = "final_answer", text = answerText };
        var completed = 0;
        var itemReads = 0;

        peer.ExtraSend = (stream, request) =>
        {
            var isCompleted = Volatile.Read(ref completed) != 0;
            switch (request.GetProperty("method").GetString())
            {
                case "thread/turns/list":
                    stream.Reply(request, new { data = new[] { new
                    {
                        id = "turn",
                        status = isCompleted ? "completed" : "inProgress",
                        items = isCompleted ? new object[] { user, answer } : new object[] { user }
                    } } });
                    break;
                case "thread/items/list":
                    Interlocked.Increment(ref itemReads);
                    var items = isCompleted ? new object[] { answer, reasoning, user } : new object[] { reasoning, user };
                    stream.Reply(request, new { data = items.Select(item => new { turnId = "turn", item }).ToArray() });
                    break;
                default:
                    throw new InvalidOperationException("Unexpected native method.");
            }
        };
        var source = new NativeCodexSource(peer.Context, peer.Observations, peer.Clock,
            timeline: new NativeTimeline(peer.Context, peer.Observations, peer.Clock), history: new NativeHistory(peer.Context, peer.Clock));
        await using var server = new ServerFixture { OverrideSource = source, ConfigureServices = services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(peer.Clock);
        } };
        var (phone, _) = await server.Phone();
        using var client = phone;
        var active = Assert.Single((await Read<HistoryPage>(client, historyRoute, ct)).Turns);
        Assert.Equal("inProgress", active.Status);
        Assert.Equal(1, itemReads);

        Volatile.Write(ref completed, 1);
        var finished = Assert.Single((await Read<HistoryPage>(client, historyRoute, ct)).Turns);
        var events = await Read<TimelinePage>(client, eventsRoute, ct);
        peer.Clock.Now = peer.Clock.Now.AddSeconds(30);
        var reopened = Assert.Single((await Read<HistoryPage>(client, historyRoute, ct)).Turns);

        Assert.Equal("completed", finished.Status);
        Assert.Equal("completed", reopened.Status);
        foreach (var outline in new[] { finished.Outline!, events, reopened.Outline! })
        {
            Assert.Equal(new[] { "message", "group", "message" }, outline.Events.Select(item => item.Kind));
            Assert.Equal("work", outline.Events[1].Group!.Kind);
            Assert.Equal(answerText, outline.Events[^1].Message!.Text);
        }
        Assert.Equal(answerText, finished.Messages[^1].Text);
        Assert.Equal(answerText, reopened.Messages[^1].Text);
        Assert.Equal(2, itemReads);
    }

    [Theory(Timeout = 30000)]
    [InlineData("completed", true)]
    [InlineData("interrupted", false)]
    public async Task CompletedHistoryFoldsPrecedingWorkWhenSubagentFinishesAfterFinalAnswer(string lifecycle, bool hasPrecedingWork)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer();
        var user = new { id = "user", type = "userMessage", content = new[] { new { type = "text", text = "Request" } } };
        var answer = new { id = "final", type = "agentMessage", phase = "final_answer", text = "Final answer" };
        var late = new { id = "late", type = "subAgentActivity", agentThreadId = "child", kind = lifecycle };
        object[] earlier = hasPrecedingWork
            ? [new { id = "comment", type = "agentMessage", phase = "commentary", text = "Working" },
                new { id = "command", type = "commandExecution", command = "echo synthetic", status = "completed" }, user]
            : [user];
        var source = NativeHistoryWithChild(peer, "completed", [user, answer], [late, answer], earlier);
        await using var server = new ServerFixture { OverrideSource = source };
        var (phone, _) = await server.Phone();
        using var client = phone;

        var page = await Read<HistoryPage>(client, "/v1/threads/chat/turns?view=desktop", ct);
        var root = Assert.Single(page.Turns).Outline!.Events;
        Assert.Equal(new[] { "message", "group", "message" }, root.Select(value => value.Kind));
        Assert.Equal("user", root[0].Id);
        Assert.Equal("final", root[2].Id);
        Assert.Equal("Final answer", root[2].Message!.Text);
        var group = root[1].Group!;
        Assert.Equal("work", group.Kind);
        Assert.Equal("previous:turn:final", group.Key);
        Assert.Equal(hasPrecedingWork ? 3 : 1, group.Count);

        var body = await Read<TimelinePage>(client, "/v1/threads/chat/turns/turn/groups/" + group.Id, ct);
        Assert.Equal(group.Id, body.GroupId);
        Assert.Equal(hasPrecedingWork ? new[] { "command", "comment", "late" } : new[] { "late" }, body.Events.Select(value => value.Id));
        var participant = body.Events[^1].Participant!;
        Assert.Equal(lifecycle, participant.Event);
        Assert.Equal("late", participant.EventId);
        Assert.Equal("child", participant.Agent.Id);
        Assert.Equal("chat", participant.Agent.ParentThreadId);
        Assert.True(participant.Agent.ReadOnly);

        var outline = await Read<TimelinePage>(client, "/v1/threads/chat/turns/turn/events?view=desktop", ct);
        Assert.Equal(root.Select(value => value.Id), outline.Events.Select(value => value.Id));
    }

    [Theory(Timeout = 30000)]
    [InlineData("completed")]
    [InlineData("inProgress")]
    public async Task HistoryKeepsOtherLateEventsAndLeavesActiveWorkUnfolded(string status)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer();
        var completed = status == "completed";
        var user = new { id = "user", type = "userMessage", content = new[] { new { type = "text", text = "Request" } } };
        var firstMessage = new { id = "first-message", type = "agentMessage", phase = completed ? "final_answer" : "commentary", text = "First message" };
        var laterMessage = new { id = "later-message", type = "agentMessage", phase = "commentary", text = "Later message" };
        var lateCompletion = new { id = "child-completion", type = "subAgentActivity", agentThreadId = "child", kind = "completed" };
        var childUpdate = new { id = "child-update", type = "subAgentActivity", agentThreadId = "child", kind = "interacted" };
        var lateCommand = new { id = "later-command", type = "commandExecution", command = "echo later", status = "completed" };
        var source = NativeHistoryWithChild(peer, status, [user, firstMessage, laterMessage],
            [childUpdate, laterMessage, lateCommand, lateCompletion, firstMessage],
            [new { id = "command", type = "commandExecution", command = "echo earlier", status = "completed" }, user]);
        await using var server = new ServerFixture { OverrideSource = source };
        var (phone, _) = await server.Phone();
        using var client = phone;

        var page = await Read<HistoryPage>(client, "/v1/threads/chat/turns?view=desktop", ct);
        var root = Assert.Single(page.Turns).Outline!.Events;
        string[] expectedVisible = completed
            ? ["user", "first-message", "later-command", "later-message", "child-update"]
            : ["user", "first-message", "child-completion", "later-message", "child-update"];
        Assert.Equal(expectedVisible, root.Where(value => value.Group is null).Select(value => value.Id));
        Assert.Equal("Later message", root.Single(value => value.Id == "later-message").Message!.Text);
        Assert.Equal("updated", root.Single(value => value.Id == "child-update").Participant!.Event);
        if (completed)
        {
            var group = Assert.Single(root, value => value.Group?.Kind == "work").Group!;
            Assert.Equal("previous:turn:first-message", group.Key);
            var body = await Read<TimelinePage>(client, "/v1/threads/chat/turns/turn/groups/" + group.Id, ct);
            Assert.Equal(new[] { "command", "child-completion" }, body.Events.Select(value => value.Id));
        }
        else
        {
            Assert.DoesNotContain(root, value => value.Group?.Kind == "work");
            Assert.Contains(root, value => value.Group is { Kind: "actions", Key: "work:turn:later-command" });
        }
    }

    private static NativeCodexSource NativeHistoryWithChild(NativeSourcePeer peer, string status, object[] messages, object[] newest, object[] earlier)
    {
        static object[] Rows(object[] items) => items.Select(item => (object)new { turnId = "turn", item }).ToArray();

        peer.ThreadForId = id => JsonSerializer.SerializeToElement(new
        {
            id, name = "Synthetic review", updatedAt = 1767225600,
            source = new { subAgent = new { thread_spawn = new { parent_thread_id = "chat", agent_path = "/root/review" } } }
        });
        peer.ExtraSend = (stream, request) =>
        {
            switch (request.GetProperty("method").GetString())
            {
                case "thread/turns/list":
                    stream.Reply(request, new { data = new[] { new { id = "turn", status, items = messages } } });
                    break;
                case "thread/items/list":
                    if (request.GetProperty("params").TryGetProperty("cursor", out var cursor))
                    {
                        Assert.Equal("earlier", cursor.GetString());
                        stream.Reply(request, new { data = Rows(earlier) });
                    }
                    else stream.Reply(request, new { nextCursor = "earlier", data = Rows(newest) });
                    break;
                default:
                    throw new InvalidOperationException("Unexpected native method.");
            }
        };
        return new NativeCodexSource(peer.Context, peer.Observations, peer.Clock,
            timeline: new NativeTimeline(peer.Context, peer.Observations, peer.Clock), history: new NativeHistory(peer.Context, peer.Clock));
    }

    [Fact(Timeout = 30000)]
    public async Task HostKeepsLeaseUntilLazyBackgroundReadsDrain()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); var peer = new LazyHistoryPeer(); var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.Events = async (id, turn, _, _) => { started.TrySetResult(); await release.Task; return LazyHistoryPeer.EventPage(id, turn); }; var index = peer.CreateIndex(); var documents = new PrivateDocuments(directory.Root);
        var host = new ServerLifetime(new ServerSettings { StateDirectory = directory.Root, Port = 17900 }, documents, new DeviceAuthorization(documents, peer.Clock), peer, history: index); await host.StartAsync(ct);
        try
        {
            var read = index.OutlineAsync("chat", "turn", peer.Epoch, null, ct); await started.Task.WaitAsync(ct); var stopping = host.StopAsync(ct); Assert.False(stopping.IsCompleted);
            await Assert.ThrowsAsync<IOException>(() => StateLease.AcquireAsync(directory.Root, 17901, ct)); release.TrySetResult(); await stopping; Assert.NotNull(await Record.ExceptionAsync(() => read)); await using var next = await StateLease.AcquireAsync(directory.Root, 17901, ct);
        }
        finally { release.TrySetResult(); await host.DisposeAsync(); }
    }
}
