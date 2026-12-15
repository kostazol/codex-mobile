using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Catalog;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;
using static CodexMobile.Tests.DesktopAutomationStoreTests;

namespace CodexMobile.Tests;

public sealed class ScheduledTaskTests
{
    private const string Route = "/v1/automations";
    private sealed class Tools(SqliteConnection db) : IDesktopScheduleTools
    {
        public DesktopProject[] Projects { get; set; } = [new("p1", "local", "local")];
        public Task<DesktopProject[]> ProjectsAsync(string threadId, string turnId, CancellationToken ct) => Task.FromResult(Projects);
        public bool Available { get; set; } = true;
        public bool LostReply { get; set; }
        public List<JsonElement> Writes { get; } = [];
        public Task<DesktopScheduleSupport> ScheduleSupportAsync(CancellationToken ct) => Task.FromResult(new DesktopScheduleSupport(Available, Available));
        public async Task<string?> ApplyScheduleAsync(bool run, string threadId, string turnId, string operationId,
            object arguments, Func<Task> admit, CancellationToken ct)
        {
            await admit();
            Assert.Equal("caller", threadId);
            Assert.Equal("turn", turnId);
            var body = JsonSerializer.SerializeToElement(arguments, ApiJson.Wire);
            Writes.Add(body);
            if (LostReply) throw new ApiFault(504, "command_outcome_unknown", "Unconfirmed");
            if (run) return "one-off";
            using var command = db.CreateCommand();
            command.CommandText = body.GetProperty("mode").GetString() == "create"
                ? "INSERT INTO automations(id, name, prompt, rrule, status, model, reasoning_effort) VALUES('new',$name,$prompt,$rrule,$status,'gpt-5.4','low')"
                : "UPDATE automations SET name=$name,prompt=$prompt,rrule=$rrule,status=$status,updated_at=updated_at+1 WHERE id='daily'";
            foreach (var key in new[] { "name", "prompt", "rrule", "status" })
                command.Parameters.AddWithValue("$" + key, body.GetProperty(key).GetString());
            command.ExecuteNonQuery();
            return null;
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public TestDirectory Directory { get; } = new();
        public CatalogPeer Peer { get; }
        public SqliteConnection Db { get; }
        public Tools Desktop { get; }
        public ServerFixture Host { get; }
        public Fixture()
        {
            Db = Create(Directory.Root, true);
            Execute(Db, """
                INSERT INTO automations(id, model, reasoning_effort,project_id,target_type) VALUES('daily','gpt-5.4','high','p1','project');
                INSERT INTO automations(id, account_id) VALUES('other','foreign');
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<23)
                  INSERT INTO automation_runs(thread_id, automation_id, created_at,thread_title)
                    SELECT 'run-'||i,'daily',1797000000000+i,'Synthetic run' FROM n;
                """);
            Desktop = new Tools(Db);
            var state = new CatalogState(Directory.Root);
            Peer = new CatalogPeer(state)
            {
                CatalogCallerTurn = _ => "turn",
                Threads = new[] { "caller", "run-22", "one-off" }.Select(id =>
                    JsonSerializer.SerializeToElement(new { id, name = "Synthetic run", updatedAt = 100, source = "appServer" })).ToArray()
            };
            var native = Peer.Native;
            var scheduler = new NativeScheduledTasks(native.Context, new DesktopAutomationStore(Directory.Root),
                new ManualAutomationRuns(new PrivateDocuments(Path.Combine(Directory.Root, "manual"))), Desktop, TimeProvider.System, state);
            var catalog = new NativeCatalog(native.Context, native.Observations, native.Clock, state) { Scheduler = scheduler };
            Host = new ServerFixture { OverrideSource = new NativeCodexSource(native.Context, native.Observations, native.Clock, catalog) { Scheduler = scheduler } };
            Host.UseRealHttp();
        }
        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Peer.DisposeAsync();
            await Db.DisposeAsync();
            Directory.Dispose();
        }
    }

