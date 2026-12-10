using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Composer;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class ProjectlessLifecycleSource : ICodexSource, IChatLifecycleSource
{
    internal int Creations;
    public Capabilities Capabilities => new() { CreateThreads = true };
    public SourceHealth Health => new("ready", null);
    public Task<string> IdentityAsync(CancellationToken ct) => Task.FromResult("epoch");
    public async Task<ThreadSummary> CreateThreadAsync(CreateThreadRequest input, CommandContext authority, CancellationToken ct)
    {
        await authority.Admit(); authority.Check(); Creations++;
        return new("projectless-created", "New chat", 1000, "idle", false, null) { ProjectId = null };
    }
    public Task RenameThreadAsync(string id, RenameThreadRequest input, CommandContext authority, CancellationToken ct) => throw new NotSupportedException();
    public Task<string> ThreadNameAsync(string id, string epoch, CancellationToken ct) => throw new NotSupportedException();
    public Task<ThreadSummary> BranchThreadAsync(string id, BranchRequest input, BranchCheckpoints hooks, ThreadSummary? known, CommandContext authority, CancellationToken ct) => throw new NotSupportedException();
    public void InvalidateChats(string epoch) { }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class ProjectlessNativePeer : IAsyncDisposable
{
    internal NativeSourcePeer Native { get; } = new();
    internal CatalogState State { get; } = new(Path.GetTempPath());
    internal NativeCatalog Catalog { get; }
    internal NativeSessionConnection Sessions { get; }
    internal NativeChatLifecycle Chats { get; }
    internal JsonObject From { get; } = new() { ["id"] = "old-projectless", ["name"] = "Earlier", ["projectId"] = null, ["updatedAt"] = 1000, ["status"] = new JsonObject { ["type"] = "idle" } };
    internal JsonObject Target { get; } = new() { ["id"] = "new-projectless", ["name"] = "", ["projectId"] = null, ["updatedAt"] = 1001, ["status"] = new JsonObject { ["type"] = "idle" } };
    internal bool LoseAcknowledgement, DropPersistedProject, InvalidDefaultDirectory;
    internal ProjectlessNativePeer(IDesktopThreadActivityTool? desktop = null)
    {
        Native.ThreadForId = id => JsonSerializer.SerializeToElement(id == "old-projectless" ? From : Target);
        Catalog = new(Native.Context, Native.Observations, Native.Clock, State, projectAssignments: desktop); Sessions = new(Native.Context, Native.Rpc, Native.Observations);
        // A broken project-membership journal cannot block a creation that has
        // no project intent to synchronize to Desktop.
        Chats = new(Native.Context, Native.Observations, Catalog, Sessions, Native.Clock,
            new CreationMemberships { PrepareError = new IOException("Unused project storage.") });
        Native.ExtraSend = (stream, request) =>
        {
            var method = request.GetProperty("method").GetString();
            switch (method)
            {
                case "project/list": stream.Reply(request, new { data = new[] { new { id = "p1", name = "Project" } }, nextCursor = (string?)null }); break;
                case "thread/list": stream.Reply(request, new { data = new[] { JsonSerializer.SerializeToElement(Target) }, nextCursor = (string?)null }); break;
                case "thread/turns/list": stream.Reply(request, new { data = new[] { new { id = "turn" } } }); break;
                case "thread/start":
                    if (LoseAcknowledgement) { stream.Disconnect(); break; }
                    stream.Reply(request, new { thread = JsonSerializer.SerializeToElement(Target), cwd = InvalidDefaultDirectory ? Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()) : Path.GetTempPath(), model = "synthetic" }); break;
                case "thread/name/set": Target["name"] = "New chat"; if (DropPersistedProject) Target.Remove("projectId"); stream.Reply(request, new { }); break;
                default: throw new InvalidOperationException("Unexpected standalone creation operation: " + method);
            }
        };
    }
    internal async Task<ThreadSummary> Create(string? from = null)
    {
        var ct = TestContext.Current.CancellationToken;
        var authority = new CommandContext(await Native.Context.IdentityAsync(ct), "synthetic", () => Task.CompletedTask, () => { });
        return await Chats.CreateThreadAsync(new(Guid.NewGuid().ToString(), FromThreadId: from, Projectless: true), authority, ct);
    }
    public async ValueTask DisposeAsync() { await Chats.DisposeAsync(); await Sessions.DisposeAsync(); await Catalog.DisposeAsync(); await Native.DisposeAsync(); }
}

