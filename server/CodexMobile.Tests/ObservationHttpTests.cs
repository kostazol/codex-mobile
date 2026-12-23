using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Observation;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Observation;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

public sealed class ObservationHttpTests
{
    private sealed class ExternalQuestionActivity : IDesktopThreadActivityTool
    {
        public string Phase { get; set; } = "waiting";
        public bool ExactTurnMatches { get; set; } = true;

        public Task<string?> PhaseAsync(string threadId, string turnId, CancellationToken ct)
        {
            Assert.Equal("fixture", threadId);
            Assert.Equal("turn", turnId);
            return Task.FromResult(ExactTurnMatches ? Phase : null);
        }

        public Task<string?> LatestPhaseAsync(string threadId, string turnId, CancellationToken ct)
        {
            Assert.Equal("fixture", threadId);
            Assert.Equal("turn", turnId);
            return Task.FromResult<string?>(Phase);
        }
    }

    [Fact(Timeout = 30000)]
    public async Task SeparateDesktopQuestionsRecoverOnIdleAndDoNotCacheAwayTheNextActiveTurn()
    {
        var ct = TestContext.Current.CancellationToken;
        var disconnected = new FixtureDesktopFactory { Create = () => throw new IOException("No legacy Desktop pipe.") };
        await using var desktop = new DesktopSubscriptions(new DesktopIpcClient(disconnected, TimeProvider.System), TimeProvider.System);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop));
        native.Thread = JsonSerializer.SerializeToElement(new { id = "fixture", status = new { type = "notLoaded" } });
        var external = new ExternalQuestionActivity();
        var questionRows = new List<JsonElement>();
        string? nextCursor = null, phaseDuringRead = null;
        native.ExtraSend = (stream, frame) =>
        {
            if (frame.GetProperty("method").GetString() == "thread/items/list")
            {
                var parameters = frame.GetProperty("params");
                Assert.Equal("fixture", parameters.GetProperty("threadId").GetString());
                Assert.Equal("turn", parameters.GetProperty("turnId").GetString());
                Assert.Equal("desc", parameters.GetProperty("sortDirection").GetString());
                if (phaseDuringRead is not null) external.Phase = phaseDuringRead;
                stream.Reply(frame, new { data = questionRows, nextCursor });
                return;
            }
            Assert.Equal("thread/turns/list", frame.GetProperty("method").GetString());
            stream.Reply(frame, new { data = new[] { new { id = "turn", status = external.Phase == "idle" ? "completed" : "inProgress" } } });
        };
        var owners = new NativeDesktopReadOwner(native.Context, native.Observations, desktop, external);
        await using var questions = new NativeQuestions(native.Context, native.Observations, native.Clock, owners);
        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, questions: questions);
        await using var server = new ServerFixture { OverrideSource = source };
        server.UseRealHttp();
        var (phone, _) = await server.Phone();
        using var client = phone;
        const string route = "/v1/threads/fixture/questions";
        var epoch = await source.IdentityAsync(ct);

        using var waiting = await client.GetAsync(route, ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, waiting.StatusCode);
        using var waitingError = JsonDocument.Parse(await waiting.Content.ReadAsStringAsync(ct));
        Assert.Equal("desktop_incompatible", waitingError.RootElement.GetProperty("error").GetString());
        Assert.Equal("adapt_pc_server", waitingError.RootElement.GetProperty("requiredAction").GetString());
        Assert.True(waitingError.RootElement.GetProperty("retryable").GetBoolean());

        external.Phase = "idle";
        using var recovered = await client.GetAsync(route, ct);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.DoesNotContain("fromSeparateDesktopHistory", await recovered.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
        var page = (await recovered.Content.ReadFromJsonAsync<QuestionPage>(ApiJson.Wire, ct))!;
        Assert.Equal("fixture", page.ThreadId);
        Assert.Empty(page.Questions);
        Assert.False(page.Truncated);
        Assert.False(page.CanAnswer);
        Assert.Null(page.UnavailableReason);
        var initialIdle = await source.QuestionsAsync("fixture", epoch, ct);

        external.Phase = "running";
        using var next = new HttpRequestMessage(HttpMethod.Get, route);
        next.Headers.IfNoneMatch.Add(recovered.Headers.ETag!);
        using var running = await client.SendAsync(next, ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, running.StatusCode);
        using var runningError = JsonDocument.Parse(await running.Content.ReadAsStringAsync(ct));
        Assert.Equal("desktop_incompatible", runningError.RootElement.GetProperty("error").GetString());
        Assert.True(runningError.RootElement.GetProperty("retryable").GetBoolean());
        Assert.Empty(disconnected.Connections);

        questionRows.Add(JsonSerializer.SerializeToElement(new { turnId = "turn", item = new {
            id = "call_external_question", type = "agentMessage", delivery = "async",
            questions = new[] { new { title = "Which environment?", options = new[] { "A", "B" } } }
        } }));
        nextCursor = "older-items";
        using var observed = await client.GetAsync(route, ct);
        Assert.Equal(HttpStatusCode.OK, observed.StatusCode);
        var responseBody = await observed.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain("fromSeparateDesktopHistory", responseBody, StringComparison.Ordinal);
        var readOnly = JsonSerializer.Deserialize<QuestionPage>(responseBody, ApiJson.Wire)!;
        var question = Assert.Single(readOnly.Questions);
        Assert.Equal("[\"request_user_input_async\",\"call_external_question\",0]", question.Id);
        Assert.Equal("turn", question.TurnId);
        Assert.Null(question.Answer);
        Assert.False(readOnly.CanAnswer);
        Assert.True(readOnly.Truncated);
        Assert.Equal("desktop_owner_unavailable", Assert.Throws<ApiFault>(() =>
            QuestionAnswerRules.Validate(readOnly, new("operation", question.Id, question.TurnId, "A"))).Code);
        var activeHistory = await source.QuestionsAsync("fixture", epoch, ct);

        questionRows.Insert(0, JsonSerializer.SerializeToElement(new { turnId = "turn", item = new {
            id = "answer", type = "userMessage", content = new[] { new { type = "text", text = QuestionAnswerRules.Text(question, "A") } }
        } }));
        nextCursor = null;
        var answered = (await client.GetFromJsonAsync<QuestionPage>(route, ApiJson.Wire, ct))!;
        Assert.Equal("A", Assert.Single(answered.Questions).Answer);
        Assert.False(answered.CanAnswer);

        external.ExactTurnMatches = false;
        using var changed = await client.GetAsync(route, ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, changed.StatusCode);

        external.ExactTurnMatches = true;
        phaseDuringRead = "idle";
        var completed = (await client.GetFromJsonAsync<QuestionPage>(route, ApiJson.Wire, ct))!;
        Assert.Empty(completed.Questions);
        Assert.False(completed.Truncated);
        Assert.False(completed.CanAnswer);
        Assert.Multiple(
            () => Assert.True(activeHistory.FromSeparateDesktopHistory, "The active history page must retain its internal Desktop marker."),
            () => Assert.True(initialIdle.FromSeparateDesktopHistory, "The initial idle page must carry the internal Desktop marker."));
    }

    [Theory(Timeout = 30000)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SeparateDesktopQuestionsReadOneOlderPageWithCommittedReplies(bool answered, bool truncated)
    {
        const string threadId = "fixture", turnId = "turn", olderCursor = "older-items", remainingCursor = "remaining-items";
        const string route = "/v1/threads/fixture/questions";
        const string title = "Which environment?", itemId = "call_older_question";
        const int pageLimit = 30;
        string[] choices = ["A", "B"];
        var expectedQuestion = new PendingQuestion("[\"request_user_input_async\",\"call_older_question\",0]", turnId, title, choices, answered ? "A" : null);
        var ct = TestContext.Current.CancellationToken;
        var disconnected = new FixtureDesktopFactory { Create = () => throw new IOException("No legacy Desktop pipe.") };
        await using var desktop = new DesktopSubscriptions(new DesktopIpcClient(disconnected, TimeProvider.System), TimeProvider.System);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop));
        native.Thread = JsonSerializer.SerializeToElement(new { id = threadId, status = new { type = "notLoaded" } });

        static JsonElement Row(object item) => JsonSerializer.SerializeToElement(new { turnId, item });
        static JsonElement Filler(string id) => Row(new { id, type = "agentMessage", text = "Synthetic progress" });

        var history = Enumerable.Range(1, 35).Reverse().Select(index => answered && index == 20
            ? Row(new { id = "committed-answer", type = "userMessage", content = new[] { new { type = "text", text = QuestionAnswerRules.Text(expectedQuestion, "A") } } })
            : Filler($"after-question-{index}")).ToList();
        history.Add(Row(new { id = itemId, type = "agentMessage", delivery = "async", questions = new[] { new { title, options = choices } } }));
        if (truncated) history.AddRange(Enumerable.Range(1, 25).Reverse().Select(index => Filler($"before-question-{index}")));

        native.ExtraSend = (stream, request) =>
        {
            var parameters = request.GetProperty("params");
            if (request.GetProperty("method").GetString() == "thread/turns/list")
            {
                Assert.Equal(threadId, parameters.GetProperty("threadId").GetString());
                stream.Reply(request, new { data = new[] { new { id = turnId, status = "inProgress" } } });
                return;
            }
            Assert.Equal("thread/items/list", request.GetProperty("method").GetString());
            Assert.Equal(threadId, parameters.GetProperty("threadId").GetString());
            Assert.Equal(turnId, parameters.GetProperty("turnId").GetString());
            Assert.Equal(pageLimit, parameters.GetProperty("limit").GetInt32());
            Assert.Equal("desc", parameters.GetProperty("sortDirection").GetString());
            var cursor = parameters.TryGetProperty("cursor", out var value) ? value.GetString() : null;
            switch (cursor)
            {
                case null:
                    stream.Reply(request, new { data = history.Take(pageLimit).ToArray(), nextCursor = olderCursor });
                    break;
                case olderCursor:
                    stream.Reply(request, new { data = history.Skip(pageLimit).Take(pageLimit).ToArray(), nextCursor = truncated ? remainingCursor : null });
                    break;
                default:
                    throw new InvalidOperationException("Question discovery may follow only the first continuation cursor.");
            }
        };

        var owners = new NativeDesktopReadOwner(native.Context, native.Observations, desktop, new ExternalQuestionActivity());
        await using var questions = new NativeQuestions(native.Context, native.Observations, native.Clock, owners);
        await using var answers = new NativeQuestionAnswers(native.Context, questions);
        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, questions: questions, answers: answers);
        await using var server = new ServerFixture { OverrideSource = source };
        using var anonymous = server.CreateClient();
        using var unauthorized = await anonymous.GetAsync(route, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.Empty(native.Requests);

        var (phone, _) = await server.Phone();
        using var client = phone;
        using var response = await client.GetAsync(route, ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK,
            $"Expected HTTP 200, received {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(ct)}");
        var wire = await response.Content.ReadFromJsonAsync<JsonElement>(ApiJson.Wire, ct);
        Assert.Equal(truncated, wire.GetProperty("truncated").GetBoolean());
        Assert.False(wire.TryGetProperty("fromSeparateDesktopHistory", out _));
        var page = wire.Deserialize<QuestionPage>(ApiJson.Wire)!;
        Assert.Equal(threadId, page.ThreadId);
        Assert.False(page.CanAnswer);
        Assert.Equal("Answer this question in Codex Desktop.", page.UnavailableReason);
        var question = Assert.Single(page.Questions);
        Assert.Equal(expectedQuestion.Id, question.Id);
        Assert.Equal(turnId, question.TurnId);
        Assert.Equal(title, question.Question);
        Assert.Equal(choices, question.Options);
        Assert.Equal(expectedQuestion.Answer, question.Answer);

        var cursors = native.Requests.Where(request => request.GetProperty("method").GetString() == "thread/items/list")
            .Select(request => request.GetProperty("params").TryGetProperty("cursor", out var cursor) ? cursor.GetString() : null);
        Assert.Equal(new string?[] { null, olderCursor }, cursors);

        var attempt = new AnswerRequest(Guid.NewGuid().ToString(), question.Id, question.TurnId, "B");
        using var refused = await client.PostAsJsonAsync(route + "/respond", attempt, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var error = await refused.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct);
        Assert.Equal(answered ? "question_already_answered" : "desktop_owner_unavailable", error!.Error);
        Assert.Empty(disconnected.Connections);
        Assert.All(native.Requests, request => Assert.Contains(request.GetProperty("method").GetString(),
            new[] { "initialize", "initialized", "account/read", "thread/read", "thread/turns/list", "thread/items/list" }));
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeparateDesktopQuestionsPreserveNewestPageWhenContinuationCannotBeUsed(bool malformedCursor)
    {
        const string threadId = "fixture", turnId = "turn", olderCursor = "older-items";
        const int pageLimit = 30;
        var ct = TestContext.Current.CancellationToken;
        var disconnected = new FixtureDesktopFactory { Create = () => throw new IOException("No legacy Desktop pipe.") };
        await using var desktop = new DesktopSubscriptions(new DesktopIpcClient(disconnected, TimeProvider.System), TimeProvider.System);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop));
        native.Thread = JsonSerializer.SerializeToElement(new { id = threadId, status = new { type = "notLoaded" } });

        var formCount = malformedCursor ? 1 : 4;
        var title = malformedCursor ? "Which environment?" : new string('Q', 2048);
        var options = malformedCursor ? ["A", "B"] : Enumerable.Range('A', 12).Select(letter => new string((char)letter, 512)).ToArray();
        JsonElement[] Forms(string prefix) => Enumerable.Range(1, formCount).Reverse().Select(index => JsonSerializer.SerializeToElement(new
        {
            turnId,
            item = new { id = $"call_{prefix}_{index}", type = "agentMessage", delivery = "async", questions = new[] { new { title, options } } }
        })).ToArray();
        // With a valid cursor, eight forms fit in the native read budget and exceed the mobile response budget together.
        var newest = Forms("newest").Concat(Enumerable.Range(1, pageLimit - formCount).Select(index => JsonSerializer.SerializeToElement(new
        {
            turnId,
            item = new { id = $"progress-{index}", type = "agentMessage", text = "Synthetic progress" }
        }))).ToArray();
        var older = Forms("older");

        native.ExtraSend = (stream, request) =>
        {
            var parameters = request.GetProperty("params");
            Assert.Equal(threadId, parameters.GetProperty("threadId").GetString());
            if (request.GetProperty("method").GetString() == "thread/turns/list")
            {
                stream.Reply(request, new { data = new[] { new { id = turnId, status = "inProgress" } } });
                return;
            }

            Assert.Equal("thread/items/list", request.GetProperty("method").GetString());
            Assert.Equal(turnId, parameters.GetProperty("turnId").GetString());
            Assert.Equal(pageLimit, parameters.GetProperty("limit").GetInt32());
            Assert.Equal("desc", parameters.GetProperty("sortDirection").GetString());
            var cursor = parameters.TryGetProperty("cursor", out var value) ? value.GetString() : null;
            if (cursor is null)
            {
                stream.Reply(request, new { data = newest, nextCursor = olderCursor });
                return;
            }
            Assert.Equal(olderCursor, cursor);
            stream.Reply(request, new { data = older, nextCursor = malformedCursor ? (object)false : null });
        };

        var owners = new NativeDesktopReadOwner(native.Context, native.Observations, desktop, new ExternalQuestionActivity());
        await using var questions = new NativeQuestions(native.Context, native.Observations, native.Clock, owners);
        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, questions: questions);
        await using var server = new ServerFixture { OverrideSource = source };
        var (phone, _) = await server.Phone();
        using var client = phone;
        using var response = await client.GetAsync("/v1/threads/fixture/questions", ct);

        Assert.Equal(2, native.Requests.Count(request => request.GetProperty("method").GetString() == "thread/items/list"));
        Assert.True(response.StatusCode == HttpStatusCode.OK,
            $"Expected HTTP 200, received {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(ct)}");
        var page = (await response.Content.ReadFromJsonAsync<QuestionPage>(ApiJson.Wire, ct))!;
        Assert.True(page.Truncated, "The discarded continuation must leave the newest page marked truncated.");
        Assert.False(page.CanAnswer);
        Assert.Equal(Enumerable.Range(1, formCount).Select(index => $"[\"request_user_input_async\",\"call_newest_{index}\",0]"),
            page.Questions.Select(question => question.Id));
    }

    [Theory(Timeout = 30000)]
    [InlineData("idle", "completed", "local", "turn", HttpStatusCode.OK)]
    [InlineData("idle", "interrupted", "local", "turn", HttpStatusCode.OK)]
    [InlineData("active", "inProgress", "local", "turn", HttpStatusCode.ServiceUnavailable)]
    [InlineData("idle", "completed", "local", "other-turn", HttpStatusCode.ServiceUnavailable)]
    [InlineData("idle", "completed", "remote", "turn", HttpStatusCode.ServiceUnavailable)]
    public async Task EmptySeparateDesktopQuestionWindowRequiresExactIdleTurn(string runtime, string status, string host, string turn,
        HttpStatusCode expectedStatus)
    {
        var ct = TestContext.Current.CancellationToken;
        var disconnected = new FixtureDesktopFactory { Create = () => throw new IOException("No legacy Desktop pipe.") };
        await using var desktop = new DesktopSubscriptions(new DesktopIpcClient(disconnected, TimeProvider.System), TimeProvider.System);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop));
        native.Thread = JsonSerializer.SerializeToElement(new { id = "fixture", status = new { type = "notLoaded" } });
        var itemReads = 0;
        native.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() == "thread/items/list")
            {
                var parameters = request.GetProperty("params");
                Assert.Equal("fixture", parameters.GetProperty("threadId").GetString());
                Assert.Equal("turn", parameters.GetProperty("turnId").GetString());
                Interlocked.Increment(ref itemReads);
                stream.Reply(request, new { data = Array.Empty<object>(), nextCursor = (string?)null });
                return;
            }
            Assert.Equal("thread/turns/list", request.GetProperty("method").GetString());
            stream.Reply(request, new { data = new[] { new { id = "turn", status = "inProgress" } } });
        };

        var desktopReads = new ConcurrentQueue<Task>();
        async Task ReplyToDesktopRead(FixtureDesktopStream stream)
        {
            var request = await stream.Next("tools/call", ct);
            var parameters = request["params"]!;
            Assert.Equal("read_thread", parameters["tool"]!.GetValue<string>());
            Assert.Equal("fixture", parameters["threadId"]!.GetValue<string>());
            Assert.Equal("turn", parameters["turnId"]!.GetValue<string>());
            var afterItems = Volatile.Read(ref itemReads) != 0;
            var content = JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                thread = new { id = "fixture", kind = "codex", hostId = afterItems ? host : "local", status = new { type = afterItems ? runtime : "active" } },
                turns = new[] { new { id = afterItems ? turn : "turn", status = afterItems ? status : "inProgress" } }
            }, ApiJson.Wire);
            stream.Feed(JsonSerializer.Serialize(new
            {
                id = request["id"]!.GetValue<string>(), jsonrpc = "2.0",
                result = new { success = true, contentItems = new[] { new { type = "inputText", text = content } } }
            }, ApiJson.Wire));
        }
        var appTools = new FixtureDesktopFactory { Create = () =>
        {
            var stream = new FixtureDesktopStream();
            desktopReads.Enqueue(ReplyToDesktopRead(stream));
            return stream;
        } };
        var owners = new NativeDesktopReadOwner(native.Context, native.Observations, desktop, new DesktopProjectTools(appTools));
        await using var questions = new NativeQuestions(native.Context, native.Observations, native.Clock, owners);
        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, questions: questions);
        await using var server = new ServerFixture { OverrideSource = source };
        var (phone, _) = await server.Phone();
        using var client = phone;

        using var response = await client.GetAsync("/v1/threads/fixture/questions", ct);
        await Task.WhenAll(desktopReads);
        Assert.Equal(1, itemReads);
        Assert.Equal(expectedStatus, response.StatusCode);
        if (expectedStatus == HttpStatusCode.OK)
        {
            Assert.Equal(2, desktopReads.Count);
            Assert.DoesNotContain("fromSeparateDesktopHistory", await response.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
            var page = (await response.Content.ReadFromJsonAsync<QuestionPage>(ApiJson.Wire, ct))!;
            Assert.Equal("fixture", page.ThreadId);
            Assert.Empty(page.Questions);
            Assert.False(page.Truncated);
            Assert.False(page.CanAnswer);
            Assert.Null(page.UnavailableReason);

            Interlocked.Exchange(ref itemReads, 0);
            var epoch = await source.IdentityAsync(ct);
            var terminal = await source.QuestionsAsync("fixture", epoch, ct);
            await Task.WhenAll(desktopReads);
            Assert.Equal(1, itemReads);
            Assert.Equal(4, desktopReads.Count);
            Assert.True(terminal.FromSeparateDesktopHistory, "The transition to idle must carry the internal Desktop marker.");
        }
        else
        {
            using var error = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            Assert.Equal("desktop_incompatible", error.RootElement.GetProperty("error").GetString());
            Assert.Equal("adapt_pc_server", error.RootElement.GetProperty("requiredAction").GetString());
            Assert.True(error.RootElement.GetProperty("retryable").GetBoolean());
        }
    }

    [Fact(Timeout = 30000)]
    public async Task ObservationHttpPreservesCompactFooterAndIndependentQuestionsWithClosedQueries()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new ObservationPeer(); await peer.Start();
        // Preserve the accepted UTF-16 input at the fixture seam as NativeRpc does.
        peer.Tail = JsonSerializer.SerializeToElement(new { data = new object[] { new { turnId = "turn", item = new { id = "command", type = "commandExecution", command = "synthetic-command", status = "failed", exitCode = 1, arguments = new { context = "private-native-only" } } }, new { turnId = "turn", item = new { id = "reasoning", type = "reasoning", summary = new[] { "**Published\ud800**" }, content = new[] { "private-native-only" } } } } }, ApiJson.Wire);
        await using var server = new ServerFixture { OverrideSource = peer.Source }; var (phone, session) = await server.Phone(); using var client = phone;
        foreach (var path in new[] { "/v1/threads/chat/activity", "/v1/threads/chat/activity?view=other", "/v1/threads/chat/activity?view=", "/v1/threads/chat/activity?view=compact&view=compact", "/v1/threads/chat/activity?cursor=x", "/v1/threads/chat/questions?view=compact", "/v1/threads/bad.id/questions" })
        { using var response = await client.GetAsync(path, ct); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); }
        Assert.DoesNotContain(peer.Native.Requests, request => request.GetProperty("method").GetString() is "thread/read" or "thread/turns/list");
        using (var anonymous = server.CreateClient()) Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/v1/threads/chat/questions", ct)).StatusCode);
        using var questionResponse = await client.GetAsync("/v1/threads/chat/questions", ct); questionResponse.EnsureSuccessStatusCode(); var question = (await questionResponse.Content.ReadFromJsonAsync<QuestionPage>(ApiJson.Wire, ct))!; Assert.True(question.CanAnswer); Assert.Single(question.Questions);
        using var compact = await client.GetAsync("/v1/threads/chat/activity?view=compact", ct); compact.EnsureSuccessStatusCode(); var text = await compact.Content.ReadAsStringAsync(ct); var footer = (await compact.Content.ReadFromJsonAsync<ActivitySnapshot>(ApiJson.Wire, ct))!;
        Assert.Empty(footer.Items); Assert.False(footer.Truncated); Assert.Equal("Published\ud800", footer.Progress!.Text); Assert.DoesNotContain("synthetic-command", text); Assert.DoesNotContain("private-native-only", text);
        Assert.Equal(question.Revision, (await client.GetFromJsonAsync<QuestionPage>("/v1/threads/chat/questions", ApiJson.Wire, ct))!.Revision);
        using var conditional = new HttpRequestMessage(HttpMethod.Get, "/v1/threads/chat/activity?view=compact"); conditional.Headers.IfNoneMatch.ParseAdd(compact.Headers.ETag!.ToString()); using var unchanged = await client.SendAsync(conditional, ct); Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode); Assert.Empty(await unchanged.Content.ReadAsByteArrayAsync(ct));
        var reads = 0; peer.Native.BeforeAccountRead = () => { if (++reads == 3) peer.Native.AccountId = "workspace-two"; };
        using var stale = new HttpRequestMessage(HttpMethod.Get, "/v1/threads/chat/questions"); stale.Headers.IfNoneMatch.ParseAdd(questionResponse.Headers.ETag!.ToString()); using var denied = await client.SendAsync(stale, ct); Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode); Assert.Contains("source_changed", await denied.Content.ReadAsStringAsync(ct));
        peer.Native.BeforeAccountRead = null;
        Assert.All(peer.Native.Requests, request => Assert.Contains(request.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/read", "thread/turns/list", "thread/items/list", "thread/goal/get" }));
    }
    [Fact(Timeout = 30000)]
    public async Task LiveMcpInputHasPriorityThroughRealIpcAndHttpWithoutTranscriptOrCommands()
    {
        var ct = TestContext.Current.CancellationToken; await using var desktop = await DesktopPeerFixture.CreateAsync();
        var directory = Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!; using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(directory, "native-question-cases.json"), ct));
        var input = fixtures.RootElement.EnumerateArray().Single(row => row.GetProperty("name").GetString() == "desktop-live-confirmation-before-large-history").GetProperty("pending"); var requests = (JsonArray)ObservationPeer.Node(input)!;
        requests[0]!["params"]!["threadId"] = "fixture"; requests[0]!["params"]!["arguments"] = new JsonObject { ["context"] = "private-native-only" };
        var snapshot = desktop.Snapshot(); snapshot["requests"] = requests; desktop.SetSnapshot(snapshot, 1);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop.Subscriptions));
        native.ExtraSend = (stream, request) =>
        { if (request.GetProperty("method").GetString() == "thread/turns/list") stream.Reply(request, new { data = Array.Empty<object>() }); else throw new InvalidOperationException("Question priority must not read transcript bodies."); };
        var owners = new NativeDesktopReadOwner(native.Context, native.Observations, desktop.Subscriptions); var questions = new NativeQuestions(native.Context, native.Observations, native.Clock, owners); var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, questions: questions);
        await using var server = new ServerFixture { OverrideSource = source }; var (phone, _) = await server.Phone(); using var client = phone;
        using var response = await client.GetAsync("/v1/threads/fixture/questions", ct); response.EnsureSuccessStatusCode(); var body = await response.Content.ReadAsStringAsync(ct); var page = (await response.Content.ReadFromJsonAsync<QuestionPage>(ApiJson.Wire, ct))!;
        Assert.True(page.CanAnswer); var question = Assert.Single(page.Questions); Assert.StartsWith("mcp-confirmation:", question.Id, StringComparison.Ordinal); Assert.Equal(new[] { "Allow once", "Decline" }, question.Options); Assert.DoesNotContain("private-native-only", body);
        Assert.DoesNotContain(native.Requests, request => request.GetProperty("method").GetString() is "thread/turns/list" or "thread/items/list"); Assert.False(desktop.Operations.Reader.TryRead(out _));
        snapshot = desktop.Snapshot(); snapshot["requests"] = new JsonArray(); desktop.SetSnapshot(snapshot, 2); desktop.EmitSnapshot("fixture"); await desktop.BarrierAsync();
        using var resolved = await client.GetAsync("/v1/threads/fixture/questions", ct); resolved.EnsureSuccessStatusCode(); Assert.Empty((await resolved.Content.ReadFromJsonAsync<QuestionPage>(ApiJson.Wire, ct))!.Questions); Assert.False(desktop.Operations.Reader.TryRead(out _));
        Assert.DoesNotContain(native.Requests, request => request.GetProperty("method").GetString() is "turn/start" or "turn/steer" or "thread/resume");
    }
    private sealed class OversizedObservations : IActivitySource, IQuestionSource
    {
        public bool Wrong;
        public string Progress = "Published";
        public Action? OnActivity;
        public Task<ActivitySnapshot> ActivityAsync(string id, string epoch, CancellationToken ct)
        {
            OnActivity?.Invoke();
            return Task.FromResult(new ActivitySnapshot(1, Wrong ? "other" : id, "turn", "waiting", Enumerable.Range(0, 21).Select(index => new ActivityItem("tool" + index, "tool", "Terminal", "Published", "completed", false)).ToArray(), true, new("progress", Progress, false), [], false, true, new("Goal", false, "active", 1, null, 2), "source", 0));
        }
        public Task<QuestionPage> QuestionsAsync(string id, string epoch, CancellationToken ct) => Task.FromResult(new QuestionPage(1, Wrong ? "other" : id, Enumerable.Range(0, 13).Select(index => new PendingQuestion("q" + index, "turn", "Which?", [], null)).ToArray(), false, true, null, "source", 0));
    }
    [Fact]
    public async Task ObservationQueriesRejectForeignOrOversizedPagesAndCompactOnlyToolBodies()
    {
        var ct = TestContext.Current.CancellationToken; var source = new OversizedObservations(); var activity = new ActivityQuery(source); var questions = new QuestionQuery(source);
        Assert.Equal("source_budget_exceeded", (await Assert.ThrowsAsync<ApiFault>(() => questions.ReadAsync("chat", "epoch", ct))).Code);
        var compact = await activity.ReadAsync("chat", "epoch", ct); Assert.Empty(compact.Items); Assert.False(compact.Truncated); Assert.Equal("Published", compact.Progress!.Text); Assert.Equal("Goal", compact.Goal!.Objective);
        source.Progress = new string('x', 65536);
        Assert.Equal("source_budget_exceeded", (await Assert.ThrowsAsync<ApiFault>(() => activity.ReadAsync("chat", "epoch", ct))).Code);
        source.Progress = "Published";
        source.Wrong = true; Assert.Equal("source_budget_exceeded", (await Assert.ThrowsAsync<ApiFault>(() => activity.ReadAsync("chat", "epoch", ct))).Code); Assert.Equal("source_budget_exceeded", (await Assert.ThrowsAsync<ApiFault>(() => questions.ReadAsync("chat", "epoch", ct))).Code);
    }

    [Fact(Timeout = 30000)]
    public async Task LiveEventsWaitDetectsRevisionChangesRejectsInvalidQueriesAndEnforcesAuth()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new ObservationPeer();
        await peer.Start();
        await using var server = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await server.Phone();
        using var client = phone;
        using (var anonymous = server.CreateClient())
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/v1/events/wait", ct)).StatusCode);
        foreach (var bad in new[] { "/v1/events/wait?unknown=1", "/v1/events/wait?timeoutMs=500", "/v1/events/wait?timeoutMs=99999", "/v1/events/wait?threadId=bad.id" })
        {
            using var rejected = await client.GetAsync(bad, ct);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }
        using var sessionResponse = await client.GetAsync("/v1/session", ct);
        sessionResponse.EnsureSuccessStatusCode();
        var session = (await sessionResponse.Content.ReadFromJsonAsync<Identity>(ApiJson.Wire, ct))!;
        Assert.True(session.Capabilities.LiveEvents);
        using var immediate = await client.GetAsync("/v1/events/wait?threadId=chat&activityRevision=stale-rev&timeoutMs=2000", ct);
        immediate.EnsureSuccessStatusCode();
        var changed = (await immediate.Content.ReadFromJsonAsync<LiveWaitResult>(ApiJson.Wire, ct))!;
        Assert.True(changed.Changed);
        Assert.True(changed.ActivityChanged);
        using var currentActivity = await client.GetAsync("/v1/threads/chat/activity?view=compact", ct);
        currentActivity.EnsureSuccessStatusCode();
        var activityPage = (await currentActivity.Content.ReadFromJsonAsync<ActivitySnapshot>(ApiJson.Wire, ct))!;
        using var timedOut = await client.GetAsync($"/v1/events/wait?threadId=chat&activityRevision={Uri.EscapeDataString(activityPage.Revision)}&timeoutMs=1000", ct);
        timedOut.EnsureSuccessStatusCode();
        var unchanged = (await timedOut.Content.ReadFromJsonAsync<LiveWaitResult>(ApiJson.Wire, ct))!;
        Assert.False(unchanged.Changed);
        Assert.False(unchanged.ActivityChanged);
    }

    [Fact(Timeout = 30000)]
    public async Task LiveWaitCoalescesNotificationsEmittedDuringARevisionProbe()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new ObservationPeer();
        await peer.Start();
        var observation = new OversizedObservations();
        await using var server = new ServerFixture { OverrideSource = peer.Source, ConfigureServices = services =>
            services.AddSingleton<IActivitySource>(observation) };
        var (phone, _) = await server.Phone();
        using var client = phone;
        var baseline = (await client.GetFromJsonAsync<ActivitySnapshot>("/v1/threads/chat/activity?view=compact", ApiJson.Wire, ct))!;
        var events = server.Services.GetRequiredService<LiveEventHub>();
        var probes = 0;
        observation.OnActivity = () =>
        {
            if (Interlocked.Increment(ref probes) <= 10) events.Publish("chat");
        };
        using var response = await client.GetAsync($"/v1/events/wait?threadId=chat&activityRevision={baseline.Revision}&timeoutMs=1200", ct);
        response.EnsureSuccessStatusCode();
        Assert.False((await response.Content.ReadFromJsonAsync<LiveWaitResult>(ApiJson.Wire, ct))!.Changed);
        Assert.InRange(probes, 1, 3);
    }

    [Fact(Timeout = 30000)]
    public async Task LiveEventsStreamEmitsSseChangesImmediatelyRejectsInvalidQueriesAndEnforcesAuth()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new ObservationPeer();
        await peer.Start();
        await using var server = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await server.Phone();
        using var client = phone;
        using (var anonymous = server.CreateClient())
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/v1/events/stream", ct)).StatusCode);
        foreach (var bad in new[] { "/v1/events/stream?unknown=1", "/v1/events/stream?keepaliveMs=500", "/v1/events/stream?keepaliveMs=99999", "/v1/events/stream?threadId=bad.id" })
        {
            using var rejected = await client.GetAsync(bad, ct);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }
        using var streamCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/events/stream?threadId=chat&activityRevision=stale-rev&keepaliveMs=5000");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, streamCts.Token);
        response.EnsureSuccessStatusCode();
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        await using var stream = await response.Content.ReadAsStreamAsync(streamCts.Token);
        using var reader = new StreamReader(stream);
        var connected = await reader.ReadLineAsync(streamCts.Token);
        Assert.Equal(": connected", connected);
        string? eventLine = null;
        string? dataLine = null;
        while (dataLine is null)
        {
            var line = await reader.ReadLineAsync(streamCts.Token);
            Assert.NotNull(line);
            if (line!.StartsWith("event:", StringComparison.Ordinal)) eventLine = line[6..].Trim();
            else if (line.StartsWith("data:", StringComparison.Ordinal)) dataLine = line[5..].Trim();
        }
        Assert.Equal("changed", eventLine);
        var payload = JsonSerializer.Deserialize<LiveWaitResult>(dataLine!, ApiJson.Wire)!;
        Assert.True(payload.Changed);
        Assert.True(payload.ActivityChanged);
        await streamCts.CancelAsync();
    }
}
