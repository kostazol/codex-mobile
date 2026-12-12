using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.History;
using CodexMobile.Core.Persistence;
using Xunit;

namespace CodexMobile.Tests;

public sealed class LazyGroupProjectionTests
{
    [Fact]
    public void ContextAndComputerActivityDoNotLeakAcrossGroupsOrClaimAnOldStepIsRunning()
    {
        static TimelineEvent Tool(string id, string? action = null, string? caption = null, string status = "completed") =>
            new(id, "activity") { Activity = new(id, "tool", "Tool", "", status, false)
            { Groupable = action == "contextCompaction" ? null : true, ActionKind = action, ActionTitle = caption } };
        var marker = Tool("compact", "contextCompaction", status: "running");
        TimelineEvent[] events = [Tool("first", "computerUse", "Checking settings"), Tool("second", "computerUse", status: "running"),
            marker, Tool("github", "github"), Tool("other")];
        HistoryIndexEntry Build(string status) => LazyGroupProjection.Build("epoch", "chat",
            new HistoryTurn("turn", status, null, [], false), "revision", events, false, 1);
        var live = Build("inProgress");
        Assert.Equal(3, live.Root.Length);
        Assert.True(live.Root[0].Group!.Running);
        Assert.Null(live.Root[0].Group!.ActionTitle);
        Assert.Null(live.Root[2].Group!.ActionKind);
        Assert.Equal("running", live.Root[1].Activity!.Status);
        foreach (var status in new[] { "completed", "failed", "interrupted" })
            Assert.Equal("unknown", Assert.Single(Build(status).Root, e => e.Id == "compact").Activity!.Status);
        Assert.Equal("running", marker.Activity!.Status);
    }

    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for actual legacy lazy-group fixtures.");
    private static void Equal(JsonElement expected, object value, string name)
    {
        var left = LegacyJson.Stringify(expected); var right = LegacyJson.Stringify(JsonSerializer.SerializeToElement(value, ApiJson.Wire));
        Assert.True(left == right, name + ": expected " + left[..Math.Min(left.Length, 900)] + "; actual " + right[..Math.Min(right.Length, 900)]);
    }
    [Fact(Timeout = 45000)]
    public async Task LazyGroupsHashesHierarchyAndTopPaginationMatchActualLegacyIndexer()
    {
        var ct = TestContext.Current.CancellationToken; using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "lazy-projection-cases.json"), ct)); Assert.Equal(17, fixture.RootElement.GetArrayLength()); var failures = new List<string>();
        foreach (var row in fixture.RootElement.EnumerateArray())
        {
            try
            {
                var turn = row.GetProperty("turn").Deserialize<HistoryTurn>(ApiJson.Wire)!; var events = row.GetProperty("events").Deserialize<TimelineEvent[]>(ApiJson.Wire)!;
                var entry = LazyGroupProjection.Build(row.GetProperty("epoch").GetString()!, "chat", turn, row.GetProperty("fingerprint").GetString()!, events, row.TryGetProperty("partial", out var partial) && partial.GetBoolean(), row.GetProperty("now").GetInt64());
                Equal(row.GetProperty("entry"), new { root = entry.Root, groups = entry.Groups.Select(pair => new object[] { pair.Key, pair.Value }).ToArray(), entry.Size, entry.Partial }, row.GetProperty("name").GetString()!);
                foreach (var response in row.GetProperty("responses").EnumerateArray())
                {
                    var group = response.GetProperty("groupId").ValueKind == JsonValueKind.Null ? null : response.GetProperty("groupId").GetString(); var cursor = response.GetProperty("cursor").ValueKind == JsonValueKind.Null ? null : response.GetProperty("cursor").GetString(); var nodes = group is null ? entry.Root : entry.Groups[group];
                    if (response.TryGetProperty("error", out var expected)) { var error = Assert.Throws<ApiFault>(() => LazyGroupProjection.Response(entry, nodes, cursor, group)); Assert.Equal(expected.GetProperty("code").GetString(), error.Code); Assert.Equal(expected.GetProperty("status").GetInt32(), error.Status); }
                    else { using var expectedJson = JsonDocument.Parse(CompleteHistoryExpectations.Read(row, response)); Equal(expectedJson.RootElement, LazyGroupProjection.Response(entry, nodes, cursor, group), "disclosed page"); }
                }
            }
            catch (Exception error) { failures.Add(row.GetProperty("name").GetString() + ": " + error.Message[..Math.Min(error.Message.Length, 1800)]); }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
    [Fact]
    public void DisclosedPageOwnsItsNestedMessagesAndRejectsCrossGroupCursors()
    {
        var events = Enumerable.Range(0, 80).Select(index => new TimelineEvent("user" + index, "message") { Message = new("user" + index, "user", "Request", false) { Questions = [new("q", "Which?", ["A", "B"], false)] } }).ToArray(); var turn = new HistoryTurn("turn", "inProgress", null, [], false);
        var entry = LazyGroupProjection.Build("epoch", "chat", turn, "fingerprint", events, false, 1); var page = LazyGroupProjection.Response(entry, entry.Root); Assert.NotNull(page.OlderCursor);
        page.Events[0].Message!.Questions![0].Options[0] = "poisoned"; Assert.Equal("A", LazyGroupProjection.Response(entry, entry.Root).Events[0].Message!.Questions![0].Options[0]);
        Assert.Equal("group_changed", Assert.Throws<ApiFault>(() => LazyGroupProjection.Response(entry, entry.Root, page.OlderCursor, new string('a', 64))).Code);
    }
}