public sealed class ProjectlessCreationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeStandaloneCreationMaterializesWithoutInheritingProjectOrWorkspaceAndAppearsInTheFolder(bool fromCurrentChat)
    {
        await using var peer = new ProjectlessNativePeer(); var created = await peer.Create(fromCurrentChat ? "old-projectless" : null);
        Assert.Null(created.Project); Assert.Null(created.ProjectId); Assert.Equal("New chat", created.Title);
        var start = Assert.Single(peer.Native.Requests, row => row.GetProperty("method").GetString() == "thread/start").GetProperty("params");
        Assert.Equal(JsonValueKind.Null, start.GetProperty("projectId").ValueKind); Assert.Equal(0, start.GetProperty("runtimeWorkspaceRoots").GetArrayLength()); Assert.False(start.TryGetProperty("cwd", out _));
        Assert.DoesNotContain(peer.Native.Requests, row => row.GetProperty("method").GetString() is "thread/resume" or "turn/start" or "project/read");
        var epoch = await peer.Native.Context.IdentityAsync(TestContext.Current.CancellationToken);
        var page = await peer.Catalog.ThreadsAsync(epoch, null, new(null, true), TestContext.Current.CancellationToken);
        Assert.Equal(created.Id, Assert.Single(page.Recent).Id);
    }

    [Theory]
    [InlineData("project")]
    [InlineData("unknown-project")]
    [InlineData("missing-project")]
    [InlineData("desktop-project")]
    public async Task AChangedOrUnknownOriginRefusesProjectlessCreationBeforeNativeDispatch(string membership)
    {
        await using var peer = new ProjectlessNativePeer();
        if (membership == "missing-project") peer.From.Remove("projectId");
        else if (membership != "desktop-project") peer.From["projectId"] = membership == "project" ? "p1" : "gone";
        else peer.State.Saved = JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["local-projects"] = new { }, ["thread-project-assignments"] = new Dictionary<string, object> { ["old-projectless"] = new { projectKind = "local", projectId = "p1" } } });
        var fault = await Assert.ThrowsAsync<ApiFault>(() => peer.Create("old-projectless")); Assert.Equal("project_changed", fault.Code);
        Assert.DoesNotContain(peer.Native.Requests, row => row.GetProperty("method").GetString() == "thread/start");
    }

    [Fact]
    public async Task ExplicitDesktopProjectlessChoiceOverridesOlderNativeProjectMembership()
    {
        var desktop = new NativeCatalogTests.DesktopProjectHistory(new Dictionary<string, string>()) { Unavailable = true };
        await using var peer = new ProjectlessNativePeer(desktop); peer.From["projectId"] = "p1";
        peer.State.Saved = JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["local-projects"] = new { }, ["thread-project-assignments"] = new { }, ["projectless-thread-ids"] = new[] { "old-projectless" } });
        Assert.Null((await peer.Create("old-projectless")).ProjectId);
        Assert.Empty(desktop.AssignmentCallers);
    }

    [Theory]
    [InlineData("named", "project_changed")]
    [InlineData("unavailable", "project_membership_unverified")]
    [InlineData("absent", "project_membership_unverified")]
    [InlineData("projectless", null)]
    public async Task NativeNullOriginWithoutASavedAssignmentRequiresExactDesktopEvidence(string membership, string? refusal)
    {
        const string origin = "old-projectless";
        var assignments = new Dictionary<string, string> { ["unrelated"] = "p1" };
        if (membership == "named") assignments[origin] = "desktop-only-project";
        var desktop = new NativeCatalogTests.DesktopProjectHistory(assignments)
        {
            Unavailable = membership == "unavailable",
            Projectless = membership == "projectless" ? [origin] : []
        };
        await using var peer = new ProjectlessNativePeer(desktop);
        peer.State.Saved = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["local-projects"] = new { },
            ["thread-project-assignments"] = new { unrelated = new { projectKind = "local", projectId = "p1" } }
        });

        if (refusal is null)
        {
            Assert.Null((await peer.Create(origin)).ProjectId);
            Assert.Single(peer.Native.Requests, row => row.GetProperty("method").GetString() == "thread/start");
        }
        else
        {
            var failure = await Assert.ThrowsAsync<ApiFault>(() => peer.Create(origin));
            Assert.Equal(409, failure.Status);
            Assert.Equal(refusal, failure.Code);
            Assert.DoesNotContain(peer.Native.Requests, row => row.GetProperty("method").GetString() == "thread/start");
        }
        Assert.Equal((origin, "turn"), Assert.Single(desktop.AssignmentCallers));
    }

    [Theory]
    [InlineData("lost-ack")]
    [InlineData("missing-persisted-membership")]
    [InlineData("missing-default-directory")]
    public async Task AnUnconfirmedStandaloneCreationRemainsUncertain(string failure)
    {
        await using var peer = new ProjectlessNativePeer(); peer.LoseAcknowledgement = failure == "lost-ack"; peer.DropPersistedProject = failure == "missing-persisted-membership"; peer.InvalidDefaultDirectory = failure == "missing-default-directory";
        var fault = await Assert.ThrowsAsync<ApiFault>(() => peer.Create()); Assert.Equal("command_outcome_unknown", fault.Code);
        Assert.Single(peer.Native.Requests, row => row.GetProperty("method").GetString() == "thread/start");
    }

    [Fact]
    public async Task ExplicitProjectlessCreationUsesTheAuthenticatedDurableReceiptAndNeverRedispatches()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); var state = Path.Combine(directory.Root, "state");
        var raw = JsonSerializer.Serialize(new { operationId = Guid.NewGuid().ToString(), projectless = true, fromThreadId = "old-projectless" });
        DeviceSession saved; string accepted;
        var source = new ProjectlessLifecycleSource();
        await using (var server = new ServerFixture { OverrideSource = source, StateDirectory = state })
        {
            server.UseRealHttp(); var (phone, session) = await server.Phone(); using var client = phone; saved = session;
            using var response = await client.PostAsync("/v1/threads", new StringContent(raw, Encoding.UTF8, "application/json"), ct);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode); accepted = await response.Content.ReadAsStringAsync(ct);
            using var result = JsonDocument.Parse(accepted); Assert.Equal("accepted", result.RootElement.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, result.RootElement.GetProperty("thread").GetProperty("projectId").ValueKind);
            using var again = await client.PostAsync("/v1/threads", new StringContent(raw, Encoding.UTF8, "application/json"), ct);
            Assert.Equal(accepted, await again.Content.ReadAsStringAsync(ct)); Assert.Equal(1, source.Creations);
        }
        var reopenedSource = new ProjectlessLifecycleSource();
        await using var reopened = new ServerFixture { OverrideSource = reopenedSource, StateDirectory = state }; using var next = reopened.CreateClient();
        next.DefaultRequestHeaders.Authorization = new("Bearer", saved.AccessToken);
        using var replay = await next.PostAsync("/v1/threads", new StringContent(raw, Encoding.UTF8, "application/json"), ct);
        Assert.Equal(accepted, await replay.Content.ReadAsStringAsync(ct)); Assert.Equal(0, reopenedSource.Creations);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"projectless\":false}")]
    [InlineData("{\"projectless\":\"true\"}")]
    [InlineData("{\"projectless\":null}")]
    [InlineData("{\"projectId\":\"p1\",\"projectless\":true}")]
    [InlineData("{\"projectId\":null,\"projectless\":true}")]
    [InlineData("{\"projectless\":true,\"cwd\":\"C:\\\\elsewhere\"}")]
    public async Task MissingAmbiguousOrUntrustedCreationTargetsRefuseBeforeNativeCreation(string fields)
    {
        var ct = TestContext.Current.CancellationToken; var source = new ProjectlessLifecycleSource(); await using var server = new ServerFixture { OverrideSource = source };
        var (phone, _) = await server.Phone(); using var client = phone; var raw = JsonNode.Parse(fields)!.AsObject(); raw["operationId"] = Guid.NewGuid().ToString();
        using var response = await client.PostAsync("/v1/threads", new StringContent(raw.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); Assert.Equal(0, source.Creations);
    }

    [Fact]
    public async Task NativeExplicitNullMembershipAppearsInProjectlessFolderWithoutReclassifyingUnknownChats()
    {
        var ct = TestContext.Current.CancellationToken;
        var saved = new Dictionary<string, object> { ["local-projects"] = new { }, ["thread-project-assignments"] = new Dictionary<string, object> { ["assigned"] = new { projectKind = "local", projectId = "p1" }, ["unknown-assignment"] = new { projectKind = "local", projectId = "gone" } }, ["projectless-thread-ids"] = new[] { "desktop-projectless" } };
        await using var peer = new CatalogPeer(new CatalogState(Path.GetTempPath()) { Saved = JsonSerializer.SerializeToElement(saved) });
        peer.Threads = [JsonSerializer.SerializeToElement(new { id = "native-projectless", name = "New chat", updatedAt = 100, projectId = (string?)null }), JsonSerializer.SerializeToElement(new { id = "assigned", updatedAt = 99, projectId = (string?)null }), JsonSerializer.SerializeToElement(new { id = "unknown-assignment", updatedAt = 98, projectId = (string?)null }), JsonSerializer.SerializeToElement(new { id = "missing", updatedAt = 97 }), JsonSerializer.SerializeToElement(new { id = "unknown-project", updatedAt = 96, projectId = "gone" }), JsonSerializer.SerializeToElement(new { id = "desktop-projectless", updatedAt = 95, projectId = "p1" })];
        var epoch = await peer.Source.IdentityAsync(ct); var page = await peer.Catalog.ThreadsAsync(epoch, null, new(null, true), ct);
        Assert.Equal(new[] { "native-projectless", "desktop-projectless" }, page.Recent.Select(row => row.Id));
        Assert.All(page.Recent, row => { Assert.Null(row.ProjectId); Assert.Null(row.Project); });
    }
}
