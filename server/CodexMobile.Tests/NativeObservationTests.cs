using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Observation;
using CodexMobile.Core.Subagents;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Observation;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class ObservationPeer : INativeReadOwner, ISubagentSource, IAsyncDisposable
{
    public CatalogObservations Status { get; } = new();
    public NativeSourcePeer Native { get; }
    public TimelineClock Clock { get; } = new();
    public NativeActivity Activity { get; }
    public NativeQuestions Questions { get; }
    public NativeCodexSource Source { get; }
    public bool OwnerCurrent = true, PendingCurrent = true, OwnerAvailable = true, GoalError, ChildrenError;
    public string? OwnerTurnId = "turn";
    public string ResumeState = "resumed";
    public int OwnerReads, PendingReads, ChildReads;
    public long OwnerVersion, PendingVersion;
    public bool HoldLatest, HoldItems;
    public bool HoldOwners;
    public TaskCompletionSource? OwnerRelease;
    public Channel<string> OwnerEntered { get; } = Channel.CreateUnbounded<string>();
    public Channel<JsonElement> Held { get; } = Channel.CreateUnbounded<JsonElement>();
    public JsonElement Latest = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "turn", status = "inProgress", items = Array.Empty<object>() } } });
    public JsonElement Head = JsonSerializer.SerializeToElement(new { data = new[] { new { turnId = "turn", item = new { id = "form", type = "agentMessage", questions = new[] { new { title = "Which?", options = new[] { "A", "B" } } } } } } });
    public JsonElement Tail;
    public JsonElement Goal = JsonSerializer.SerializeToElement(new { goal = (object?)null });
    public JsonArray Pending = [];
    public SubagentSummary[] Children = [];
    public bool ChildrenTruncated;
    public ObservationPeer(bool desktop = true)
    {
        Native = new(desktop ? _ => Status : null); Native.Thread = JsonSerializer.SerializeToElement(new { id = "chat", name = "Synthetic", status = new { type = "active", activeFlags = new[] { "waitingForInput" } } }); Tail = Head; var owner = desktop ? this : null;
        Activity = new(Native.Context, Native.Observations, Clock, owner, this); Questions = new(Native.Context, Native.Observations, Clock, owner); Source = new(Native.Context, Native.Observations, Native.Clock, activity: Activity, questions: Questions);
        Native.ExtraSend = (stream, request) =>
        {
            var method = request.GetProperty("method").GetString();
            if (method == "thread/turns/list") { if (HoldLatest) Held.Writer.TryWrite(request); else stream.Reply(request, Latest); }
            else if (method == "thread/items/list") { if (HoldItems) Held.Writer.TryWrite(request); else stream.Reply(request, request.GetProperty("params").GetProperty("sortDirection").GetString() == "asc" ? Head : Tail); }
            else if (method == "thread/goal/get") { if (GoalError) stream.Error(request, -32000, "private-native-only goal failure"); else stream.Reply(request, Goal); }
            else throw new InvalidOperationException("Unexpected observation operation.");
        };
    }
    public async Task<string> Start(string phase = "waiting") { var epoch = await Source.IdentityAsync(TestContext.Current.CancellationToken); Status.Rows = [new("chat", "Synthetic", 0, phase, false, null)]; return epoch; }
    public Task<DesktopOwnerObservation?> OwnerAsync(string id, NativeReadScope scope, JsonElement? metadata, CancellationToken ct)
    {
        Interlocked.Increment(ref OwnerReads); Native.Context.Check(scope); var version = OwnerVersion; return HoldOwners ? HeldOwner() : Task.FromResult(Current());
        DesktopOwnerObservation? Current() => OwnerAvailable ? new(id, "owner", new JsonObject { ["resumeState"] = ResumeState }, "default", OwnerTurnId, 1, () => OwnerCurrent && OwnerVersion == version) : null;
        async Task<DesktopOwnerObservation?> HeldOwner() { OwnerEntered.Writer.TryWrite(id); await OwnerRelease!.Task; return Current(); }
    }
    public Task<DesktopPendingObservation> PendingAsync(string id, CancellationToken ct)
    { Interlocked.Increment(ref PendingReads); var version = PendingVersion; return Task.FromResult(new DesktopPendingObservation("owner", 1, (JsonArray)Pending.DeepClone(), "waiting", true, () => PendingCurrent && PendingVersion == version)); }
    public Task<SubagentPage> SubagentsAsync(string id, string epoch, string? cursor, CancellationToken ct)
    { Interlocked.Increment(ref ChildReads); return ChildrenError ? Task.FromException<SubagentPage>(new IOException("Synthetic child failure.")) : Task.FromResult(new SubagentPage(1, id, null, Children, null, ChildrenTruncated, "children", 1767225600000)); }
    public string[] Calls() => Native.Requests.Where(request => request.GetProperty("method").GetString() is "thread/read" or "thread/turns/list" or "thread/items/list" or "thread/goal/get").Select(request => "{\"method\":" + LegacyJson.Stringify(request.GetProperty("method")) + ",\"params\":" + LegacyJson.Stringify(request.GetProperty("params")) + "}").Concat(Enumerable.Repeat("{\"method\":\"subagents\"}", ChildReads)).Order(StringComparer.Ordinal).ToArray();
    public async ValueTask DisposeAsync() { await Source.DisposeAsync(); await Native.DisposeAsync(); }
    public static JsonNode? Node(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => new JsonObject(value.EnumerateObject().Select(pair => KeyValuePair.Create(pair.Name, Node(pair.Value)))), JsonValueKind.Array => new JsonArray(value.EnumerateArray().Select(Node).ToArray()),
        JsonValueKind.String => JsonValue.Create(value.Deserialize<string>(ApiJson.Wire)), JsonValueKind.Number => JsonValue.Create(value.GetDouble()), JsonValueKind.True => JsonValue.Create(true), JsonValueKind.False => JsonValue.Create(false), _ => null
    };
}