    [Fact(Timeout = 60000)]
    public async Task AuthenticatedCatalogGroupsOnlyVerifiedIdsAndPagesOnlyTheRequestedTask()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var test = new Fixture();
        using var anonymous = test.Host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Route, ct)).StatusCode);
        var (phone, session) = await test.Host.Phone();
        using var client = phone;
        Assert.True(session.Capabilities.ScheduledTasks);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Route + "?scope=all", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Route + "/other", ct)).StatusCode);
        var list = await client.GetStringAsync(Route, ct);
        Assert.DoesNotContain("private", list);
        var task = Assert.Single(JsonSerializer.Deserialize<ScheduledTaskList>(list, ApiJson.Wire)!.Tasks);
        Assert.True(task.CanRun);
        Assert.Equal(23, task.RunCount);
        var threads = await client.GetFromJsonAsync<ThreadPage>("/v1/threads", ApiJson.Wire, ct);
        var grouped = Assert.Single(threads!.Recent, t => t.Additional?.ContainsKey("automationId") == true);
        Assert.Equal("run-22", grouped.Id);
        Assert.Equal("daily", grouped.Additional!["automationId"].GetString());
        var taskMatches = await client.GetFromJsonAsync<ThreadPage>("/v1/threads?q=LOCAL%20SCHEDULE", ApiJson.Wire, ct);
        Assert.Equal("complete", taskMatches!.SearchCoverage);
        Assert.Equal(grouped.Id, Assert.Single(taskMatches.Recent).Id);
        var first = await client.GetFromJsonAsync<ScheduledTaskDetailPage>(Route + "/daily", ApiJson.Wire, ct);
        Assert.Equal("private prompt", first!.Prompt);
        Assert.Equal(20, first.Runs.Length);
        Assert.Equal("run-23", first.Runs[0].Chat.Id);
        var next = Route + "/daily?cursor=" + first.NextCursor;
        var last = await client.GetFromJsonAsync<ScheduledTaskDetailPage>(next, ApiJson.Wire, ct);
        Assert.Null(last!.NextCursor);
        Assert.Equal(3, last.Runs.Length);
        Assert.Equal(23, first.Runs.Concat(last.Runs).DistinctBy(row => row.Chat.Id).Count());
        Execute(test.Db, "UPDATE automations SET updated_at=updated_at+1");
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync(next, ct)).StatusCode);
        test.Desktop.Available = false;
        Assert.False((await client.GetFromJsonAsync<ScheduledTaskList>(Route, ApiJson.Wire, ct))!.CanCreate);
        Assert.Empty(test.Desktop.Writes);
    }

    [Fact(Timeout = 60000)]
    public async Task DesktopEditsKeepSettingsAndManualRunNeverReplaysTheDispatch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var test = new Fixture();
        var (phone, _) = await test.Host.Phone();
        using var client = phone;
        async Task<ScheduledTaskDetailPage> View() =>
            (await client.GetFromJsonAsync<ScheduledTaskDetailPage>(Route + "/daily", ApiJson.Wire, ct))!;
        async Task<CommandResult> Change(ScheduledTaskRequest request)
        {
            using var response = await client.PostAsJsonAsync(Route, request, ApiJson.Wire, ct);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))!;
        }
        static string Id() => Guid.NewGuid().ToString();
        const string rule = "FREQ=WEEKLY;BYDAY=MO,TU;BYHOUR=10;BYMINUTE=5";
        await Change(new(Id(), "create", Name: "Morning", Prompt: "Check progress", Rrule: rule, Status: "PAUSED"));
        var prior = await View();
        var edit = new ScheduledTaskRequest(Id(), "update", "daily", prior.Task.Revision, "New name", "Check", rule);
        Assert.Equal(CommandState.Accepted, (await Change(edit)).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Route, edit with { OperationId = Id() }, ApiJson.Wire, ct)).StatusCode);
        var current = await View();
        Assert.Equal("New name", current.Task.Name);
        Assert.Equal("Check", current.Prompt);
        await Change(new(Id(), "resume", "daily", current.Task.Revision));
        var active = await View();
        Assert.Equal("ACTIVE", active.Task.Status);
        await Change(new(Id(), "pause", "daily", active.Task.Revision));
        var paused = await View();
        Assert.Equal("PAUSED", paused.Task.Status);
        Assert.Equal("high", test.Desktop.Writes.Last().GetProperty("reasoningEffort").GetString());
        var run = new ScheduledTaskRequest(Id(), "run", "daily", paused.Task.Revision);
        Assert.Equal("one-off", (await Change(run)).Thread!.Id);
        Assert.Equal("one-off", (await Change(run)).Thread!.Id);
        var result = await View();
        Assert.Equal(24, result.Task.RunCount);
        Assert.Equal("one-off", Assert.Single(result.Runs, r => r.Manual).Chat.Id);
        Assert.Equal(rule, result.Task.Rrule);
        Assert.Equal("p1", test.Desktop.Writes.Last().GetProperty("target").GetProperty("projectId").GetString());
        Assert.Equal(5, test.Desktop.Writes.Count);
        test.Desktop.LostReply = true;
        var lost = run with { OperationId = Id() };
        Assert.Equal(CommandState.Uncertain, (await Change(lost)).Status);
        Assert.Equal(CommandState.Uncertain, (await Change(lost)).Status);
        Assert.Equal(6, test.Desktop.Writes.Count);
    }

    [Fact(Timeout = 60000)]
    public async Task RemoteOrAmbiguousProjectCannotBeUsedAsLocalRunTarget()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var test = new Fixture();
        var (phone, _) = await test.Host.Phone();
        using var client = phone;
        var current = (await client.GetFromJsonAsync<ScheduledTaskDetailPage>(Route + "/daily", ApiJson.Wire, ct))!;
        foreach (var other in new DesktopProject[] { new("p1", "remote", "other"), new("p1", "local", "other") })
        {
            foreach (var duplicate in new[] { false, true })
            {
                test.Desktop.Projects = duplicate ? [other, new("p1", "local", "local")] : [other];
                var run = new ScheduledTaskRequest(Guid.NewGuid().ToString(), "run", "daily", current.Task.Revision);
                Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Route, run, ApiJson.Wire, ct)).StatusCode);
            }
        }
        Assert.Empty(test.Desktop.Writes);
    }

    [Fact(Timeout = 60000)]
    public async Task LegacyDirectoryTaskIsVisibleWithoutRetargetingItToProjectless()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var test = new Fixture();
        Execute(test.Db, "UPDATE automations SET project_id=NULL,target_type=NULL,cwds='[\"legacy\"]' WHERE id='daily'");
        var (phone, _) = await test.Host.Phone();
        using var client = phone;
        var current = (await client.GetFromJsonAsync<ScheduledTaskDetailPage>(Route + "/daily", ApiJson.Wire, ct))!;
        Assert.False(current.Task.CanRun);
        Assert.False(current.Task.CanEdit);
        var run = new ScheduledTaskRequest(Guid.NewGuid().ToString(), "run", "daily", current.Task.Revision);
        Assert.Equal(HttpStatusCode.NotImplemented, (await client.PostAsJsonAsync(Route, run, ApiJson.Wire, ct)).StatusCode);
        Assert.Empty(test.Desktop.Writes);
    }

    [Theory]
    [InlineData("FREQ=HOURLY;INTERVAL=1", true)]
    [InlineData("FREQ=HOURLY;INTERVAL=25", false)]
    [InlineData("FREQ=WEEKLY;BYDAY=MO,MO;BYHOUR=10;BYMINUTE=12", false)]
    [InlineData("FREQ=WEEKLY;BYDAY=MO;BYHOUR=24;BYMINUTE=12", false)]
    [InlineData("FREQ=MINUTELY;INTERVAL=1", false)]
    [InlineData("FREQ=WEEKLY;BYDAY=MO,WE;BYHOUR=09;BYMINUTE=05", true)]
    public void OnlySupportedLocalSchedulesCanBeCreated(string rule, bool allowed) =>
        Assert.Equal(allowed, ScheduledTaskCommands.SupportedSchedule(rule));

    private static void ScheduleReply(FixtureDesktopStream stream, System.Text.Json.Nodes.JsonObject request, object result) =>
        stream.Feed(JsonSerializer.Serialize(new { id = request["id"]!.GetValue<string>(), jsonrpc = "2.0", result }, ApiJson.Wire));

    [Theory(Timeout = 30000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ScheduleDiscoveryRequiresTheExactDesktopToolsAndSchemas(bool available)
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureDesktopFactory();
        var pending = new DesktopProjectTools(factory).ScheduleSupportAsync(ct);
        var stream = Assert.Single(factory.Connections);
        var request = await stream.Next("tools/list", ct);
        Assert.Equal("all", request["params"]!["threadStartKind"]!.GetValue<string>());
        ScheduleReply(stream, request, new
        {
            tools = new object[]
            {
                new { @namespace = available ? "codex_app" : "other", name = "automation_update", inputSchema = new { } },
                new { @namespace = "codex_app", name = "create_thread", inputSchema = available ? new { } : null }
            }
        });
        Assert.Equal(new DesktopScheduleSupport(available, available), await pending);
        Assert.True(stream.Closed);
    }

    [Theory(Timeout = 30000)]
    [InlineData("p1", """{"threadId":"created"}""", true)]
    [InlineData("p1", """{"threadId":"created","hostId":"local","source":"codex","projectId":"p1"}""", true)]
    [InlineData(null, """{"threadId":"created","projectId":null}""", true)]
    [InlineData(null, """{"threadId":"created","projectId":"p1"}""", false)]
    [InlineData("p1", """{"threadId":"created","projectId":null}""", false)]
    [InlineData("p1", """{"threadId":"created","projectId":"p2"}""", false)]
    [InlineData("p1", """{"threadId":"created","projectId":5}""", false)]
    [InlineData("p1", """{"threadId":"created","hostId":"remote"}""", false)]
    [InlineData("p1", """{"threadId":"created","hostId":false}""", false)]
    [InlineData("p1", """{"threadId":"created","source":"chatgpt"}""", false)]
    [InlineData("p1", """{"threadId":"created","source":null}""", false)]
    [InlineData("p1", """{"threadId":"created","source":{}}""", false)]
    [InlineData("p1", """{"threadId":"created","projectId":"p2","projectId":"p1"}""", false)]
    [InlineData("p1", """{"threadId":"created","target":{"type":"project","projectId":"p2"}}""", false)]
    [InlineData("p1", """{"threadId":"created","target":{"type":"projectless"}}""", false)]
    [InlineData("p1", """{"threadId":42}""", false)]
    [InlineData("p1", """{"threadId":"caller"}""", false)]
    public async Task ManualRunRequiresAnUnambiguousReplyForTheRequestedLocalTarget(string? projectId, string body, bool accepted)
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureDesktopFactory();
        var operationId = Guid.NewGuid().ToString();
        var task = new DesktopAutomation("daily", "Synthetic", "cron", "PAUSED", "FREQ=HOURLY;INTERVAL=1",
            projectId, null, "local", "synthetic", "low", null, null, 1, 0, "Test");
        var admissions = 0;
        var pending = new DesktopProjectTools(factory).ApplyScheduleAsync(true, "caller", "turn", operationId,
            NativeScheduledTasks.Arguments(task, true), () => { admissions++; return Task.CompletedTask; }, ct);
        var stream = Assert.Single(factory.Connections);
        var request = await stream.Next("tools/call", ct);
        var parameters = request["params"]!;
        Assert.Equal(1, admissions);
        Assert.Equal("codex_app", parameters["namespace"]!.GetValue<string>());
        Assert.Equal("create_thread", parameters["tool"]!.GetValue<string>());
        Assert.Equal("local", parameters["hostId"]!.GetValue<string>());
        Assert.Equal("mobile-schedule-" + operationId, parameters["callId"]!.GetValue<string>());
        var target = parameters["arguments"]!["target"]!;
        Assert.Equal(projectId is null ? "projectless" : "project", target["type"]!.GetValue<string>());
        Assert.Equal(projectId, target["projectId"]?.GetValue<string>());
        ScheduleReply(stream, request, new { success = true, contentItems = new[] { new { type = "inputText", text = body } } });
        if (accepted) Assert.Equal("created", await pending);
        else
        {
            var fault = await Assert.ThrowsAsync<ApiFault>(() => pending);
            Assert.Equal("command_outcome_unknown", fault.Code);
            Assert.False(fault.Retryable);
        }
        Assert.True(stream.Closed);
        Assert.Single(factory.Connections);
    }
}
