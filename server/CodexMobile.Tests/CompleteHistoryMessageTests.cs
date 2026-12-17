using System.Net.Http.Json;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.History;
using CodexMobile.Infrastructure.Codex.History;
using Xunit;

namespace CodexMobile.Tests;

public sealed class CompleteHistoryMessageTests
{
    private static readonly string Body = string.Concat(Enumerable.Repeat("Полная строка 🙂 [источник](https://example.invalid)\n| A | B |\n| --- | --- |\n| один | два |\n", 2200)) + "\nFINAL_END_не_потерять";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SummaryAndTimelinePreserveEveryMessageByte(bool user)
    {
        var item = user ? JsonSerializer.SerializeToElement<object>(new { id = "message", type = "userMessage", content = new[] { new { type = "text", text = Body } } })
            : JsonSerializer.SerializeToElement<object>(new { id = "message", type = "agentMessage", text = Body });
        var turn = HistoryProjection.Turn(JsonSerializer.SerializeToElement(new { id = "turn", status = "completed", items = new[] { item } }));
        var summary = HistoryProjection.Page("chat", [turn], null, 1);
        var timeline = TimelineProjection.Project("chat", "turn", [item], default, [], null, 1);
        foreach (var message in new[] { MessageProjection.Project(item, "fallback"), summary.Turns.Single().Messages.Single(), timeline.Events.Single().Message! })
        { Assert.Equal(Body, message.Text); Assert.False(message.Truncated); Assert.Equal("message", message.Id); }
        HistoryQuery.ValidatePage("chat", summary);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AttachmentOverflowKeepsCompleteMessageTextWithoutMarkingItTruncated(bool user)
    {
        using var directory = new TestDirectory();
        var links = Enumerable.Range(1, 9).Select(index => $"[Source {index}](<source-{index}.cs>)");
        var body = user ? Body : string.Join("\n", links) + "\n\n" + Body;
        var item = user
            ? JsonSerializer.SerializeToElement(new
            {
                id = "message", type = "userMessage",
                content = new object[] { new { type = "text", text = body } }.Concat(
                    Enumerable.Range(1, 9).Select(index => new { type = "localImage", path = Path.Combine(directory.Root, $"image-{index}.png") }))
            })
            : JsonSerializer.SerializeToElement(new { id = "message", type = "agentMessage", text = body });
        var context = new AttachmentContext(Cwd: directory.Root);
        var turnSource = JsonSerializer.SerializeToElement(new { id = "turn", status = "completed", items = new[] { item } });
        var summary = HistoryProjection.Page("chat", [HistoryProjection.Turn(turnSource, context)], null, 1);
        var timeline = TimelineProjection.Project("chat", "turn", [item], default, [], context, 1);

        foreach (var message in new[] { summary.Turns.Single().Messages.Single(), timeline.Events.Single().Message! })
        {
            Assert.Equal(body, message.Text);
            Assert.Equal(8, message.Attachments!.Length);
            Assert.True(message.AttachmentsTruncated);
            Assert.False(message.Truncated);
            if (user)
            {
                Assert.Null(message.AdditionalWorkspaceLinks);
                Assert.Null(message.AdditionalWorkspaceLinksTruncated);
            }
            else
            {
                Assert.Equal("source-9.cs", Assert.Single(message.AdditionalWorkspaceLinks!).Name);
                Assert.False(message.AdditionalWorkspaceLinksTruncated);
            }
        }
        Assert.True(summary.Truncated);
        Assert.True(timeline.Truncated);
    }

    [Fact]
    public void AssistantLinksBeyondLegacyLimitSurviveSummaryTimelineAndGroupedReads()
    {
        using var directory = new TestDirectory();
        var context = new AttachmentContext(Cwd: directory.Root);
        var external = Enumerable.Range(1, 20).Select(index => $"[Web {index}](https://example.invalid/{index})");
        var repeated = Enumerable.Repeat("[Alias](<first.png>)", 20);
        var files = Enumerable.Range(2, 8).Select(index => $"[Screenshot {index}](<screen-{index}.png>)");
        var body = string.Join("\n", external.Concat(repeated).Concat(files).Append("[Review](<review.md>)").Append("[Prototype](<prototype.html>)"));
        var earlier = JsonSerializer.SerializeToElement(new { id = "earlier", type = "agentMessage", text = body });
        var final = JsonSerializer.SerializeToElement(new { id = "final", type = "agentMessage", text = body });
        var turnSource = JsonSerializer.SerializeToElement(new { id = "turn", status = "completed", items = new[] { earlier, final } });
        var turn = HistoryProjection.Turn(turnSource, context);
        var timeline = TimelineProjection.Project("chat", "turn", [earlier, final], default, [], context, 1);
        var grouped = LazyGroupProjection.Build("epoch", "chat", turn, "fingerprint", timeline.Events, false, 1);
        var group = Assert.Single(grouped.Root, value => value.Group is not null);
        var disclosed = LazyGroupProjection.Response(grouped, grouped.Groups[group.Id], groupId: group.Id);
        var messages = new[]
        {
            turn.Messages.Last(),
            timeline.Events.Last().Message!,
            LazyGroupProjection.Response(grouped, grouped.Root).Events.Last().Message!,
            Assert.Single(disclosed.Events).Message!
        };
        foreach (var message in messages)
        {
            Assert.Equal(body, message.Text);
            Assert.Equal(8, message.Attachments!.Length);
            Assert.True(message.AttachmentsTruncated);
            Assert.Equal("first.png", message.Attachments[0].Name);
            Assert.Equal(new[] { "screen-9.png", "review.md", "prototype.html" },
                message.AdditionalWorkspaceLinks!.Select(link => link.Name));
            Assert.All(message.AdditionalWorkspaceLinks!, link => Assert.True(link.CanOpen));
            Assert.False(message.AdditionalWorkspaceLinksTruncated);
        }
    }

    [Fact]
    public void OversizedStructuredReplyRetainsItsEntireSourceEnvelope()
    {
        var id = JsonSerializer.Serialize(new object[] { "request_user_input_async", "q", 0 });
        var envelope = "<send_user_message_question_reply>" + JsonSerializer.Serialize(new { questionItemId = id, question = "Which?", answer = new string('A', 17000) + "ANSWER_END" }) + "</send_user_message_question_reply>";
        var item = JsonSerializer.SerializeToElement(new { id = "reply", type = "userMessage", content = new[] { new { type = "text", text = envelope } } });
        var projected = MessageProjection.Project(item, "reply");
        Assert.Equal(envelope, projected.Text); Assert.Null(projected.QuestionReplies);
    }

    [Fact]
    public void OversizedGroupMessageStaysWholeAndEarlierMessagesRemainPageable()
    {
        var events = Enumerable.Range(0, 3).Select(index => new TimelineEvent("m" + index, "message") { Message = new("m" + index, "assistant", Body, false) }).ToArray();
        var entry = LazyGroupProjection.Build("epoch", "chat", new("turn", "inProgress", null, [], false), "fingerprint", events, false, 1);
        var result = new List<TimelineEvent>(); string? cursor = null;
        do
        {
            var page = LazyGroupProjection.Response(entry, entry.Root, cursor);
            Assert.False(page.Truncated); Assert.All(page.Events, value => { Assert.Equal(Body, value.Message!.Text); Assert.False(value.Message.Truncated); });
            result.InsertRange(0, page.Events); cursor = page.OlderCursor;
        } while (cursor is not null);
        Assert.Equal(events.Select(value => value.Id), result.Select(value => value.Id));
        Assert.All(entry.Root, value => Assert.Equal(Body, value.Message!.Text));
    }

    [Fact(Timeout = 30000)]
    public async Task GroupedHttpHistoryAndExplicitDisclosurePreserveLongAnswers()
    {
        var ct = TestContext.Current.CancellationToken; var peer = new LazyHistoryPeer();
        var user = new HistoryMessage("user", "user", "Request", false);
        var final = new HistoryMessage("final", "assistant", Body, false);
        var commentary = new HistoryMessage("commentary", "assistant", Body + "\nCOMMENTARY_END", false);
        peer.History = (id, _, _) => Task.FromResult(LazyHistoryPeer.Page(id, [new("turn", "completed", null, [user, final], false)]));
        peer.Events = (id, turn, _, _) => Task.FromResult(LazyHistoryPeer.EventPage(id, turn, [new(user.Id, "message") { Message = user }, new(commentary.Id, "message") { Message = commentary }, new(final.Id, "message") { Message = final }]));
        await using var server = new ServerFixture { OverrideSource = peer }; var (phone, _) = await server.Phone(); using var client = phone;
        var page = (await client.GetFromJsonAsync<HistoryPage>("/v1/threads/chat/turns?view=desktop", ApiJson.Wire, ct))!;
        Assert.Equal(Body, page.Turns.Single().Messages.Last().Text);
        Assert.False(page.Turns.Single().Messages.Last().Truncated);
        var outline = page.Turns.Single().Outline!;
        Assert.Equal(Body, outline.Events.Last().Message!.Text);
        Assert.DoesNotContain(outline.Events, value => value.Id == commentary.Id);
        var earlier = (await client.GetFromJsonAsync<TimelinePage>("/v1/threads/chat/turns/turn/events?view=desktop&cursor=" + Uri.EscapeDataString(outline.OlderCursor!), ApiJson.Wire, ct))!;
        var group = earlier.Events.Single(value => value.Group is not null).Id;
        var disclosed = (await client.GetFromJsonAsync<TimelinePage>("/v1/threads/chat/turns/turn/groups/" + group, ApiJson.Wire, ct))!;
        Assert.Equal(commentary.Text, disclosed.Events.Single().Message!.Text);
        Assert.False(disclosed.Events.Single().Message!.Truncated);
    }
}