public sealed class NativeObservationTests
{
    [Theory]
    [InlineData("idle", "interrupted", true)]
    [InlineData("notLoaded", "interrupted", true)]
    [InlineData("active", "interrupted", false)]
    [InlineData("systemError", "interrupted", false)]
    [InlineData("idle", "completed", false)]
    public async Task ContinuedActivityRequiresAnInterruptedTailFromAQuietSession(string runtime, string status, bool canContinue)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new ObservationPeer(desktop: false);
        await using var activity = new NativeActivity(peer.Native.Context, peer.Native.Observations, peer.Clock, sharedContinuation: true);
        peer.Native.Thread = JsonSerializer.SerializeToElement(new { id = "chat", status = new { type = runtime } });
        peer.Latest = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "turn", status } } });
        var page = await activity.ActivityAsync("chat", await peer.Start(), ct);
        Assert.Equal("turn", page.TurnId);
        Assert.Equal(canContinue, page.CanContinue);
    }

    [Theory]
    [InlineData("idle", true)]
    [InlineData("notLoaded", true)]
    [InlineData("systemError", true)]
    [InlineData("active", false)]
    public async Task SharedCapacityFailureOffersTheExactRetryWhenTheSessionIsQuiet(string runtime, bool canRetry)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new ObservationPeer(desktop: false);
        await using var activity = new NativeActivity(peer.Native.Context, peer.Native.Observations, peer.Clock, sharedContinuation: true);
        peer.Native.Thread = JsonSerializer.SerializeToElement(new { id = "chat", status = new { type = runtime } });
        peer.Latest = JsonSerializer.SerializeToElement(new { data = new[]
        {
            new { id = "failed-turn", status = "failed", error = new { codexErrorInfo = "serverOverloaded" } }
        } });
        peer.Tail = JsonSerializer.SerializeToElement(new { data = Array.Empty<object>() });
        var page = await activity.ActivityAsync("chat", await peer.Start(), ct);
        Assert.Equal("failed-turn", page.Failure?.TurnId);
        Assert.Equal(canRetry, page.Failure?.CanRetry == true);
    }

    [Fact(Timeout = 30000)]
    public async Task ScopedObservationInvalidationPreservesOtherChatsAndCannotRecacheAnOldWorker()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new ObservationPeer(); var epoch = await peer.Start(); peer.Native.ThreadForId = id => JsonSerializer.SerializeToElement(new { id });
        peer.Tail = JsonSerializer.SerializeToElement(new { data = Array.Empty<object>() }); await peer.Activity.ActivityAsync("chatB", epoch, ct); var before = peer.Calls().Length;
        peer.HoldLatest = true; var old = peer.Activity.ActivityAsync("chatA", epoch, ct); var held = await peer.Held.Reader.ReadAsync(ct);
        var oldLatest = peer.Latest; peer.Latest = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "fresh-turn", status = "inProgress" } } });
        peer.Activity.Invalidate("chatA"); peer.HoldLatest = false; Assert.Equal("fresh-turn", (await peer.Activity.ActivityAsync("chatA", epoch, ct)).TurnId);
        peer.Native.Stream.Reply(held, oldLatest); Assert.Equal("turn", (await old).TurnId); var after = peer.Calls().Length;
        Assert.Equal("fresh-turn", (await peer.Activity.ActivityAsync("chatA", epoch, ct)).TurnId); Assert.Equal("turn", (await peer.Activity.ActivityAsync("chatB", epoch, ct)).TurnId); Assert.Equal(after, peer.Calls().Length); Assert.True(after > before);
    }
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for actual legacy observation fixtures.");
    private static bool Flag(JsonElement value, string key) => value.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.True;
    private static JsonElement[] Rows(JsonElement value) => value.EnumerateArray().ToArray();
    private static void Equal(string json, object? value, string label)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 128 }); var expected = LegacyJson.Stringify(document.RootElement); var actual = LegacyJson.Stringify(JsonSerializer.SerializeToElement(value, ApiJson.Wire));
        Assert.True(expected == actual, label + ": expected " + expected[..Math.Min(expected.Length, 1300)] + "; actual " + actual[..Math.Min(actual.Length, 1300)]);
    }
    [Fact(Timeout = 60000)]
    public async Task GoalPendingQuestionsAndMcpConfirmationsMatchActualLegacyProjections()
    {
        var ct = TestContext.Current.CancellationToken; using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "observation-projection-cases.json"), ct), new JsonDocumentOptions { MaxDepth = 128 }); Assert.Equal(80, fixture.RootElement.GetArrayLength()); var failures = new List<string>();
        foreach (var row in fixture.RootElement.EnumerateArray())
        {
            var input = row.GetProperty("input"); var kind = row.GetProperty("kind").GetString();
            object? Project() => kind switch { "goal" => GoalProjection.Project("chat", input.GetProperty("source")), "questions" => QuestionProjection.Project("chat", Rows(input.GetProperty("turns")), Flag(input, "canAnswer"), input.GetProperty("reason").GetString(), Flag(input, "scanTruncated"), 1767225600000), "confirmation" => QuestionProjection.Confirmation("chat", "epoch", "owner", input.GetProperty("request")), _ => throw new InvalidOperationException("Unknown projection fixture.") };
            try { if (row.TryGetProperty("error", out var expected)) { var error = Assert.Throws<ApiFault>(Project); Assert.Equal(expected.GetProperty("code").GetString(), error.Code); Assert.Equal(expected.GetProperty("status").GetInt32(), error.Status); } else Equal(row.GetProperty("expectedJson").GetString()!, Project(), row.GetProperty("name").GetString()!); }
            catch (Exception error) { failures.Add(row.GetProperty("name").GetString() + ": " + error.Message[..Math.Min(error.Message.Length, 1600)]); }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LiveQuestionsAndDesktopEventsAgreeOnReplyReceipts(bool hasQuestionText, bool steering)
    {
        const string questionId = """["request_user_input_async","form",0]""";
        const string prompt = "Which?";
        var form = JsonSerializer.SerializeToElement(new
        {
            id = "form", type = "agentMessage", delivery = "async",
            questions = new[] { new { title = prompt, options = new[] { "A", "B" } } }
        });
        var reply = new JsonObject { ["questionItemId"] = questionId, ["answer"] = "A" };
        if (hasQuestionText) reply["question"] = prompt;
        var envelope = $"<send_user_message_question_reply>\n{reply.ToJsonString()}\n</send_user_message_question_reply>";
        var parts = new[] { new { type = "text", text = envelope } };
        var message = steering
            ? JsonSerializer.SerializeToElement(new { id = "reply", type = "steeringUserMessage", status = "accepted", input = parts })
            : JsonSerializer.SerializeToElement(new { id = "reply", type = "userMessage", content = parts });
        var items = new[] { form, message };
        var turn = JsonSerializer.SerializeToElement(new { id = "turn", status = "inProgress", items });
        var page = QuestionProjection.Project("chat", [turn], true, null, false, 0);
        var question = Assert.Single(page.Questions);
        Assert.Equal(questionId, question.Id);
        Assert.Equal("turn", question.TurnId);

        var rows = items.Select(item => JsonSerializer.SerializeToElement(new { turnId = "turn", item })).ToArray();
        var timeline = TimelineProjection.Project("chat", "turn", rows, default, [], null, 0);
        var publishedReply = Assert.IsType<HistoryMessage>(Assert.Single(timeline.Events, entry => entry.Id == "reply").Message);
        var request = new AnswerRequest("11111111-1111-4111-8111-111111111111", questionId, "turn", "B");
        if (hasQuestionText)
        {
            var receipt = Assert.Single(Assert.IsType<QuestionReply[]>(publishedReply.QuestionReplies));
            Assert.Equal(questionId, receipt.QuestionId);
            Assert.Equal("A", receipt.Answer);
            Assert.Equal(receipt.Answer, question.Answer);
            Assert.Equal("question_already_answered", Assert.Throws<ApiFault>(() => QuestionAnswerRules.Validate(page, request)).Code);
        }
        else
        {
            Assert.Equal(envelope, publishedReply.Text);
            Assert.Null(publishedReply.QuestionReplies);
            Assert.Null(question.Answer);
            Assert.Equal(question, QuestionAnswerRules.Validate(page, request));
        }
    }

    [Fact(Timeout = 60000)]
    public async Task NativeActivityGoalFailureProgressAndParticipantsMatchActualLegacyAdapters()
    {
        var ct = TestContext.Current.CancellationToken; using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "native-activity-cases.json"), ct), new JsonDocumentOptions { MaxDepth = 128 }); Assert.Equal(21, fixture.RootElement.GetArrayLength()); var failures = new List<string>();
        foreach (var row in fixture.RootElement.EnumerateArray())
        {
            await using var peer = new ObservationPeer(row.GetProperty("mode").GetString() != "session") { OwnerAvailable = row.GetProperty("mode").GetString() != "fallback", Latest = row.GetProperty("latest").Clone(), Tail = row.GetProperty("items").Clone(), Goal = row.GetProperty("goalSource").Clone(), GoalError = Flag(row, "goalError"), ChildrenError = Flag(row, "childrenError") };
            peer.Native.ThreadForId = _ => row.GetProperty("metadata"); if (row.TryGetProperty("children", out var children)) { peer.Children = children.GetProperty("agents").Deserialize<SubagentSummary[]>(ApiJson.Wire)!; peer.ChildrenTruncated = Flag(children, "truncated"); }
            var epoch = await peer.Start(row.GetProperty("phase").GetString()!);
            try
            {
                if (row.TryGetProperty("error", out var expected)) { var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Source.ActivityAsync("chat", epoch, ct)); Assert.Equal(expected.GetProperty("code").GetString(), error.Code); Assert.Equal(expected.GetProperty("status").GetInt32(), error.Status); }
                else { var page = await peer.Source.ActivityAsync("chat", epoch, ct); Equal(row.GetProperty("expectedJson").GetString()!, page, row.GetProperty("name").GetString()!); }
                Assert.Equal(row.GetProperty("calls").EnumerateArray().Select(value => LegacyJson.Stringify(value)).Order(StringComparer.Ordinal), peer.Calls());
                if (row.TryGetProperty("expectedCompactJson", out var compact)) Equal(compact.GetString()!, await new ActivityQuery(peer.Source).ReadAsync("chat", epoch, ct), "legacy compact HTTP");
            }
            catch (Exception error) { failures.Add(row.GetProperty("name").GetString() + ": " + error.Message[..Math.Min(error.Message.Length, 1800)]); }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
    [Fact(Timeout = 60000)]
    public async Task NativeQuestionDiscoveryOwnerSelectionHeadTailGapsAndLiveInputMatchActualLegacyAdapters()
    {
        var ct = TestContext.Current.CancellationToken; using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "native-question-cases.json"), ct), new JsonDocumentOptions { MaxDepth = 128 }); Assert.Equal(25, fixture.RootElement.GetArrayLength()); var failures = new List<string>();
        foreach (var row in fixture.RootElement.EnumerateArray())
        {
            await using var peer = new ObservationPeer(row.GetProperty("mode").GetString() != "session") { OwnerAvailable = row.GetProperty("mode").GetString() != "fallback", Latest = row.GetProperty("latest").Clone(), Head = row.GetProperty("head").Clone(), Tail = row.GetProperty("tail").Clone(), OwnerTurnId = row.GetProperty("ownerTurnId").GetString(), ResumeState = row.GetProperty("resumeState").GetString()!, Pending = (JsonArray)ObservationPeer.Node(row.GetProperty("pending"))! };
            peer.Native.ThreadForId = _ => row.GetProperty("metadata"); var epoch = await peer.Start(row.GetProperty("phase").GetString()!); Assert.Equal(row.GetProperty("epoch").GetString(), epoch);
            try
            {
                if (row.TryGetProperty("error", out var expected)) { var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Source.QuestionsAsync("chat", epoch, ct)); Assert.Equal(expected.GetProperty("code").GetString(), error.Code); Assert.Equal(expected.GetProperty("status").GetInt32(), error.Status); }
                else Equal(row.GetProperty("expectedJson").GetString()!, await peer.Source.QuestionsAsync("chat", epoch, ct), row.GetProperty("name").GetString()!);
                var expectedCalls = row.GetProperty("calls").EnumerateArray().ToList();
                var managedTurnRead = expectedCalls.SingleOrDefault(call => call.GetProperty("method").GetString() == "thread/turns/list" && call.GetProperty("params").GetProperty("limit").GetInt32() == 1);
                if (managedTurnRead.ValueKind != JsonValueKind.Undefined && !row.TryGetProperty("error", out _))
                {
                    // Managed reads now check exact turn identity again after collection.
                    expectedCalls.Add(managedTurnRead);
                    if (row.GetProperty("tail").TryGetProperty("nextCursor", out var cursor) && cursor.ValueKind == JsonValueKind.String)
                    {
                        // The frozen peer repeats this page. The adapter must stop after the overlapping continuation.
                        var itemCall = expectedCalls.Single(call => call.GetProperty("method").GetString() == "thread/items/list");
                        var continuation = ObservationPeer.Node(itemCall)!.AsObject();
                        continuation["params"]!["cursor"] = cursor.GetString();
                        expectedCalls.Add(NativeMessagePeer.Element(continuation));
                    }
                }
                Assert.Equal(expectedCalls.Select(call => LegacyJson.Stringify(call)).Order(StringComparer.Ordinal), peer.Calls());
                Assert.All(peer.Native.Requests, request => Assert.Contains(request.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/read", "thread/turns/list", "thread/items/list" }));
            }
            catch (Exception error) { failures.Add(row.GetProperty("name").GetString() + ": " + error.Message[..Math.Min(error.Message.Length, 1800)]); }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
    [Fact(Timeout = 30000)]
    public async Task ObservationCancellationCoalescesAndCachedGraphsRemainIndependent()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new ObservationPeer(); var epoch = await peer.Start(); peer.Native.HoldThreads = true;
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct); var first = peer.Source.QuestionsAsync("chat", epoch, canceled.Token); var metadata = await peer.Native.HeldThreads.Reader.ReadAsync(ct); var second = peer.Source.QuestionsAsync("chat", epoch, ct);
        canceled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first); peer.Native.HoldThreads = false; peer.Native.Stream.Reply(metadata, new { thread = peer.Native.Thread });
        var page = await second; Assert.Single(peer.Native.Requests, request => request.GetProperty("method").GetString() == "thread/read"); page.Questions[0].Options[0] = "poisoned";
        Assert.Equal("A", (await peer.Source.QuestionsAsync("chat", epoch, ct)).Questions[0].Options[0]); Assert.Single(peer.Native.Requests, request => request.GetProperty("method").GetString() == "thread/read");
        peer.Clock.Elapsed = 5000; await peer.Source.QuestionsAsync("chat", epoch, ct); Assert.Equal(2, peer.Native.Requests.Count(request => request.GetProperty("method").GetString() == "thread/read"));
        peer.Tail = JsonSerializer.SerializeToElement(new { data = new[] { new { turnId = "turn", item = new { id = "command", type = "commandExecution", command = "synthetic", status = "completed", exitCode = 0 } } } }); peer.HoldLatest = true;
        using var activityCanceled = CancellationTokenSource.CreateLinkedTokenSource(ct); var activityOne = peer.Source.ActivityAsync("chat", epoch, activityCanceled.Token); var held = await peer.Held.Reader.ReadAsync(ct); var activityTwo = peer.Source.ActivityAsync("chat", epoch, ct);
        activityCanceled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => activityOne); peer.HoldLatest = false; peer.Native.Stream.Reply(held, peer.Latest); var activity = await activityTwo; var original = activity.Items[0].Text; activity.Items[0] = activity.Items[0] with { Text = "poisoned" };
        Assert.Equal(original, (await peer.Source.ActivityAsync("chat", epoch, ct)).Items[0].Text);
        var reads = peer.Native.Requests.Count(request => request.GetProperty("method").GetString() == "thread/goal/get"); peer.Clock.Elapsed += 2000; await peer.Source.ActivityAsync("chat", epoch, ct); Assert.Equal(reads + 1, peer.Native.Requests.Count(request => request.GetProperty("method").GetString() == "thread/goal/get"));
    }
    [Fact(Timeout = 30000)]
    public async Task ObservationAccountAndOwnerChangesRejectLateWorkAndInvalidateCachedQuestions()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new ObservationPeer(); var epoch = await peer.Start(); peer.HoldLatest = true;
        var old = peer.Source.ActivityAsync("chat", epoch, ct); var held = await peer.Held.Reader.ReadAsync(ct); peer.Native.AccountId = "workspace-two"; var current = await peer.Source.IdentityAsync(ct); Assert.NotEqual(epoch, current); peer.Status.Rows = [new("chat", "Synthetic", 0, "waiting", false, null)]; peer.HoldLatest = false;
        var fresh = await peer.Source.ActivityAsync("chat", current, ct); peer.Native.Stream.Reply(held, peer.Latest); Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => old)).Code); Assert.Equal(fresh.Revision, (await peer.Source.ActivityAsync("chat", current, ct)).Revision);
        var question = await peer.Source.QuestionsAsync("chat", current, ct); Assert.Contains("form", question.Questions[0].Id, StringComparison.Ordinal);
        peer.Head = JsonSerializer.SerializeToElement(new { data = new[] { new { item = new { id = "new-form", type = "agentMessage", questions = new[] { new { title = "New owner question" } } } } } }); peer.OwnerVersion++;
        var replaced = await peer.Source.QuestionsAsync("chat", current, ct); Assert.Equal("New owner question", replaced.Questions.Single().Question);
        using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "native-question-cases.json"), ct)); var pending = fixture.RootElement.EnumerateArray().Single(row => row.GetProperty("name").GetString() == "desktop-live-confirmation-before-large-history").GetProperty("pending"); peer.Pending = (JsonArray)ObservationPeer.Node(pending)!; peer.Questions.Invalidate();
        Assert.StartsWith("mcp-confirmation:", (await peer.Source.QuestionsAsync("chat", current, ct)).Questions.Single().Id, StringComparison.Ordinal);
        peer.Pending = []; peer.PendingVersion++; Assert.Equal("New owner question", (await peer.Source.QuestionsAsync("chat", current, ct)).Questions.Single().Question);
    }
    [Fact(Timeout = 30000)]
    public async Task ObservationReconnectWithinOneAccountCannotReuseOldCachedPages()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new ObservationPeer(); var epoch = await peer.Start(); await peer.Source.QuestionsAsync("chat", epoch, ct); await peer.Source.ActivityAsync("chat", epoch, ct);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); peer.Native.Rpc.Disconnected += () => disconnected.TrySetResult(); peer.Native.Stream.Disconnect(); await disconnected.Task.WaitAsync(ct); peer.Native.Clock.Now += TimeSpan.FromSeconds(31); Assert.Equal(epoch, await peer.Source.IdentityAsync(ct)); peer.Status.Rows = [new("chat", "Synthetic", 0, "waiting", false, null)];
        peer.Head = JsonSerializer.SerializeToElement(new { data = new[] { new { item = new { id = "new-form", type = "agentMessage", questions = new[] { new { title = "New generation" } } } } } });
        Assert.Equal("New generation", (await peer.Source.QuestionsAsync("chat", epoch, ct)).Questions.Single().Question); await peer.Source.ActivityAsync("chat", epoch, ct);
        Assert.Equal(2, peer.Native.Requests.Count(request => request.GetProperty("method").GetString() == "thread/read")); Assert.Equal(2, peer.Native.Requests.Count(request => request.GetProperty("method").GetString() == "thread/goal/get"));
    }
    [Fact(Timeout = 30000)]
    public async Task FormerQuestionOwnerCannotPublishItsLateItemPageOrPoisonTheReplacement()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new ObservationPeer(); var epoch = await peer.Start(); peer.HoldItems = true;
        var old = peer.Source.QuestionsAsync("chat", epoch, ct); var held = await peer.Held.Reader.ReadAsync(ct); peer.OwnerVersion++; peer.HoldItems = false; peer.Native.Stream.Reply(held, peer.Head);
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => old)).Code); var fresh = await peer.Source.QuestionsAsync("chat", epoch, ct); Assert.Equal("Which?", fresh.Questions.Single().Question); Assert.True(fresh.CanAnswer);
        Assert.Equal(2, peer.Native.Requests.Count(request => request.GetProperty("method").GetString() == "thread/read"));
    }
    [Fact(Timeout = 30000)]
    public async Task ObservationAdmissionIsBoundedAndSourceShutdownDrainsAllOwnedReads()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new ObservationPeer(); var epoch = await peer.Start(); peer.Native.HoldThreads = true;
        var questions = Enumerable.Range(0, 4).Select(index => peer.Source.QuestionsAsync("chat" + index, epoch, ct)).ToArray(); for (var i = 0; i < 4; i++) await peer.Native.HeldThreads.Reader.ReadAsync(ct);
        Assert.Equal("source_busy", (await Assert.ThrowsAsync<ApiFault>(() => peer.Source.QuestionsAsync("extra", epoch, ct))).Code);
        peer.HoldOwners = true; var release = peer.OwnerRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var before = peer.Native.Requests.Count; var activities = Enumerable.Range(0, 16).Select(index => peer.Source.ActivityAsync("chat" + index, epoch, ct)).ToArray();
            for (var i = 0; i < 16; i++) await peer.OwnerEntered.Reader.ReadAsync(ct);
            // All sixteen workers are held before RPC. A native slot limit
            // therefore cannot accidentally satisfy this activity assertion.
            Assert.Equal("source_busy", (await Assert.ThrowsAsync<ApiFault>(() => peer.Source.ActivityAsync("extra", epoch, ct).WaitAsync(TimeSpan.FromSeconds(2), ct))).Code); Assert.Equal(16, peer.OwnerReads); Assert.Equal(before, peer.Native.Requests.Count);
            var one = peer.Source.DisposeAsync().AsTask(); Assert.Same(one, peer.Source.DisposeAsync().AsTask()); Assert.False(one.IsCompleted); release.TrySetResult(); await one;
            foreach (var read in questions.Cast<Task>().Concat(activities)) Assert.NotNull(await Record.ExceptionAsync(() => read));
            Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => peer.Source.QuestionsAsync("chat", epoch, ct))).Code); Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => peer.Source.ActivityAsync("chat", epoch, ct))).Code);
        }
        finally { release.TrySetResult(); }
    }
    [Fact(Timeout = 30000)]
    public async Task ObservationCacheEvictsOldEntriesAndForeignTurnFailuresDoNotPoisonRetry()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new ObservationPeer(); var epoch = await peer.Start(); peer.Native.ThreadForId = id => JsonSerializer.SerializeToElement(new { id, status = new { type = "active", activeFlags = Array.Empty<string>() } });
        for (var index = 0; index < 33; index++) await peer.Source.QuestionsAsync("chat" + index, epoch, ct); await peer.Source.QuestionsAsync("chat0", epoch, ct); Assert.Equal(34, peer.Native.Requests.Count(request => request.GetProperty("method").GetString() == "thread/read"));
        for (var index = 0; index < 33; index++) await peer.Source.ActivityAsync("chat" + index, epoch, ct); await peer.Source.ActivityAsync("chat0", epoch, ct); Assert.Equal(34, peer.Native.Requests.Count(request => request.GetProperty("method").GetString() == "thread/goal/get"));
        peer.Head = peer.Tail = JsonSerializer.SerializeToElement(new { data = new[] { new { turnId = "other", item = new { id = "form", type = "agentMessage", questions = new[] { new { title = "Foreign turn" } } } } } }); peer.Activity.Invalidate(); peer.Questions.Invalidate();
        Assert.Equal("timeline_source_invalid", (await Assert.ThrowsAsync<ApiFault>(() => peer.Source.QuestionsAsync("chat", epoch, ct))).Code); Assert.Equal("timeline_source_invalid", (await Assert.ThrowsAsync<ApiFault>(() => peer.Source.ActivityAsync("chat", epoch, ct))).Code);
        peer.Head = peer.Tail = JsonSerializer.SerializeToElement(new { data = new[] { new { turnId = "turn", item = new { id = "form", type = "agentMessage", questions = new[] { new { title = "Recovered" } } } } } });
        Assert.Equal("Recovered", (await peer.Source.QuestionsAsync("chat", epoch, ct)).Questions.Single().Question); Assert.Equal("chat", (await peer.Source.ActivityAsync("chat", epoch, ct)).ThreadId);
    }
}
