using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Chats;
using Xunit;

namespace CodexMobile.Tests;

public sealed class DesktopProjectToolsTests
{
    private sealed class EndpointFixture(SharedDesktopProjectOwner? owner, params int[] processIds) : IDesktopProjectEndpointSource
    {
        private readonly string[] names = processIds.Select(_ => "codex-app-tools-" + Guid.NewGuid().ToString("D")).ToArray();
        public SharedDesktopProjectOwner? Owner { get; set; } = owner;
        public bool OwnerUnavailable { get; init; }
        public List<FixtureDesktopStream> Connections { get; } = [];

        public SharedDesktopProjectOwner? ReadSharedOwner() => OwnerUnavailable ? throw DesktopProjectToolsTransport.Unavailable() : Owner;
        public string[] Discover() => names;
        public Task<Stream> ConnectAsync(string name, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(names[Connections.Count], name);
            var stream = new FixtureDesktopStream();
            Connections.Add(stream);
            return Task.FromResult<Stream>(stream);
        }

        public int ServerProcessId(Stream stream) => processIds[Connections.IndexOf((FixtureDesktopStream)stream)];
    }

    private static SharedDesktopProjectOwner SharedOwner() => new(42, new DateTime(2026, 12, 5, 1, 0, 0, DateTimeKind.Utc), 1);

    private sealed class HistoryEndpoints(bool managed) : IDesktopProjectEndpointSource
    {
        public SharedDesktopProjectOwner Owner { get; set; } = SharedOwner();
        public FixtureDesktopFactory Pipes { get; } = new();
        public SharedDesktopProjectOwner? ReadSharedOwner() => managed ? Owner : null;
        public string[] Discover() => ["endpoint"];
        public Task<Stream> ConnectAsync(string name, CancellationToken ct) => Pipes.ConnectAsync(ct);
        public int ServerProcessId(Stream stream) => Owner.ProcessId;
    }

    [Theory(Timeout = 15000)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task HistoryReusesOnlyAPinnedPipeAndChecksItsOwnerOnEveryPage(bool managed, bool replaced)
    {
        var ct = TestContext.Current.CancellationToken;
        var endpoints = new HistoryEndpoints(managed);
        var opened = Channel.CreateUnbounded<FixtureDesktopStream>();
        endpoints.Pipes.Create = () => { var stream = new FixtureDesktopStream(); opened.Writer.TryWrite(stream); return stream; };
        var tools = new DesktopProjectTools(new DesktopProjectToolsTransport(endpoints, requireSharedDesktopOwner: true));
        var reading = tools.ProjectHistoryAsync("caller", "turn", ct);
        var projects = await opened.Reader.ReadAsync(ct);
        var first = await opened.Reader.ReadAsync(ct);
        var firstRequest = await first.Next("tools/call", ct);
        Reply(first, firstRequest, Content(new { threads = new[] { ListedThread("first") }, nextCursor = "older" }));
        Reply(projects, await projects.Next("tools/call", ct), LocalCatalog());
        var second = managed ? first : await opened.Reader.ReadAsync(ct);
        var secondRequest = await second.Next("tools/call", ct);
        Assert.NotEqual(firstRequest["id"]!.GetValue<string>(), secondRequest["id"]!.GetValue<string>());
        Assert.Equal("older", secondRequest["params"]!["arguments"]!["cursor"]!.GetValue<string>());
        if (replaced) endpoints.Owner = endpoints.Owner with { SessionId = 2 };
        Reply(second, secondRequest, Content(new { threads = new[] { ListedThread("second") } }));
        if (replaced)
            Assert.Equal("desktop_project_history_incomplete", (await Assert.ThrowsAsync<ApiFault>(() => reading)).Code);
        else
            Assert.Equal(2, (await reading).Assignments.Count);
        Assert.Equal(managed ? 2 : 3, endpoints.Pipes.Connections.Count);
        Assert.All(endpoints.Pipes.Connections, stream => Assert.True(stream.Closed));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedTransportSelectsVerifiedDesktopFromTwoEndpoints(bool sharedFirst)
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = SharedOwner();
        var fixture = sharedFirst ? new EndpointFixture(owner, owner.ProcessId, 20) : new EndpointFixture(owner, 20, owner.ProcessId);
        var tools = new DesktopProjectTools(new DesktopProjectToolsTransport(fixture, requireSharedDesktopOwner: true));

        var read = tools.ProjectsAsync("thread", "turn", ct);
        Assert.Equal(2, fixture.Connections.Count);
        var selected = fixture.Connections[sharedFirst ? 0 : 1];
        var other = fixture.Connections[sharedFirst ? 1 : 0];
        Assert.True(other.Closed);
        Assert.Empty(other.Methods);
        var request = await selected.Next("tools/call", ct);
        Reply(selected, request, Content(new
        {
            schemaVersion = 2,
            projects = new[] { new { projectId = "project", label = "Project", projectKind = "local", hostId = "local" } }
        }));
        Assert.Equal("project", Assert.Single(await read).Id);
    }

    [Theory]
    [InlineData(20, 21)]
    [InlineData(42, 42)]
    public async Task SharedTransportRefusesWrongPeerOrTwoEndpointsForTheSameOwner(int firstPid, int secondPid)
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = new EndpointFixture(SharedOwner(), firstPid, secondPid);
        var tools = new DesktopProjectTools(new DesktopProjectToolsTransport(fixture, requireSharedDesktopOwner: true));
        var admissions = 0;

        var failure = await Assert.ThrowsAsync<ApiFault>(() => Assign(tools, () => { admissions++; return Task.CompletedTask; }, ct));
        Assert.Equal("desktop_projects_unavailable", failure.Code);
        Assert.Equal(0, admissions);
        Assert.Equal(2, fixture.Connections.Count);
        Assert.All(fixture.Connections, stream => { Assert.True(stream.Closed); Assert.Empty(stream.Methods); });
    }

    [Fact]
    public async Task SharedTransportRejectsStaleOwnerBeforeUsingAnySingletonEndpoint()
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = new EndpointFixture(null, 20) { OwnerUnavailable = true };
        var transport = new DesktopProjectToolsTransport(fixture, requireSharedDesktopOwner: true);

        Assert.Equal("desktop_projects_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => transport.ConnectAsync(ct))).Code);
        Assert.Empty(fixture.Connections);
    }

