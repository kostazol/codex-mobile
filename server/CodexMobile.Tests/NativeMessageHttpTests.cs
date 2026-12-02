using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeMessageHttpTests
{
    [Theory(Timeout = 60000)]
    [InlineData(433, 15, false)]
    [InlineData(1919, 64, true)]
    public async Task ManagedAnswerHttpFindsAnOlderActiveFormAndRecognizesItsNewerReceipt(int questionRank, int expectedPages, bool exceedsPageBudget)
    {
        const string route = "/v1/threads/chat/questions";
        const string turnId = "turn", questionItemId = "call_older_form";
        const int limit = 30;
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeMessagePeer(await NativeMessageTests.Case("session", "active", ct));
        var send = peer.Native.ExtraSend!;
        var receipts = new List<object>();
        var background = Enumerable.Range(1, questionRank - 1).Reverse().Select(index => (object)new
        {
            turnId,
            item = new { id = $"activity-{index}", type = "agentMessage", text = "Synthetic progress" }
        }).Append(new
        {
            turnId,
            item = new { id = questionItemId, type = "agentMessage", delivery = "async", questions = new[] { new { title = "Which environment?", options = new[] { "A", "B" } } } }
        }).Concat(Enumerable.Range(1, exceedsPageBudget ? limit : 0).Reverse().Select(index => (object)new
        {
            turnId,
            item = new { id = $"older-activity-{index}", type = "agentMessage", text = "Synthetic older activity" }
        })).ToArray();
        peer.Native.ExtraSend = (stream, frame) =>
        {
            var method = frame.GetProperty("method").GetString();
            var parameters = frame.GetProperty("params");
            if (method == "thread/items/list")
            {
                Assert.Equal("chat", parameters.GetProperty("threadId").GetString());
                Assert.Equal(turnId, parameters.GetProperty("turnId").GetString());
                Assert.Equal("desc", parameters.GetProperty("sortDirection").GetString());
                Assert.Equal(limit, parameters.GetProperty("limit").GetInt32());
                var offset = parameters.TryGetProperty("cursor", out var cursor) ? int.Parse(cursor.GetString()!) : 0;
                var rows = receipts.Concat(background).Skip(offset).Take(limit).ToArray();
                stream.Reply(frame, new { data = rows, nextCursor = offset + rows.Length < receipts.Count + background.Length ? (offset + rows.Length).ToString() : null });
                return;
            }
            if (method == "turn/steer")
            {
                Assert.Equal(turnId, parameters.GetProperty("expectedTurnId").GetString());
                var input = parameters.GetProperty("input").Clone();
                receipts.Add(new { turnId, item = new { id = "committed-answer", type = "steeringUserMessage", status = "accepted", input } });
            }
            send(stream, frame);
        };
        await using var server = new ServerFixture { OverrideSource = peer.Source };
        server.UseRealHttp();
        var (phone, _) = await server.Phone();
        using var client = phone;

        var pending = (await client.GetFromJsonAsync<QuestionPage>(route, ApiJson.Wire, ct))!;
        var question = Assert.Single(pending.Questions);
        Assert.Equal("[\"request_user_input_async\",\"call_older_form\",0]", question.Id);
        Assert.Equal(turnId, question.TurnId);
        Assert.Equal(new[] { "A", "B" }, question.Options);
        Assert.Null(question.Answer);
        Assert.True(pending.CanAnswer);
        Assert.Equal(exceedsPageBudget, pending.Truncated);
        Assert.Equal(expectedPages, peer.Native.Requests.Count(frame => frame.GetProperty("method").GetString() == "thread/items/list"));

        var answer = new AnswerRequest(Guid.NewGuid().ToString(), question.Id, question.TurnId, "B");
        using var submitted = await client.PostAsJsonAsync(route + "/respond", answer, ApiJson.Wire, ct);
        submitted.EnsureSuccessStatusCode();
        Assert.Equal(CommandState.Accepted, (await submitted.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!.Status);
        var dispatch = Assert.Single(peer.Native.Requests, frame => frame.GetProperty("method").GetString() == "turn/steer");
        Assert.Equal(QuestionAnswerRules.Text(question, "B"), dispatch.GetProperty("params").GetProperty("input")[0].GetProperty("text").GetString());
        Assert.DoesNotContain(peer.Native.Requests, frame => frame.GetProperty("method").GetString() is "model/list" or "thread/resume" or "thread/settings/update" or "turn/start");

        var settled = (await client.GetFromJsonAsync<QuestionPage>(route, ApiJson.Wire, ct))!;
        Assert.Equal("B", Assert.Single(settled.Questions).Answer);
        using var stale = await client.PostAsJsonAsync(route + "/respond", answer with { OperationId = Guid.NewGuid().ToString() }, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("question_already_answered", (await stale.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!.Error);
        Assert.Single(peer.Native.Requests, frame => frame.GetProperty("method").GetString() == "turn/steer");
    }

    [Theory(Timeout = 60000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManagedAnswerHttpRefusesWhenTheValidatedTurnEndsBeforeDispatch(bool replacement)
    {
        const string route = "/v1/threads/chat/questions";
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeMessagePeer(await NativeMessageTests.Case("session", "active", ct));
        var send = peer.Native.ExtraSend!;
        var readThread = peer.Native.ThreadForId!;
        var answerRead = false;
        var turnChanged = false;
        peer.Native.ThreadForId = id =>
        {
            if (!answerRead) return readThread(id);
            // The answer passed its fresh question check. Change the turn during send admission.
            turnChanged = true;
            if (replacement) return readThread(id);
            var idle = NativeMessagePeer.Node(readThread(id))!.AsObject();
            idle["status"]!["type"] = "idle";
            return NativeMessagePeer.Element(idle);
        };
        var submitting = false;
        peer.Native.ExtraSend = (stream, frame) =>
        {
            switch (frame.GetProperty("method").GetString())
            {
                case "thread/items/list" when submitting:
                    answerRead = true;
                    break;
                case "thread/turns/list" when replacement && turnChanged:
                    stream.Reply(frame, new { data = new[] { new { id = "new-turn", status = "inProgress" } } });
                    return;
            }
            send(stream, frame);
        };
        await using var server = new ServerFixture { OverrideSource = peer.Source };
        server.UseRealHttp();
        var (phone, _) = await server.Phone();
        using var client = phone;
        var question = Assert.Single((await client.GetFromJsonAsync<QuestionPage>(route, ApiJson.Wire, ct))!.Questions);
        var answer = new AnswerRequest(Guid.NewGuid().ToString(), question.Id, question.TurnId, "B");
        submitting = true;
        using var response = await client.PostAsJsonAsync(route + "/respond", answer, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("question_changed", (await response.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!.Error);
        Assert.DoesNotContain(peer.Native.Requests, frame => frame.GetProperty("method").GetString() is "turn/start" or "turn/steer" or "thread/resume" or "thread/settings/update");
    }

    [Fact(Timeout = 60000)]
    public async Task AnswerHttpRefusesWhenRoutingFindsADesktopOwnerForAnotherTurn()
    {
        const string route = "/v1/threads/chat/questions";
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeMessagePeer(await NativeMessageTests.Case("desktop", "active", ct));
        await using var server = new ServerFixture { OverrideSource = peer.Source };
        server.UseRealHttp();
        var (phone, _) = await server.Phone();
        using var client = phone;
        var question = Assert.Single((await client.GetFromJsonAsync<QuestionPage>(route, ApiJson.Wire, ct))!.Questions);
        peer.ActiveOwnerTurnId = "replacement-turn";
        var answer = new AnswerRequest(Guid.NewGuid().ToString(), question.Id, question.TurnId, "B");
        using var response = await client.PostAsJsonAsync(route + "/respond", answer, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("question_changed", (await response.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))!.Error);
        Assert.True(peer.OwnerReads > 0);
        Assert.Empty(peer.Writes);
    }

    [Fact(Timeout = 60000)]
    public async Task OrdinaryAnswerHttpUsesNativeQuestionsAndMessageEngineWithDurableAckOrLostAckReplay()
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var lost in new[] { false, true })
        {
            var row = await NativeMessageTests.Case("session", lost ? "lost-ack" : "active", ct);
            // A question belongs to an active turn even in the missing-ACK case.
            var caseData = row.EnumerateObject().ToDictionary(pair => pair.Name, pair => (object?)pair.Value.Clone(), StringComparer.Ordinal);
            var config = NativeMessagePeer.Node(row.GetProperty("config"))!.AsObject(); config["active"] = true; caseData["config"] = config;
            var metadata = NativeMessagePeer.Node(row.GetProperty("metadata"))!.AsObject(); metadata["status"]!["type"] = "active"; caseData["metadata"] = metadata;
            // Keep the raw resume mode's UTF-16 keys: the fixture seam is native JSON.
            using var nativeCase = JsonDocument.Parse(NativeJson.Serialize(caseData));
            await using var peer = new NativeMessagePeer(nativeCase.RootElement);
            await using var server = new ServerFixture { OverrideSource = peer.Source }; server.UseRealHttp();
            var (phone, _) = await server.Phone(); using var client = phone;
            var page = (await client.GetFromJsonAsync<QuestionPage>("/v1/threads/chat/questions", ApiJson.Wire, ct))!;
            Assert.True(page.CanAnswer); var question = Assert.Single(page.Questions); Assert.Equal("Which?", question.Question);
            var request = new AnswerRequest(Guid.NewGuid().ToString(), question.Id, question.TurnId, "A");
            using var response = await client.PostAsJsonAsync("/v1/threads/chat/questions/respond", request, ApiJson.Wire, ct);
            if (lost)
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                using var error = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct)); Assert.Equal("codex_unavailable", error.RootElement.GetProperty("error").GetString());
                peer.Native.Clock.Now = peer.Native.Clock.Now.AddSeconds(1);
            }
            else { response.EnsureSuccessStatusCode(); Assert.Equal(CommandState.Accepted, (await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!.Status); }
            using var replay = await client.PostAsJsonAsync("/v1/threads/chat/questions/respond", request, ApiJson.Wire, ct); replay.EnsureSuccessStatusCode();
            var result = (await replay.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!; Assert.Equal(CommandAction.Answer, result.Action); Assert.Equal(lost ? CommandState.Uncertain : CommandState.Accepted, result.Status);
            var dispatch = Assert.Single(peer.Native.Requests, value => value.GetProperty("method").GetString() == "turn/steer");
            Assert.Equal(request.OperationId, dispatch.GetProperty("params").GetProperty("clientUserMessageId").GetString());
            var text = dispatch.GetProperty("params").GetProperty("input")[0].GetProperty("text").GetString()!;
            Assert.StartsWith("<send_user_message_question_reply>\n", text, StringComparison.Ordinal); Assert.EndsWith("\n</send_user_message_question_reply>", text, StringComparison.Ordinal);
            using var envelope = JsonDocument.Parse(text.Split('\n')[1]); Assert.Equal(request.QuestionId, envelope.RootElement[0].GetProperty("questionItemId").GetString()); Assert.Equal("Which?", envelope.RootElement[0].GetProperty("question").GetString()); Assert.Equal("A", envelope.RootElement[0].GetProperty("answer").GetString());
            Assert.DoesNotContain("PRIVATE_MODE_", await replay.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
        }
    }
    [Fact(Timeout = 60000)]
    public async Task OrdinaryAnswerHttpCancellationCannotAbandonANativeMessageAndReplayDoesNotResend()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new NativeMessagePeer(await NativeMessageTests.Case("session", "active", ct)) { HoldStart = true };
        await using var server = new ServerFixture { OverrideSource = peer.Source }; server.UseRealHttp(); var (phone, _) = await server.Phone(); using var client = phone;
        var page = (await client.GetFromJsonAsync<QuestionPage>("/v1/threads/chat/questions", ApiJson.Wire, ct))!; var question = Assert.Single(page.Questions);
        var request = new AnswerRequest(Guid.NewGuid().ToString(), question.Id, question.TurnId, "B"); using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sending = client.PostAsJsonAsync("/v1/threads/chat/questions/respond", request, ApiJson.Wire, canceled.Token); var native = await peer.Started.Reader.ReadAsync(ct);
        canceled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        peer.Native.Stream.Reply(native, new { turnId = "turn" });
        using var replay = await client.PostAsJsonAsync("/v1/threads/chat/questions/respond", request, ApiJson.Wire, ct); replay.EnsureSuccessStatusCode();
        Assert.Equal(CommandState.Accepted, (await replay.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!.Status);
        Assert.Single(peer.Native.Requests, value => value.GetProperty("method").GetString() == "turn/steer");
    }
}
