using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex.History;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace CodexMobile.Tests;

public sealed class HistoryProjectionTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for actual legacy history fixtures.");
    private static JsonElement[] Array(JsonElement input) => input.EnumerateArray().ToArray();
    private static AttachmentContext Context(JsonElement input)
    {
        if (!input.TryGetProperty("context", out var value)) return new();
        string? Text(string field) => value.TryGetProperty(field, out var part) && part.ValueKind == JsonValueKind.String ? part.GetString() : null;
        return new(Text("cwd"), Text("uploadsDirectory"), Text("codexHome"), Text("desktopTempDirectory"));
    }
    private static object[] Media(JsonElement item, AttachmentContext context) => MessageMedia.SourceAttachments(item, context).Select(value =>
    {
        var row = new Dictionary<string, object?>(); if (value.WorkspaceLink) row["workspaceLink"] = true; row["descriptor"] = value.Descriptor;
        if (value.ImageView) row["imageView"] = true; row["source"] = new { type = value.Source.Type, value = value.Source.Value }; return (object)row;
    }).ToArray();
    [Fact(Timeout = 30000)]
    public async Task HistoryMediaMessagesQuestionsActivityAndTurnsMatchActualLegacyProductionHelpers()
    {
        using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "history-cases.json"), TestContext.Current.CancellationToken));
        Assert.True(fixture.RootElement.GetArrayLength() >= 100); var failures = new List<string>();
        foreach (var row in fixture.RootElement.EnumerateArray())
        {
            var input = row.GetProperty("input"); var context = Context(input); var kind = row.GetProperty("kind").GetString(); var name = row.GetProperty("name").GetString();
            object? Project() => kind switch
            {
                "media" => Media(input.GetProperty("item"), context),
                "message" => MessageProjection.Project(input.GetProperty("item"), "fallback", context),
                "primary" => Primary(input, context),
                "safe-name" => MessageMedia.SafeName(input.GetProperty("value").GetString()!),
                "managed" => MessageMedia.ManagedTextAttachment(input.GetProperty("value").GetString()!, context),
                "questions" => MessageProjection.Questions(input.GetProperty("item")),
                "replies" => MessageProjection.Replies(input.GetProperty("value").GetString()!),
                "prefix" => AttachmentText.Parse(input.GetProperty("value").GetString()!, JsonSerializer.Deserialize<AttachmentCandidate[]>(input.GetProperty("candidates"), ApiJson.Wire)!, path => MessageMedia.ManagedTextAttachment(path, context), new(0, 0, _ => false, _ => false)),
                "activity" => ActivityProjection.Project(Array(input.GetProperty("rows")), input.GetProperty("limit").GetInt32(), input.TryGetProperty("turnStatus", out var status) && status.ValueKind == JsonValueKind.String ? status.GetString() : null, input.GetProperty("textBytes").GetInt32(), context),
                "failure" => ActivityProjection.Failure(input.GetProperty("turn")),
                "turn" => HistoryProjection.Turn(input.GetProperty("turn"), context),
                "page" => HistoryProjection.Page(input.GetProperty("id").GetString()!, JsonSerializer.Deserialize<HistoryTurn[]>(input.GetProperty("turns"), ApiJson.Wire)!, input.GetProperty("nextCursor").GetString(), input.GetProperty("now").GetInt64()),
                _ => throw new InvalidOperationException("Unknown history fixture kind.")
            };
            try
            {
                using var expected = JsonDocument.Parse(CompleteHistoryExpectations.Read(row)); var actual = JsonSerializer.SerializeToElement(Project(), ApiJson.Wire);
                var left = LegacyJson.Stringify(expected.RootElement); var right = LegacyJson.Stringify(actual);
                if (left != right) failures.Add(name + ": expected " + left[..Math.Min(left.Length, 600)] + " actual " + right[..Math.Min(right.Length, 600)]);
            }
            catch (Exception error) { failures.Add(name + ": " + error.GetType().Name + " " + error.Message); }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(12)) + "\nTotal differences: " + failures.Count);
    }
    private static object Primary(JsonElement input, AttachmentContext context)
    { var value = MessageMedia.PrimaryInputText(Array(input.GetProperty("content")), context); return new { value.Text, value.Prefix }; }
    [Fact]
    public void NativeMediaAuthorityAndManagedRootsNeverSerializeOrFormatAsOrdinaryPublicData()
    {
        var source = new NativeMediaSource("file", "private-native-only"); var context = new AttachmentContext("private-native-only", "private-native-only", "private-native-only", "private-native-only");
        var attachment = new NativeAttachment(new("id", "item", "Display", "image", null, true, null), source, imageView: true);
        foreach (var value in new object[] { source, context, attachment })
        {
            Assert.DoesNotContain("private-native-only", JsonSerializer.Serialize(value, ApiJson.Wire)); Assert.DoesNotContain("private-native-only", value.ToString()!);
        }
    }
    [Fact(Timeout = 30000)]
    public async Task ActualHttpSerializerPreservesClippedUtf16WithoutChangingClosedRequestParsing()
    {
        await using var fixture = new ServerFixture(); using var client = fixture.CreateClient();
        var options = fixture.Services.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
        var input = new string('a', 159) + "\ud83d";
        var descriptor = new HistoryAttachment("id", "item", input, "file", null, true, null) { Size = null };
        var serialized = JsonSerializer.Serialize(descriptor, options); Assert.Contains("\\ud83d", serialized, StringComparison.Ordinal); Assert.DoesNotContain("�", serialized);
        Assert.Equal(input, JsonSerializer.Deserialize<HistoryAttachment>(serialized, ApiJson.Wire)!.Name);
        foreach (var value in new[] { "\"\\\b\f\n\r\t\0", "Ω🙂", "\ud800", "\udc00", "\ud800x\udc00", "\u2028\u2029" })
            Assert.Equal(value, JsonSerializer.Deserialize<string>(JsonSerializer.Serialize(value, ApiJson.Wire), ApiJson.Wire));
        Assert.Equal(input, JsonSerializer.Deserialize<HistoryAttachment>(serialized, ApiJson.Requests)!.Name);
        var wrongType = serialized.Replace("\"id\":\"id\"", "\"id\":1", StringComparison.Ordinal); Assert.NotEqual(serialized, wrongType);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<HistoryAttachment>(wrongType, ApiJson.Requests));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await client.PostAsync("/v1/auth/refresh", new StringContent("{\"refreshToken\":\"x\",\"operationId\":\"x\",\"extra\":true}", System.Text.Encoding.UTF8, "application/json"), TestContext.Current.CancellationToken)).StatusCode);
    }
    [Fact]
    public void HistoryPageBudgetKeepsMessageIdentityAndDoesNotMutateTheInputArrays()
    {
        var messages = Enumerable.Range(0, 10).Select(index => new HistoryMessage("m" + index, "user", new string('\u0001', 2048), false)
        { Attachments = [new("id", "item", new string('\u0001', 160), "file", null, true, null) { Size = null }] }).ToArray();
        var activity = Enumerable.Range(0, 20).Select(index => new ActivityItem("a" + index, "tool", "Tool", new string('\u0001', 2048), "completed", false)).ToArray();
        var turn = new HistoryTurn("turn", "completed", null, messages, false) { Activity = activity, ActivityTruncated = false }; var turns = new[] { turn };
        var page = HistoryProjection.Page("thread", turns, null, 1); Assert.True(page.Truncated); Assert.True(page.Turns[0].ActivityTruncated); Assert.Empty(page.Turns[0].Activity!);
        Assert.Same(turn, turns[0]); Assert.Equal(20, turn.Activity!.Length); Assert.All(messages, message => Assert.Single(message.Attachments!));
        Assert.Equal(messages.Select(message => message.Id), page.Turns[0].Messages.Select(message => message.Id));
    }
}