    [Fact]
    public async Task HistoryCannotCombineAProjectListAndPagesFromSuccessiveSharedOwners()
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = SharedOwner();
        var fixture = new EndpointFixture(owner, owner.ProcessId);
        var transport = new DesktopProjectToolsTransport(fixture, requireSharedDesktopOwner: true);
        var history = transport.ForHistory();
        fixture.Owner = owner with { StartedAtUtc = owner.StartedAtUtc.AddSeconds(1) };
        var error = await Assert.ThrowsAsync<ApiFault>(() => history.ConnectAsync(ct));
        Assert.Equal("desktop_projects_unavailable", error.Code);
        var refused = Assert.Single(fixture.Connections);
        Assert.True(refused.Closed);
        Assert.Empty(refused.Methods);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransportKeepsSingletonForAnOrdinaryOrIndependentSharedProfile(bool shared)
    {
        var ct = TestContext.Current.CancellationToken;
        var fixture = new EndpointFixture(null, 20);
        var transport = new DesktopProjectToolsTransport(fixture, requireSharedDesktopOwner: shared);

        await using var connection = await transport.ConnectAsync(ct);
        Assert.Same(Assert.Single(fixture.Connections), connection);
        transport.VerifyConnection(connection);
    }

    [Fact]
    public async Task SharedTransportRechecksSamePidCreationIdentityAfterWriteAdmission()
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = SharedOwner();
        var fixture = new EndpointFixture(owner, owner.ProcessId);
        var tools = new DesktopProjectTools(new DesktopProjectToolsTransport(fixture, requireSharedDesktopOwner: true));
        var failure = await Assert.ThrowsAsync<ApiFault>(() => Assign(tools, () =>
        {
            fixture.Owner = owner with { StartedAtUtc = owner.StartedAtUtc.AddSeconds(1) };
            return Task.CompletedTask;
        }, ct));

