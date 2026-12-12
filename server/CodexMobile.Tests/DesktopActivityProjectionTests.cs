using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Infrastructure.Codex.History;
using Xunit;

namespace CodexMobile.Tests;

public sealed class DesktopActivityProjectionTests
{
    private static JsonElement Entry(object item, long? startedAtMs = null, long? completedAtMs = null) =>
        JsonSerializer.SerializeToElement(new { turnId = "turn", item, startedAtMs, completedAtMs });

    private static JsonElement Project(JsonElement entry, string? turnStatus = null) =>
        JsonSerializer.SerializeToElement(Assert.Single(ActivityProjection.Project([entry], turnStatus: turnStatus).Items), ApiJson.Wire);

    private static JsonElement Tool(string server, string tool, object? arguments, string type = "mcpToolCall") =>
        Entry(new { id = "tool", type, server, tool, arguments, status = "completed", result = "private-result" });

    [Theory]
    [InlineData(1L, null, null, "running")]
    [InlineData(1L, null, "inProgress", "running")]
    [InlineData(1L, null, "completed", "unknown")]
    [InlineData(1L, null, "failed", "unknown")]
    [InlineData(null, null, "completed", "unknown")]
    [InlineData(null, 2L, null, "completed")]
    [InlineData(1L, 2L, "inProgress", "completed")]
    public void CompactionUsesOnlyItemLifecycleEvidence(long? started, long? completed, string? turnStatus, string expected)
    {
        var entry = Entry(new { id = "compact", type = "contextCompaction", status = "failed", text = "private-summary" }, started, completed);
        var value = Project(entry, turnStatus);
        Assert.Equal("tool", value.GetProperty("kind").GetString());
        Assert.Equal("Context compaction", value.GetProperty("title").GetString());
        Assert.Equal("contextCompaction", value.GetProperty("actionKind").GetString());
        Assert.Equal("", value.GetProperty("text").GetString());
        Assert.Equal(expected, value.GetProperty("status").GetString());
        Assert.False(value.TryGetProperty("groupable", out _));
        Assert.False(value.TryGetProperty("actionTitle", out _));
        Assert.DoesNotContain("private-summary", value.GetRawText());
    }

    [Fact]
    public void CompactionKeepsItsTimelineIdentityAndChangesRevisionOnCompletion()
    {
        var compact = new { id = "compact", type = "contextCompaction" };
        TimelinePage Page(long? completed) => TimelineProjection.Project("chat", "turn", [Entry(compact, 1, completed)], default, [], null, 0);
        var active = Page(null);
        var done = Page(2);
        Assert.False(active.Truncated);
        Assert.False(done.Truncated);
        Assert.Equal("compact", Assert.Single(active.Events).Id);
        Assert.Equal("running", Assert.Single(active.Events).Activity?.Status);
        Assert.Equal("compact", Assert.Single(done.Events).Id);
        Assert.Equal("completed", Assert.Single(done.Events).Activity?.Status);
        Assert.NotEqual(active.Revision, done.Revision);
    }

    [Fact]
    public void ComputerUseProjectsOnlyTheJsDisplayTitle()
    {
        const string title = "Проверяю список чатов";
        var value = Project(Tool("cua_repl", "js", new { title, code = "private-code", other = new { title = "private-nested" } }));
        Assert.Equal("cua_repl / js", value.GetProperty("title").GetString());
        Assert.Equal("computerUse", value.GetProperty("actionKind").GetString());
        Assert.Equal(title, value.GetProperty("actionTitle").GetString());
        Assert.True(value.GetProperty("groupable").GetBoolean());
        Assert.DoesNotContain("private-", value.GetRawText());
        var boundary = new string('я', 80);
        Assert.Equal(boundary, Project(Tool("cua_repl", "js", new { title = boundary })).GetProperty("actionTitle").GetString());
        Assert.False(Project(Tool("cua_repl", "js", new { title = boundary + "я" })).TryGetProperty("actionTitle", out _));
    }

    [Fact]
    public void NonDisplayArgumentsDoNotBecomeATitle()
    {
        object?[] invalid = [null, """{"title":"private-json"}""", new { title = 42 }, new { title = new[] { "private-list" } },
            new { nested = new { title = "private-nested" } }, new { Title = "private-case" }, new { code = "private-code" }];
        foreach (var arguments in invalid)
        {
            var value = Project(Tool("cua_repl", "js", arguments));
            Assert.False(value.TryGetProperty("actionTitle", out _));
            Assert.DoesNotContain("private-", value.GetRawText());
        }
    }

    [Theory]
    [InlineData("  ")]
    [InlineData("Line one\nLine two")]
    [InlineData("Hidden\u2028line")]
    [InlineData("Misleading\u202etext")]
    [InlineData("await tab.click()")]
    [InlineData("https://example.invalid/path?key=test")]
    [InlineData("Bearer syntheticToken")]
    [InlineData("<script>bad</script>")]
    public void UnsafeTitleIsOmitted(string title) =>
        Assert.False(Project(Tool("cua_repl", "js", new { title })).TryGetProperty("actionTitle", out _));

    [Theory]
    [InlineData("cua_repl", "js_reset", "computerUse")]
    [InlineData("github", "search", "github")]
    [InlineData("codex_apps", "github_search", "github")]
    [InlineData("codex_apps", "not_github_search", null)]
    [InlineData("codex_apps", "github_", null)]
    [InlineData("other", "github_search", null)]
    [InlineData("other_cua_repl", "js", null)]
    public void OnlyExactMcpIntegrationsReceiveActionMetadata(string server, string tool, string? expected)
    {
        var value = Project(Tool(server, tool, new { title = "private-title", code = "private-code" }));
        Assert.Equal(server + " / " + tool, value.GetProperty("title").GetString());
        if (expected is null) Assert.False(value.TryGetProperty("actionKind", out _));
        else Assert.Equal(expected, value.GetProperty("actionKind").GetString());
        Assert.False(value.TryGetProperty("actionTitle", out _));
        Assert.DoesNotContain("private-", value.GetRawText());
        var dynamicCall = Project(Tool(server, tool, new { title = "private-title" }, "dynamicToolCall"));
        Assert.False(dynamicCall.TryGetProperty("actionKind", out _));
        Assert.False(dynamicCall.TryGetProperty("actionTitle", out _));
    }
}
