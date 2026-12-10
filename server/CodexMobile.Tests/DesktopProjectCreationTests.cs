using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Chats;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class CreationMemberships : IChatProjectMemberships
{
    internal TaskCompletionSource Recorded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Durable { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Exception? PrepareError;
    internal Exception? RecordError;
    internal string? PreparedDesktopId = "legacy";
    internal string? Id, Project, Operation;
    public Task<DesktopProjectTarget> PrepareAsync(NativeReadScope scope, string projectId, CancellationToken ct)
    { if (PrepareError is not null) throw PrepareError; Project = projectId; return Task.FromResult(new DesktopProjectTarget(projectId, PreparedDesktopId)); }
    public async Task RecordAsync(NativeReadScope scope, DesktopProjectTarget target, string id, string operationId, CommandContext authority, CancellationToken ct)
    {
        await authority.Admit(); authority.Check(); Id = id; Operation = operationId; Recorded.SetResult();
        if (RecordError is not null) throw RecordError;
        await Durable.Task.WaitAsync(ct);
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class DesktopProjectCreationTests
{
    private static JsonElement Ordinary(JsonDocument cases) => cases.RootElement.GetProperty("native").EnumerateArray().First(row =>
        row.GetProperty("kind").GetString() == "create" && !row.TryGetProperty("error", out _));

    [Theory(Timeout = 30000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreationFromDesktopOnlyProjectRequiresTheExactCurrentProject(bool matches)
    {
        var ct = TestContext.Current.CancellationToken;
        using var cases = await ChatLifecycleTests.Cases(ct);
        var row = Ordinary(cases);
        var state = new CatalogState(row.GetProperty("root").GetString()!)
        {
            Saved = JsonSerializer.SerializeToElement(new Dictionary<string, object>
            {
                ["local-projects"] = new { },
                ["thread-project-assignments"] = new { unrelated = new { projectKind = "local", projectId = "p1" } }
            })
        };
        var nativeProjects = new[]
        {
            JsonSerializer.SerializeToElement(new { id = "p1", name = "Synthetic project", metadata = new Dictionary<string, string> { ["codex.localProjectId"] = "desktop-project" } }),
            JsonSerializer.SerializeToElement(new { id = "p2", name = "Other project", metadata = new Dictionary<string, string> { ["codex.localProjectId"] = "other-project" } })
        };
        var desktop = new NativeCatalogTests.DesktopProjectHistory(new Dictionary<string, string> { ["chat"] = matches ? "desktop-project" : "other-project" });
        await using var peer = new LifecyclePeer(row, projectAssignments: desktop, projectState: state, nativeProjects: nativeProjects);
        peer.Metadata["projectId"] = null;
        peer.Metadata["source"] = "appServer";
        var input = row.GetProperty("input").Deserialize<CreateThreadRequest>(ApiJson.Wire)! with { FromThreadId = "chat" };
        var authority = await peer.Authority(ct);
        if (matches)
        {
            var created = await peer.Chats.CreateThreadAsync(input, authority, ct);
            Assert.Equal("p1", created.ProjectId);
            Assert.Equal(2, peer.Writes.Count);
        }
        else
        {
            var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Chats.CreateThreadAsync(input, authority, ct));
            Assert.Equal("project_changed", error.Code);
            Assert.Empty(peer.Writes);
        }
        Assert.Equal(("chat", "turn"), Assert.Single(desktop.Callers));
    }

    [Theory(Timeout = 30000)]
    [InlineData("equal", "native")]
    [InlineData("metadata", "desktop")]
    [InlineData("host-map", "desktop")]
    [InlineData("metadata", "different")]
    [InlineData("metadata", "projectless")]
    [InlineData("metadata", "unprepared")]
    [InlineData("none", "desktop")]
    [InlineData("conflict", "desktop")]
    public async Task CreationWithMissingSavedAssignmentsRequiresFreshExplicitProjectIdentity(string mapping, string source)
    {
        var ct = TestContext.Current.CancellationToken;
        using var cases = await ChatLifecycleTests.Cases(ct);
        var row = Ordinary(cases);
        var nativeId = "p1";
        var desktopId = mapping == "equal" ? nativeId : "legacy";
        var state = new CatalogState(row.GetProperty("root").GetString()!);
        var stateFields = new Dictionary<string, object> { ["local-projects"] = new { } };
        if (mapping == "host-map")
            stateFields["app-server-project-id-by-legacy-project-id-by-host"] = new Dictionary<string, object>
            { ["local:" + Path.TrimEndingDirectorySeparator(state.ProfileHome)] = new { legacy = "p1" } };
        if (source == "projectless") stateFields["projectless-thread-ids"] = new[] { "chat" };
        state.Saved = JsonSerializer.SerializeToElement(stateFields);
        var nativeProjects = new[] { ProjectRow("p1", mapping is "metadata" or "conflict" ? desktopId : null),
            ProjectRow("p2", mapping == "conflict" ? desktopId : "other-desktop") };
        var history = new NativeCatalogTests.DesktopProjectHistory(new Dictionary<string, string> { ["chat"] = desktopId, ["catalog-seed"] = desktopId })
        { Projects = [new(desktopId, "local", "local") { Name = "Desktop project" }, new("other-desktop", "local", "local") { Name = "Other" }] };
        var memberships = new CreationMemberships { PreparedDesktopId = source == "unprepared" ? null : desktopId };
        memberships.Durable.SetResult();
        await using var peer = new LifecyclePeer(row, memberships, history, state, nativeProjects);
        peer.Metadata["projectId"] = source == "native" ? nativeId : source == "different" ? "p2" : null;
        peer.Metadata["source"] = "appServer";
        var input = row.GetProperty("input").Deserialize<CreateThreadRequest>(ApiJson.Wire)! with { ProjectId = desktopId, FromThreadId = "chat" };
        var authority = await peer.Authority(ct);

        string? refusal = (mapping, source) switch
        {
            ("conflict", _) => "projects_unavailable",
            ("none", _) or (_, "unprepared") => "desktop_project_changed",
            (_, "different" or "projectless") => "project_changed",
            _ => null
        };
        if (refusal is not null)
        {
            var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Chats.CreateThreadAsync(input, authority, ct));
            Assert.Equal(refusal, error.Code);
            Assert.Empty(peer.Writes);
            return;
        }

        var catalog = await peer.Source.ProjectsAsync(authority.Epoch, null, "Desktop project", ct);
        Assert.Equal(new Project(desktopId, "Desktop project"), Assert.Single(catalog.Projects));
        var created = await peer.Chats.CreateThreadAsync(input, authority, ct);
        Assert.Equal(desktopId, created.ProjectId);
        Assert.Equal("Desktop project", created.Project);
        Assert.Equal(nativeId, memberships.Project);
        Assert.Equal(created.Id, memberships.Id);
        var reads = peer.Native.Requests.Where(request => request.GetProperty("method").GetString() is "project/read" or "thread/start").ToArray();
        Assert.Equal(new[] { "project/read", "thread/start" }, reads.Select(request => request.GetProperty("method").GetString()));
        Assert.All(reads, request => Assert.Equal(nativeId, request.GetProperty("params").GetProperty("projectId").GetString()));
        Assert.Equal(2, peer.Writes.Count);

        static JsonElement ProjectRow(string id, string? desktopId) => JsonSerializer.SerializeToElement(new
        {
            id, name = id == "p1" ? "Desktop project" : "Other", metadata = desktopId is null ? null : new Dictionary<string, string> { ["codex.localProjectId"] = desktopId }
        });
    }

    [Fact]
    public async Task CreationAcknowledgementWaitsForTheExactDurableDesktopMembershipIntent()
    {
        var ct = TestContext.Current.CancellationToken; using var cases = await ChatLifecycleTests.Cases(ct); var row = Ordinary(cases);
        var memberships = new CreationMemberships(); await using var peer = new LifecyclePeer(row, memberships);
        var input = row.GetProperty("input").Deserialize<CreateThreadRequest>(ApiJson.Wire)!;
        var creating = peer.Chats.CreateThreadAsync(input, await peer.Authority(ct), ct);
        await memberships.Recorded.Task.WaitAsync(ct); Assert.False(creating.IsCompleted);
        memberships.Durable.SetResult(); var created = await creating;
        Assert.Equal(created.Id, memberships.Id); Assert.Equal(input.ProjectId, memberships.Project); Assert.Equal(input.OperationId, memberships.Operation);
        Assert.Equal(2, peer.Writes.Count); Assert.DoesNotContain(peer.Native.Requests, x => x.GetProperty("method").GetString() is "thread/resume" or "turn/start");
    }

    [Fact]
    public async Task UnavailableIntentStorageRefusesBeforeCreatingAnotherNativeChat()
    {
        var ct = TestContext.Current.CancellationToken; using var cases = await ChatLifecycleTests.Cases(ct); var row = Ordinary(cases);
        var memberships = new CreationMemberships { PrepareError = new ApiFault(503, "project_membership_storage_unavailable", "Synthetic storage refusal.") };
        await using var peer = new LifecyclePeer(row, memberships);
        var authority = await peer.Authority(ct);
        Assert.Equal("project_membership_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => peer.Chats.CreateThreadAsync(row.GetProperty("input").Deserialize<CreateThreadRequest>(ApiJson.Wire)!, authority, ct))).Code);
        Assert.Empty(peer.Writes);
    }

    [Fact]
    public async Task FailureAfterNativeCreationRemainsUncertainInsteadOfFalseSuccess()
    {
        var ct = TestContext.Current.CancellationToken; using var cases = await ChatLifecycleTests.Cases(ct); var row = Ordinary(cases);
        var memberships = new CreationMemberships { RecordError = new IOException("Synthetic lost persistence acknowledgement.") }; await using var peer = new LifecyclePeer(row, memberships);
        var authority = await peer.Authority(ct);
        Assert.Equal("command_outcome_unknown", (await Assert.ThrowsAsync<ApiFault>(() => peer.Chats.CreateThreadAsync(row.GetProperty("input").Deserialize<CreateThreadRequest>(ApiJson.Wire)!, authority, ct))).Code);
        Assert.Equal(2, peer.Writes.Count); Assert.NotNull(memberships.Id);
    }
}