        Assert.Equal("desktop_projects_unavailable", failure.Code);
        var refused = Assert.Single(fixture.Connections);
        Assert.True(refused.Closed);
        Assert.Empty(refused.Methods);
    }

    [Fact]
    public async Task SharedTransportFencesWriteReceiptWhenTheDesktopOwnerChangesAfterDispatch()
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = SharedOwner();
        var fixture = new EndpointFixture(owner, owner.ProcessId);
        var tools = new DesktopProjectTools(new DesktopProjectToolsTransport(fixture, requireSharedDesktopOwner: true));

        var write = Assign(tools, () => Task.CompletedTask, ct);
        var stream = Assert.Single(fixture.Connections);
        var request = await stream.Next("tools/call", ct);
        fixture.Owner = owner with { SessionId = 2 };
        Reply(stream, request, Content(new { source = "codex", hostId = "local", threadId = "thread", projectId = "project" }));

        Assert.Equal("desktop_project_outcome_unknown", (await Assert.ThrowsAsync<ApiFault>(() => write)).Code);
        Assert.Single(stream.Methods);
        Assert.True(stream.Closed);
    }

    private static void Reply(FixtureDesktopStream stream, System.Text.Json.Nodes.JsonObject request, object result, string? id = null)
        => stream.Feed(JsonSerializer.Serialize(new { id = id ?? request["id"]!.GetValue<string>(), jsonrpc = "2.0", result }, ApiJson.Wire));
    private static object Content(object value) => new { success = true, contentItems = new[] { new { type = "inputText", text = JsonSerializer.Serialize(value, ApiJson.Wire) } } };
    private static JsonObject ListedThread(string id = "thread") => new() { ["id"] = id, ["kind"] = "codex", ["hostId"] = "local", ["projectId"] = "project" };
    private static Task Assign(DesktopProjectTools tools, Func<Task> admit, CancellationToken ct) =>
        tools.AssignAsync("thread", "project", "turn", Guid.NewGuid().ToString(), admit, ct);
    private static Task Archive(DesktopProjectTools tools, Func<Task> admit, CancellationToken ct) =>
        Assert.IsAssignableFrom<IDesktopArchiveTools>(tools).ArchiveAsync("thread", "turn", Guid.NewGuid().ToString(), admit, ct);

    [Theory]
    [InlineData("unassigned", true, null)]
    [InlineData("different-project", true, "project")]
    [InlineData("omitted", false, null)]
    [InlineData("foreign-host", false, null)]
    [InlineData("archived", false, null)]
    [InlineData("malformed", false, null)]
    [InlineData("duplicate", false, null)]
    [InlineData("missing-thread", false, null)]
    public async Task ExactAssignmentDistinguishesExplicitNullFromUnverifiedHistory(string kind, bool observed, string? projectId)
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureDesktopFactory();
        var reading = new DesktopProjectTools(factory).ReadProjectAssignmentAsync("thread", "turn", ct);
        var stream = Assert.Single(factory.Connections);
        var request = await stream.Next("tools/call", ct);
        Assert.Equal("list_threads", request["params"]!["tool"]!.GetValue<string>());
        var row = ListedThread(kind == "missing-thread" ? "other-thread" : "thread");
        if (kind == "unassigned") row["projectId"] = null;
        if (kind == "omitted") row.Remove("projectId");
        if (kind == "foreign-host") row["hostId"] = "remote";
        if (kind == "archived") row["archived"] = true;
        if (kind == "malformed") row["projectId"] = 42;
        var rows = kind == "duplicate" ? new[] { row, ListedThread() } : new[] { row };
        Reply(stream, request, Content(new { threads = rows }));
        var result = await reading;
        Assert.Equal(observed, result is not null);
        Assert.Equal(projectId, result?.ProjectId);
        Assert.True(stream.Closed);
    }

    [Theory]
    [InlineData("local", "thread", "turn", "active", "inProgress", "running")]
    [InlineData("local", "thread", "turn", "active", "completed", null)]
    [InlineData("local", "thread", "turn", "idle", "completed", "idle")]
    [InlineData("local", "thread", "turn", "idle", "inProgress", null)]
    [InlineData("local", "thread", "turn", "notLoaded", "completed", null)]
    [InlineData("local", "thread", "different-turn", "active", "inProgress", null)]
    [InlineData("local", "foreign-thread", "turn", "active", "inProgress", null)]
    [InlineData("remote", "thread", "turn", "active", "inProgress", null)]
    public async Task AppToolsActivityAdmitsOnlyTheExactLocalThreadAndTurn(string host, string id, string turn,
        string status, string turnStatus, string? expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureDesktopFactory();
        var reading = new DesktopProjectTools(factory).PhaseAsync("thread", "turn", ct);
        var stream = Assert.Single(factory.Connections);
        var request = await stream.Next("tools/call", ct);
        var parameters = request["params"]!;
        Assert.Equal("read_thread", parameters["tool"]!.GetValue<string>());
        Assert.Equal("thread", parameters["threadId"]!.GetValue<string>());
        Assert.Equal("turn", parameters["turnId"]!.GetValue<string>());
        var arguments = parameters["arguments"]!;
        Assert.Equal("local", arguments["hostId"]!.GetValue<string>());
        Assert.Equal(1, arguments["turnLimit"]!.GetValue<int>());
        Assert.False(arguments["includeOutputs"]!.GetValue<bool>());
        Assert.Equal(0, arguments["maxOutputCharsPerItem"]!.GetValue<int>());
        Reply(stream, request, Content(new { schemaVersion = 1,
            thread = new { id, kind = "codex", hostId = host, status = new { type = status } },
            turns = new[] { new { id = turn, status = turnStatus } } }));
        Assert.Equal(expected, await reading);
        Assert.True(stream.Closed);
    }

    [Fact]
    public async Task OwnerRoutingUsesDesktopLatestTurnWhileTheIndependentHistoryIsBehind()
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureDesktopFactory();
        var read = new DesktopProjectTools(factory).LatestPhaseAsync("thread", "previous-turn", ct);
        var stream = Assert.Single(factory.Connections);
        var request = await stream.Next("tools/call", ct);
        Assert.Equal("previous-turn", request["params"]!["turnId"]!.GetValue<string>());
        Reply(stream, request, Content(new { schemaVersion = 1,
            thread = new { id = "thread", kind = "codex", hostId = "local", status = new { type = "active" } },
            turns = new[] { new { id = "current-turn", status = "inProgress" } } }));
        Assert.Equal("running", await read);
    }

    [Theory]
    [InlineData("local", "thread", "turn", "notLoaded", "completed", "notLoaded")]
    [InlineData("local", "thread", "turn", "notLoaded", "failed", "notLoaded")]
    [InlineData("local", "thread", "turn", "notLoaded", "interrupted", "notLoaded")]
    [InlineData("local", "thread", "turn", "notLoaded", "inProgress", null)]
    [InlineData("local", "thread", "turn", "notLoaded", "unknown", null)]
    [InlineData("local", "thread", "other-turn", "notLoaded", "completed", null)]
    [InlineData("local", "other-thread", "turn", "notLoaded", "completed", null)]
    [InlineData("remote", "thread", "turn", "notLoaded", "completed", null)]
    [InlineData("local", "thread", "turn", "idle", "completed", "idle")]
    public async Task ArchiveActivityRecognizesUnloadedOnlyForTheExactLocalTerminalTurn(string host, string id, string turn,
        string status, string turnStatus, string? expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureDesktopFactory();
        IDesktopThreadActivityTool tools = new DesktopProjectTools(factory);
        var reading = tools.ArchivePhaseAsync("thread", "turn", ct);
        var stream = Assert.Single(factory.Connections);
        var request = await stream.Next("tools/call", ct);
        var parameters = request["params"]!;
        Assert.Equal("read_thread", parameters["tool"]!.GetValue<string>());
        Assert.Equal("thread", parameters["threadId"]!.GetValue<string>());
        Assert.Equal("turn", parameters["turnId"]!.GetValue<string>());
        Assert.Equal("local", parameters["arguments"]!["hostId"]!.GetValue<string>());
        Reply(stream, request, Content(new { schemaVersion = 1,
            thread = new { id, kind = "codex", hostId = host, status = new { type = status } },
            turns = new[] { new { id = turn, status = turnStatus } } }));
        Assert.Equal(expected, await reading);
    }

    [Fact]
    public async Task LatestActivityStillReportsAnUnloadedTerminalThreadAsUnknown()
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureDesktopFactory();
        var reading = new DesktopProjectTools(factory).LatestPhaseAsync("thread", "turn", ct);
        var stream = Assert.Single(factory.Connections);
        var request = await stream.Next("tools/call", ct);
        Reply(stream, request, Content(new { schemaVersion = 1,
            thread = new { id = "thread", kind = "codex", hostId = "local", status = new { type = "notLoaded" } },
            turns = new[] { new { id = "turn", status = "completed" } } }));
        Assert.Null(await reading);
    }

    [Fact]
    public async Task ArchiveUsesDocumentedDesktopToolAndExactLocalTargetAfterAdmission()
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureDesktopFactory();
        var tools = new DesktopProjectTools(factory);
        var admissions = 0;
        var archiving = Archive(tools, () => { admissions++; return Task.CompletedTask; }, ct);
        var stream = Assert.Single(factory.Connections);
        var request = await stream.Next("tools/call", ct);
        Assert.Equal(1, admissions);
        Assert.Equal("set_thread_archived", request["params"]!["tool"]!.GetValue<string>());
        Assert.Equal("codex_app", request["params"]!["namespace"]!.GetValue<string>());
        Assert.Equal("codex", request["params"]!["callerSource"]!.GetValue<string>());
        Assert.Equal("thread", request["params"]!["threadId"]!.GetValue<string>());
        Assert.Equal("turn", request["params"]!["turnId"]!.GetValue<string>());
        var arguments = request["params"]!["arguments"]!.AsObject();
        Assert.Equal(new[] { "archived", "hostId", "source", "threadId" }, arguments.Select(pair => pair.Key).Order().ToArray());
        Assert.Equal("thread", arguments["threadId"]!.GetValue<string>());
        Assert.Equal("local", arguments["hostId"]!.GetValue<string>());
        Assert.Equal("codex", arguments["source"]!.GetValue<string>());
        Assert.True(arguments["archived"]!.GetValue<bool>());
        Reply(stream, request, Content(new { threadId = "thread", archived = true }));
        await archiving;
        Assert.True(stream.Closed);
        Assert.Equal(new[] { "tools/call" }, stream.Methods);
    }

    [Theory]
    [InlineData("source_changed", 409)]
    [InlineData("device_revoked", 401)]
    [InlineData("archive_busy", 409)]
    [InlineData("archive_state_unavailable", 503)]
    public async Task ArchivePreservesFinalAdmissionRefusalBeforeAnyPipeWrite(string code, int status)
    {
        var factory = new FixtureDesktopFactory();
        var tools = new DesktopProjectTools(factory);
        var failure = new ApiFault(status, code, "Synthetic final admission refusal.");
        var actual = await Assert.ThrowsAsync<ApiFault>(() => Archive(tools, () => throw failure, TestContext.Current.CancellationToken));
        Assert.Same(failure, actual);
        Assert.Empty(Assert.Single(factory.Connections).Methods);
        Assert.True(Assert.Single(factory.Connections).Closed);
    }

    [Theory]
    [InlineData("wrong-request")]
    [InlineData("wrong-thread")]
    [InlineData("archived-false")]
    [InlineData("archived-string")]
    [InlineData("missing-archived")]
    [InlineData("disconnect")]
    [InlineData("oversized")]
    [InlineData("invalid-json")]
    [InlineData("unknown-failure")]
    [InlineData("refusal-suffix")]
    [InlineData("multiple-blocks")]
    public async Task ArchiveNeverConfirmsOrReplaysAnUncertainDesktopAcknowledgement(string kind)
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureDesktopFactory();
        var tools = new DesktopProjectTools(factory);
        var archiving = Archive(tools, () => Task.CompletedTask, ct);
        var stream = Assert.Single(factory.Connections);
        var request = await stream.Next("tools/call", ct);
        if (kind == "disconnect") stream.Disconnect();
        else if (kind == "oversized") stream.Feed(JsonSerializer.Serialize(new string('x', DesktopProjectTools.MaximumFrameBytes)));
        else if (kind == "invalid-json") Reply(stream, request, new { success = true, contentItems = new[] { new { type = "inputText", text = "not JSON" } } });
        else if (kind is "unknown-failure" or "refusal-suffix" or "multiple-blocks")
        {
            var message = kind == "unknown-failure" ? "Synthetic unclassified refusal." : "Unsupported dynamic tool: set_thread_archived";
            if (kind == "refusal-suffix") message += ". Another result followed.";
            var content = new JsonArray(new JsonObject { ["type"] = "inputText", ["text"] = message });
            if (kind == "multiple-blocks") content.Add(content[0]!.DeepClone());
            Reply(stream, request, new JsonObject { ["success"] = false, ["contentItems"] = content });
        }
        else
        {
            var body = new JsonObject { ["threadId"] = kind == "wrong-thread" ? "other" : "thread", ["archived"] = true };
            if (kind == "archived-false") body["archived"] = false;
            if (kind == "archived-string") body["archived"] = "true";
            if (kind == "missing-archived") body.Remove("archived");
            Reply(stream, request, Content(body), kind == "wrong-request" ? "other-request" : null);
        }
        Assert.Equal("command_outcome_unknown", (await Assert.ThrowsAsync<ApiFault>(() => archiving)).Code);
        Assert.Single(factory.Connections);
        Assert.Equal(new[] { "tools/call" }, stream.Methods);
        Assert.True(stream.Closed);
    }

    [Theory]
    [InlineData("The task is not available in the sidebar.")]
    [InlineData("No Codex thread found for threadId: thread. Hosts without a readable match: local")]
    public async Task ArchiveReportsExactKnownDesktopRefusalsWithoutUncertainty(string message)
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureDesktopFactory();
        var tools = new DesktopProjectTools(factory);
        var archiving = Archive(tools, () => Task.CompletedTask, ct);
        var stream = Assert.Single(factory.Connections);
        var request = await stream.Next("tools/call", ct);
        Reply(stream, request, new { success = false, contentItems = new[] { new { type = "inputText", text = message } } });
        var failure = await Assert.ThrowsAsync<ApiFault>(() => archiving);
        Assert.Equal(409, failure.Status);
        Assert.Equal("archive_unavailable", failure.Code);
        Assert.Single(factory.Connections);
        Assert.Equal(new[] { "tools/call" }, stream.Methods);
    }

    [Fact]
    public async Task ArchiveReportsAnUnsupportedDesktopHandlerAsExplicitCompatibilityDrift()
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureDesktopFactory();
        var tools = new DesktopProjectTools(factory);
        var archiving = Archive(tools, () => Task.CompletedTask, ct);
        var stream = Assert.Single(factory.Connections);
        var request = await stream.Next("tools/call", ct);
        Reply(stream, request, new { success = false, contentItems = new[] { new { type = "inputText", text = "Unsupported dynamic tool: set_thread_archived" } } });
        var failure = await Assert.ThrowsAsync<DesktopCompatibilityFault>(() => archiving);
        Assert.Equal(422, failure.Status);
        Assert.Equal("desktop_incompatible", failure.Code);
        Assert.Equal("adapt_pc_server", failure.RequiredAction);
        Assert.Single(factory.Connections);
        Assert.Equal(new[] { "tools/call" }, stream.Methods);
    }

    [Fact]
    public async Task ArchiveConnectionFailureDoesNotConsumeItsMutationAdmission()
    {
        var factory = new FixtureDesktopFactory { Create = () => throw new IOException("Synthetic unavailable endpoint.") };
        var tools = new DesktopProjectTools(factory);
        var admitted = false;
        var failure = await Assert.ThrowsAsync<ApiFault>(() => Archive(tools, () => { admitted = true; return Task.CompletedTask; }, TestContext.Current.CancellationToken));
        Assert.Equal("archive_unavailable", failure.Code);
        Assert.False(admitted);
        Assert.Empty(factory.Connections);
    }

    [Fact]
    public async Task DiscoversRealDesktopProjectIdsThroughTheFixedReadOnlyTool()
    {
        var ct = TestContext.Current.CancellationToken; var factory = new FixtureDesktopFactory(); var tools = new DesktopProjectTools(factory);
        var reading = tools.ProjectsAsync("thread", "turn", ct); var stream = Assert.Single(factory.Connections); var request = await stream.Next("tools/call", ct);
        Assert.Equal("list_projects", request["params"]!["tool"]!.GetValue<string>()); Assert.Equal("codex_app", request["params"]!["namespace"]!.GetValue<string>());
        Assert.Equal("local", request["params"]!["hostId"]!.GetValue<string>()); Assert.Empty(request["params"]!["arguments"]!.AsObject());
        Reply(stream, request, Content(new { schemaVersion = 2, projects = new[] { new { projectId = "legacy", projectKind = "local", hostId = "local" } } }));
        Assert.Equal("legacy", Assert.Single(await reading).Id); Assert.True(stream.Closed); Assert.Equal(new[] { "tools/call" }, stream.Methods);
    }

    [Fact]
    public async Task CurrentDesktopProjectReadbackUsesTheFixedHistoryToolWithoutMutation()
    {
        var ct = TestContext.Current.CancellationToken; var factory = new FixtureDesktopFactory(); var tools = new DesktopProjectTools(factory);
        var reading = tools.HasProjectAsync("thread", "project", "turn", ct);
        var stream = Assert.Single(factory.Connections); var request = await stream.Next("tools/call", ct);
        Assert.Equal("list_threads", request["params"]!["tool"]!.GetValue<string>());
        var arguments = request["params"]!["arguments"]!;
        Assert.Equal("history", arguments["mode"]!.GetValue<string>()); Assert.Equal("codex", arguments["source"]!.GetValue<string>());
        Assert.Equal("local", arguments["hostId"]!.GetValue<string>()); Assert.False(arguments["archived"]!.GetValue<bool>());
        Assert.Equal(50, arguments["limit"]!.GetValue<int>()); Assert.Null(arguments["cursor"]);
        Reply(stream, request, Content(new { threads = new[] { new { id = "thread", kind = "codex", hostId = "local", projectId = "project" } }, nextCursor = (string?)null }));
        Assert.True(await reading); Assert.True(stream.Closed); Assert.Equal(new[] { "tools/call" }, stream.Methods);
    }

    [Fact]
    public async Task CurrentDesktopProjectReadbackFollowsOpaqueCursorsWithFreshReadIdentities()
    {
        var ct = TestContext.Current.CancellationToken; var connections = Channel.CreateUnbounded<FixtureDesktopStream>();
        var factory = new FixtureDesktopFactory { Create = () => { var stream = new FixtureDesktopStream(); connections.Writer.TryWrite(stream); return stream; } };
        var tools = new DesktopProjectTools(factory); var reading = tools.HasProjectAsync("thread", "project", "turn", ct);
        var first = await connections.Reader.ReadAsync(ct); var firstRequest = await first.Next("tools/call", ct);
        const string cursor = "opaque+/cursor=?value";
        Reply(first, firstRequest, Content(new { threads = new[] { ListedThread("other") }, nextCursor = cursor }));
        var second = await connections.Reader.ReadAsync(ct); var secondRequest = await second.Next("tools/call", ct);
        Assert.Equal(cursor, secondRequest["params"]!["arguments"]!["cursor"]!.GetValue<string>());
        Assert.NotEqual(firstRequest["params"]!["callId"]!.GetValue<string>(), secondRequest["params"]!["callId"]!.GetValue<string>());
        Assert.Equal("list_threads", secondRequest["params"]!["tool"]!.GetValue<string>());
        Reply(second, secondRequest, Content(new { threads = new[] { ListedThread() }, nextCursor = (string?)null }));
        Assert.True(await reading); Assert.Equal(2, factory.Connections.Count);
        Assert.All(factory.Connections, stream => { Assert.True(stream.Closed); Assert.Equal(new[] { "tools/call" }, stream.Methods); });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DesktopActiveDiscoveryUsesOnlyBoundedValidatedLocalHistoryPages(bool repeatedCursor)
    {
        var ct = TestContext.Current.CancellationToken;
        var connections = Channel.CreateUnbounded<FixtureDesktopStream>();
        var factory = new FixtureDesktopFactory { Create = () => { var stream = new FixtureDesktopStream(); connections.Writer.TryWrite(stream); return stream; } };
        var reading = new DesktopProjectTools(factory).ActiveThreadIdsAsync("thread", "turn", ct);
        var pages = repeatedCursor ? 2 : 3;
        for (var index = 0; index < pages; index++)
        {
            var stream = await connections.Reader.ReadAsync(ct);
            var request = await stream.Next("tools/call", ct);
            var parameters = request["params"]!;
            Assert.Equal("list_threads", parameters["tool"]!.GetValue<string>());
            Assert.Equal("thread", parameters["threadId"]!.GetValue<string>());
            Assert.Equal("turn", parameters["turnId"]!.GetValue<string>());
            var arguments = parameters["arguments"]!;
            Assert.Equal("history", arguments["mode"]!.GetValue<string>());
            Assert.Equal("codex", arguments["source"]!.GetValue<string>());
            Assert.Equal("local", arguments["hostId"]!.GetValue<string>());
            Assert.Equal(50, arguments["limit"]!.GetValue<int>());
            Assert.False(arguments["archived"]!.GetValue<bool>());
            Assert.Equal(index == 0 ? null : "page-" + (index - 1), arguments["cursor"]?.GetValue<string>());
            Reply(stream, request, Content(new
            {
                threads = new[] { Row("active-" + index), Row("active-" + index), Row("other-host", host: "remote"),
                    Row("chatgpt", kind: "chatgpt"), Row("idle", status: "idle"), Row("wrong-shape", status: new { type = "active" }) },
                nextCursor = repeatedCursor ? "page-0" : "page-" + index
            }));
        }
        Assert.Equal(repeatedCursor ? Array.Empty<string>() : new[] { "active-0", "active-1", "active-2" }, await reading);
        Assert.Equal(pages, factory.Connections.Count);
        Assert.All(factory.Connections, stream => Assert.True(stream.Closed));

        static object Row(string id, string host = "local", string kind = "codex", object? status = null) =>
            new { id, hostId = host, kind, status = status ?? "active" };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DesktopProjectAssignmentsRequireUnambiguousLocalProjectsAndHistory(bool conflicting)
    {
        var ct = TestContext.Current.CancellationToken;
        var connections = Channel.CreateUnbounded<FixtureDesktopStream>();
        var factory = new FixtureDesktopFactory
        {
            Create = () => { var stream = new FixtureDesktopStream(); connections.Writer.TryWrite(stream); return stream; }
        };
        var reading = new DesktopProjectTools(factory).ProjectHistoryAsync("caller", "turn", ct);
        var catalog = await connections.Reader.ReadAsync(ct);
        var catalogRequest = await catalog.Next("tools/call", ct);
        Assert.Equal("list_projects", catalogRequest["params"]!["tool"]!.GetValue<string>());
        Reply(catalog, catalogRequest, Content(new
        {
            schemaVersion = 2,
            projects = new[]
            {
                Project("local-project"), Project("other-local"), Project("other-host", host: "remote"),
                Project("ambiguous"), Project("ambiguous", "remote", "other"),
                Project("cloud-project", "chatgpt")
            }
        }));
        var first = await connections.Reader.ReadAsync(ct);
        var firstRequest = await first.Next("tools/call", ct);
        var parameters = firstRequest["params"]!;
        Assert.Equal("list_threads", parameters["tool"]!.GetValue<string>());
        Assert.Equal("caller", parameters["threadId"]!.GetValue<string>());
        Assert.Equal("turn", parameters["turnId"]!.GetValue<string>());
        var arguments = parameters["arguments"]!;
        Assert.Equal("history", arguments["mode"]!.GetValue<string>());
        Assert.Equal("codex", arguments["source"]!.GetValue<string>());
        Assert.Equal("local", arguments["hostId"]!.GetValue<string>());
        Assert.False(arguments["archived"]!.GetValue<bool>());
        Assert.Equal(50, arguments["limit"]!.GetValue<int>());
        Reply(first, firstRequest, Content(new
        {
            threads = new[]
            {
                Thread("recovered", "local-project"), Thread("ambiguous", "ambiguous"), Thread("project-host", "other-host"),
                Thread("thread-host", "local-project", host: "remote"), Thread("cloud-thread", "local-project", "chatgpt"),
                Thread("cloud-project", "cloud-project"), Thread("projectless", null)
            },
            nextCursor = "cursor-a"
        }));
        var second = await connections.Reader.ReadAsync(ct);
        var secondRequest = await second.Next("tools/call", ct);
        Assert.Equal("cursor-a", secondRequest["params"]!["arguments"]!["cursor"]!.GetValue<string>());
        Reply(second, secondRequest, Content(new
        {
            threads = new[] { Thread(conflicting ? "recovered" : "older", "other-local") },
            nextCursor = (string?)null
        }));
        if (conflicting)
        {
            var error = await Assert.ThrowsAsync<ApiFault>(() => reading);
            Assert.Equal("desktop_project_history_incomplete", error.Code);
        }
        else
        {
            var result = await reading;
            Assert.Equal(new[] { "local-project", "other-local" }, result.Projects.Select(project => project.Id));
            Assert.Equal(new[] { "Label local-project", "Label other-local" }, result.Projects.Select(project => project.Name));
            Assert.Equal(2, result.Assignments.Count);
            Assert.Equal("local-project", result.Assignments["recovered"]);
            Assert.Equal("other-local", result.Assignments["older"]);
            Assert.True(result.Complete);
            Assert.Equal("projectless", Assert.Single(result.Projectless));
            Assert.True(result.Unknown.SetEquals(["ambiguous", "project-host", "thread-host", "cloud-thread", "cloud-project"]));
        }
        Assert.All(factory.Connections, stream => Assert.True(stream.Closed));

        static object Project(string projectId, string projectKind = "local", string host = "local") => new { projectId, projectKind, hostId = host, label = "Label " + projectId };
        static object Thread(string id, string? projectId, string kind = "codex", string host = "local") => new { id, projectId, kind, hostId = host };
    }

    private static object LocalCatalog() => Content(new
    {
        schemaVersion = 2,
        projects = new[] { new { projectId = "project", projectKind = "local", hostId = "local", label = "Local" } }
    });

    [Theory]
    [InlineData(1, true)]
    [InlineData(3, false)]
    public async Task SelectiveHistoryStopsAtBudgetOrLastWantedIdWithoutClaimingCompleteCoverage(int maxPages, bool missing)
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureDesktopFactory();
        var wanted = new HashSet<string> { "assigned", "projectless", "omitted", "malformed", "foreign", "archived", "deleted" };
        if (missing) wanted.Add("unseen");
        var reading = new DesktopProjectTools(factory).ProjectHistoryForAsync("caller", "turn", wanted, maxPages, ct);
        var streams = factory.Connections.ToArray();
        Assert.Equal(2, streams.Length);
        var catalog = await streams[0].Next("tools/call", ct);
        var first = await streams[1].Next("tools/call", ct);
        Assert.Equal("list_projects", catalog["params"]!["tool"]!.GetValue<string>());
        Assert.Equal("list_threads", first["params"]!["tool"]!.GetValue<string>());
        var none = ListedThread("projectless"); none["projectId"] = null;
        var omitted = ListedThread("omitted"); omitted.Remove("projectId");
        var malformed = ListedThread("malformed"); malformed["projectId"] = 42;
        var foreign = ListedThread("foreign"); foreign["hostId"] = "remote"; foreign["projectId"] = null;
        var archived = ListedThread("archived"); archived["archived"] = true;
        var deleted = ListedThread("deleted"); deleted["projectId"] = "gone";
        Reply(streams[1], first, Content(new
        {
            threads = new[] { ListedThread("assigned"), none, omitted, malformed, foreign, archived, deleted },
            nextCursor = "more"
        }));
        Reply(streams[0], catalog, LocalCatalog());
        var snapshot = await reading;
        Assert.False(snapshot.Complete);
        Assert.Equal("project", Assert.Single(snapshot.Assignments).Value);
        Assert.Equal("project", snapshot.Assignments["assigned"]);
        Assert.Equal("projectless", Assert.Single(snapshot.Projectless));
        Assert.True(snapshot.Unknown.SetEquals(["omitted", "malformed", "foreign", "archived", "deleted"]));
        Assert.Equal(2, factory.Connections.Count);
        Assert.All(factory.Connections, stream => Assert.True(stream.Closed));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("third-page", false)]
    public async Task SelectiveHistoryFollowsOpaqueCursorsUntilTheWantedPage(string? nextCursor, bool complete)
    {
        var ct = TestContext.Current.CancellationToken;
        var connections = Channel.CreateUnbounded<FixtureDesktopStream>();
        var factory = new FixtureDesktopFactory
        {
            Create = () => { var stream = new FixtureDesktopStream(); connections.Writer.TryWrite(stream); return stream; }
        };
        var wanted = new HashSet<string> { "newer", "older" };
        var reading = new DesktopProjectTools(factory).ProjectHistoryForAsync("caller", "turn", wanted, 3, ct);
        var catalog = await connections.Reader.ReadAsync(ct);
        Reply(catalog, await catalog.Next("tools/call", ct), LocalCatalog());
        var first = await connections.Reader.ReadAsync(ct);
        const string cursor = "paging+opaque==?";
        Reply(first, await first.Next("tools/call", ct), Content(new { threads = new[] { ListedThread("newer") }, nextCursor = cursor }));
        var second = await connections.Reader.ReadAsync(ct);
        var request = await second.Next("tools/call", ct);
        Assert.Equal(cursor, request["params"]!["arguments"]!["cursor"]!.GetValue<string>());
        Reply(second, request, Content(new { threads = new[] { ListedThread("older") }, nextCursor }));
        var snapshot = await reading;
        Assert.Equal(complete, snapshot.Complete);
        Assert.Equal(2, wanted.Count);
        Assert.True(wanted.SetEquals(snapshot.Assignments.Keys));
        Assert.Equal(3, factory.Connections.Count);
        Assert.All(factory.Connections, stream => Assert.True(stream.Closed));
    }

    [Theory]
    [InlineData(0, "desktop_projects_unavailable")]
    [InlineData(1, "desktop_project_history_incomplete")]
    public async Task SelectiveHistoryClosesBothPipesWhenOneResponseFails(int rejected, string code)
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureDesktopFactory();
        var reading = new DesktopProjectTools(factory).ProjectHistoryForAsync("caller", "turn", new HashSet<string> { "target" }, 1, ct);
        var stream = factory.Connections.ElementAt(rejected);
        Reply(stream, await stream.Next("tools/call", ct), Content(new { }));
        Assert.Equal(code, (await Assert.ThrowsAsync<ApiFault>(() => reading)).Code);
        Assert.Equal(2, factory.Connections.Count);
        Assert.All(factory.Connections, pending => Assert.True(pending.Closed));
    }

    [Theory]
    [InlineData(0, "ok")]
    [InlineData(21, "ok")]
    [InlineData(1, "bad id")]
    [InlineData(1, null)]
    public async Task SelectiveHistoryRejectsInvalidBudgetsAndThreadIdsBeforeOpeningAPipe(int maxPages, string? id)
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureDesktopFactory();
        var wanted = new HashSet<string>();
        if (id is not null) wanted.Add(id);
        await Assert.ThrowsAsync<ApiFault>(() => new DesktopProjectTools(factory).ProjectHistoryForAsync("caller", "turn", wanted, maxPages, ct));
        Assert.Empty(factory.Connections);
    }

    [Theory]
    [InlineData("absent")]
    [InlineData("wrong-kind")]
    [InlineData("wrong-host")]
    [InlineData("wrong-project")]
    [InlineData("projectless")]
    [InlineData("duplicate")]
    public async Task CurrentDesktopProjectReadbackRequiresOneExactLocalCodexMembership(string kind)
    {
        var ct = TestContext.Current.CancellationToken; var factory = new FixtureDesktopFactory(); var tools = new DesktopProjectTools(factory);
        var reading = tools.HasProjectAsync("thread", "project", "turn", ct); var stream = Assert.Single(factory.Connections); var request = await stream.Next("tools/call", ct);
        var thread = ListedThread(); var rows = new JsonArray(thread);
        switch (kind)
        {
            case "absent": thread["id"] = "other"; break;
            case "wrong-kind": thread["kind"] = "chatgpt"; break;
            case "wrong-host": thread["hostId"] = "remote"; break;
            case "wrong-project": thread["projectId"] = "other"; break;
            case "projectless": thread["projectId"] = null; break;
            case "duplicate": rows.Add(thread.DeepClone()); break;
        }
        Reply(stream, request, Content(new JsonObject { ["threads"] = rows, ["nextCursor"] = null }));
        Assert.False(await reading); Assert.Single(stream.Methods); Assert.True(stream.Closed);
    }

    [Theory]
    [InlineData("missing-threads")]
    [InlineData("not-array")]
    [InlineData("oversized-page")]
    [InlineData("not-object")]
    [InlineData("missing-id")]
    [InlineData("invalid-cursor")]
    [InlineData("empty-cursor")]
    [InlineData("oversized-cursor")]
    public async Task CurrentDesktopProjectReadbackRejectsMalformedOrOversizedPages(string kind)
    {
        var ct = TestContext.Current.CancellationToken; var factory = new FixtureDesktopFactory(); var tools = new DesktopProjectTools(factory);
        var reading = tools.HasProjectAsync("thread", "project", "turn", ct); var stream = Assert.Single(factory.Connections); var request = await stream.Next("tools/call", ct);
        var body = new JsonObject { ["threads"] = new JsonArray(ListedThread()), ["nextCursor"] = null };
        switch (kind)
        {
            case "missing-threads": body.Remove("threads"); break;
            case "not-array": body["threads"] = new JsonObject(); break;
            case "oversized-page": body["threads"] = new JsonArray(Enumerable.Range(0, 51).Select(index => (JsonNode)ListedThread("other-" + index)).ToArray()); break;
            case "not-object": body["threads"] = new JsonArray("thread"); break;
            case "missing-id": body["threads"]![0]!.AsObject().Remove("id"); break;
            case "invalid-cursor": body["nextCursor"] = new JsonObject(); break;
            case "empty-cursor": body["nextCursor"] = ""; break;
            case "oversized-cursor": body["nextCursor"] = new string('x', 8193); break;
        }
        Reply(stream, request, Content(body));
        Assert.Equal("desktop_projects_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => reading)).Code);
        Assert.Single(stream.Methods); Assert.True(stream.Closed);
    }

    [Theory]
    [InlineData("repeat")]
    [InlineData("budget")]
    public async Task CurrentDesktopProjectReadbackStopsAtItsCursorOrPageBudget(string kind)
    {
        var ct = TestContext.Current.CancellationToken; var connections = Channel.CreateUnbounded<FixtureDesktopStream>();
        var factory = new FixtureDesktopFactory { Create = () => { var stream = new FixtureDesktopStream(); connections.Writer.TryWrite(stream); return stream; } };
        var tools = new DesktopProjectTools(factory); var reading = tools.HasProjectAsync("thread", "project", "turn", ct);
        var count = kind == "repeat" ? 2 : 3;
        for (var index = 0; index < count; index++)
        {
            var stream = await connections.Reader.ReadAsync(ct); var request = await stream.Next("tools/call", ct);
            Reply(stream, request, Content(new { threads = new[] { ListedThread("other") }, nextCursor = kind == "repeat" ? "same" : "page-" + index }));
        }
        if (kind == "repeat") Assert.Equal("desktop_projects_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => reading)).Code);
        else Assert.False(await reading);
        Assert.Equal(count, factory.Connections.Count);
        Assert.All(factory.Connections, stream => { Assert.True(stream.Closed); Assert.Equal(new[] { "tools/call" }, stream.Methods); });
    }

    [Theory]
    [InlineData("wrong-id")]
    [InlineData("disconnect")]
    [InlineData("oversized")]
    [InlineData("invalid-json")]
    public async Task UnconfirmedDesktopProjectReadbackCannotConfirmMembership(string kind)
    {
        var ct = TestContext.Current.CancellationToken; var factory = new FixtureDesktopFactory(); var tools = new DesktopProjectTools(factory);
        var reading = tools.HasProjectAsync("thread", "project", "turn", ct); var stream = Assert.Single(factory.Connections); var request = await stream.Next("tools/call", ct);
        if (kind == "disconnect") stream.Disconnect();
        else if (kind == "oversized") stream.Feed(JsonSerializer.Serialize(new string('x', DesktopProjectTools.MaximumFrameBytes)));
        else if (kind == "invalid-json") Reply(stream, request, new { success = true, contentItems = new[] { new { type = "inputText", text = "not JSON" } } });
        else Reply(stream, request, Content(new { threads = new[] { ListedThread() }, nextCursor = (string?)null }), "other-id");
        Assert.Equal("desktop_projects_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => reading)).Code);
        Assert.Single(stream.Methods); Assert.True(stream.Closed);
    }

    [Fact]
    public async Task CancelingDesktopProjectReadbackDrainsItsReadWithoutMutation()
    {
        var ct = TestContext.Current.CancellationToken; using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var factory = new FixtureDesktopFactory(); var tools = new DesktopProjectTools(factory);
        var reading = tools.HasProjectAsync("thread", "project", "turn", canceled.Token); var stream = Assert.Single(factory.Connections);
        await stream.Next("tools/call", ct); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
        Assert.Single(stream.Methods); Assert.True(stream.Closed);
    }

    [Fact]
    public async Task AssignmentUsesExactIdsAndFinalAdmissionWithoutExecutionOrNavigation()
    {
        var ct = TestContext.Current.CancellationToken; var factory = new FixtureDesktopFactory(); var tools = new DesktopProjectTools(factory); var admissions = 0;
        var assigning = tools.AssignAsync("thread", "project", "turn", Guid.NewGuid().ToString(), () => { admissions++; return Task.CompletedTask; }, ct);
        var stream = Assert.Single(factory.Connections); var request = await stream.Next("tools/call", ct);
        Assert.Equal(1, admissions); Assert.Equal("move_thread_to_project", request["params"]!["tool"]!.GetValue<string>());
        Assert.Equal(new[] { "hostId", "projectId", "source", "threadId" }, request["params"]!["arguments"]!.AsObject().Select(x => x.Key).Order().ToArray());
        Assert.Equal("project", request["params"]!["arguments"]!["projectId"]!.GetValue<string>());
        Reply(stream, request, Content(new { threadId = "thread", projectId = "project", hostId = "local", source = "codex" }));
        Assert.True(await assigning); Assert.True(stream.Closed); Assert.Single(factory.Connections);
    }

    [Fact]
    public async Task StaleAuthorityHasNoPipeWrite()
    {
        var factory = new FixtureDesktopFactory(); var tools = new DesktopProjectTools(factory);
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => tools.AssignAsync("thread", "project", "turn", Guid.NewGuid().ToString(), () => throw ApiFault.SourceChanged(), TestContext.Current.CancellationToken))).Code);
        Assert.Empty(Assert.Single(factory.Connections).Methods); Assert.True(Assert.Single(factory.Connections).Closed);
    }

    [Theory]
    [InlineData("wrong-id")]
    [InlineData("wrong-thread")]
    [InlineData("wrong-project")]
    [InlineData("disconnect")]
    [InlineData("oversized")]
    public async Task UnconfirmedNativeRepliesAreUnknownAndNeverReplayed(string kind)
    {
        var ct = TestContext.Current.CancellationToken; var factory = new FixtureDesktopFactory(); var tools = new DesktopProjectTools(factory);
        var assigning = tools.AssignAsync("thread", "project", "turn", Guid.NewGuid().ToString(), () => Task.CompletedTask, ct);
        var stream = Assert.Single(factory.Connections); var request = await stream.Next("tools/call", ct);
        if (kind == "disconnect") stream.Disconnect();
        else if (kind == "oversized") stream.Feed(JsonSerializer.Serialize(new string('x', DesktopProjectTools.MaximumFrameBytes)));
        else Reply(stream, request, Content(new { threadId = kind == "wrong-thread" ? "other" : "thread", projectId = kind == "wrong-project" ? "other" : "project", hostId = "local", source = "codex" }), kind == "wrong-id" ? "other" : null);
        Assert.Equal("desktop_project_outcome_unknown", (await Assert.ThrowsAsync<ApiFault>(() => assigning)).Code); Assert.Single(factory.Connections); Assert.Single(stream.Methods); Assert.True(stream.Closed);
    }

    [Fact]
    public async Task ExactOriginalSidebarRefusalIsKnownNonDelivery()
    {
        var ct = TestContext.Current.CancellationToken; var factory = new FixtureDesktopFactory(); var tools = new DesktopProjectTools(factory);
        var assigning = tools.AssignAsync("thread", "project", "turn", Guid.NewGuid().ToString(), () => Task.CompletedTask, ct);
        var stream = Assert.Single(factory.Connections); var request = await stream.Next("tools/call", ct);
        Reply(stream, request, new { success = false, contentItems = new[] { new { type = "inputText", text = "The task is not available in the sidebar." } } });
        Assert.False(await assigning); Assert.Single(stream.Methods);
    }

    [Fact]
    public async Task ExactMissingLocalThreadRefusalIsKnownNonDelivery()
    {
        var ct = TestContext.Current.CancellationToken; var factory = new FixtureDesktopFactory(); var tools = new DesktopProjectTools(factory);
        var assigning = tools.AssignAsync("thread", "project", "turn", Guid.NewGuid().ToString(), () => Task.CompletedTask, ct);
        var stream = Assert.Single(factory.Connections); var request = await stream.Next("tools/call", ct);
        Reply(stream, request, new { success = false, contentItems = new[] { new { type = "inputText", text = "No Codex thread found for threadId: thread. Hosts without a readable match: local" } } });
        Assert.False(await assigning); Assert.Single(stream.Methods); Assert.True(stream.Closed);
    }

    [Theory]
    [InlineData("wrong-thread")]
    [InlineData("wrong-host")]
    [InlineData("extra-suffix")]
    [InlineData("multiple-hosts")]
    [InlineData("multiple-blocks")]
    [InlineData("malformed-content")]
    public async Task UnconfirmedLookupRefusalsRemainUnknown(string kind)
    {
        var ct = TestContext.Current.CancellationToken; var factory = new FixtureDesktopFactory(); var tools = new DesktopProjectTools(factory);
        var assigning = tools.AssignAsync("thread", "project", "turn", Guid.NewGuid().ToString(), () => Task.CompletedTask, ct);
        var stream = Assert.Single(factory.Connections); var request = await stream.Next("tools/call", ct);
        var message = kind switch
        {
            "wrong-thread" => "No Codex thread found for threadId: other. Hosts without a readable match: local",
            "wrong-host" => "No Codex thread found for threadId: thread. Hosts without a readable match: remote",
            "extra-suffix" => "No Codex thread found for threadId: thread. Hosts without a readable match: local. Another error occurred.",
            "multiple-hosts" => "No Codex thread found for threadId: thread. Hosts without a readable match: local, remote",
            _ => "No Codex thread found for threadId: thread. Hosts without a readable match: local"
        };
        var content = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["type"] = "inputText", ["text"] = message });
        if (kind == "multiple-blocks") content.Add(content[0]!.DeepClone());
        if (kind == "malformed-content") content[0]!["text"] = new System.Text.Json.Nodes.JsonObject { ["message"] = message };
        Reply(stream, request, new System.Text.Json.Nodes.JsonObject { ["success"] = false, ["contentItems"] = content });
        Assert.Equal("desktop_project_outcome_unknown", (await Assert.ThrowsAsync<ApiFault>(() => assigning)).Code);
        Assert.Single(stream.Methods); Assert.True(stream.Closed);
    }

    [Fact]
    public async Task ConnectionFailureDoesNotConsumeTheMutationAdmission()
    {
        var factory = new FixtureDesktopFactory { Create = () => throw new IOException("Synthetic unavailable endpoint.") }; var tools = new DesktopProjectTools(factory); var admitted = false;
        Assert.Equal("desktop_projects_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => tools.AssignAsync("thread", "project", "turn", Guid.NewGuid().ToString(), () => { admitted = true; return Task.CompletedTask; }, TestContext.Current.CancellationToken))).Code);
        Assert.False(admitted); Assert.Empty(factory.Connections);
    }
}
