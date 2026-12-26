using System.Text;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Goals;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.Observation;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class GoalPeer : INativeReadOwner, IAsyncDisposable
{
    internal NativeSourcePeer Native { get; } = new();
    internal NativeGoals Goals { get; }
    internal NativeCodexSource Source { get; }
    internal JsonNode? Current;
    internal List<JsonElement> Writes { get; } = [];
    internal List<JsonElement> FeatureReads { get; } = [];
    internal bool? GoalToolsEnabled { get; set; } = true;
    internal JsonElement Config { get; }
    private readonly NativeSessionConnection sessions;
    private readonly bool desktop;
    internal int GoalReads;
    internal GoalPeer(JsonElement row)
    {
        Config = row.GetProperty("config").Clone(); desktop = row.GetProperty("route").GetString() == "desktop"; Current = LegacyJson.Own(row.GetProperty("initial")); Native.Thread = row.GetProperty("metadata").Clone();
        Native.ExtraSend = (stream, request) =>
        {
            var method = request.GetProperty("method").GetString(); var parameters = request.GetProperty("params");
            if (method == "thread/goal/get")
            {
                GoalReads++;
                if (Flag("readFailure") || Flag("lostReadback") && GoalReads > 2) { stream.Error(request, -32000, "Synthetic missing readback"); return; }
                if (Flag("readInvalid")) { stream.Reply(request, new { }); return; }
                stream.Reply(request, new JsonObject { ["goal"] = Current?.DeepClone() }); return;
            }
            if (method == "experimentalFeature/list")
            {
                FeatureReads.Add(parameters.Clone());
                stream.Reply(request, new { data = new[] { new { name = "goals", enabled = GoalToolsEnabled, defaultEnabled = true } }, nextCursor = (string?)null });
                return;
            }
            Writes.Add(request.Clone());
            if (method == "thread/resume")
            {
                if (Flag("inUse")) { stream.Error(request, -32000, "already has an active writer"); return; }
                if (Flag("race")) Current!["objective"] = "Concurrent edit";
                if (Flag("usage")) { Current!["tokensUsed"] = 1000; Current["timeUsedSeconds"] = 40; }
                stream.Reply(request, new { thread = Native.Thread, model = "m" }); return;
            }
            if (Flag("reject")) { stream.Error(request, -32000, "Synthetic refusal"); return; }
            if (method == "thread/goal/clear") { if (!Flag("noClear")) Current = null; stream.Reply(request, new { cleared = !Flag("noClear") }); return; }
            if (method != "thread/goal/set") throw new InvalidOperationException("Unexpected goal method.");
            Current ??= new JsonObject { ["threadId"] = "chat", ["objective"] = "Synthetic goal 🌍\ud800", ["tokensUsed"] = 20, ["timeUsedSeconds"] = 10, ["tokenBudget"] = null, ["createdAt"] = 1 };
            foreach (var pair in parameters.EnumerateObject()) Current[pair.Name] = LegacyJson.Own(pair.Value);
            stream.Reply(request, new JsonObject { ["goal"] = Current.DeepClone() });
        };
        sessions = new(Native.Context, Native.Rpc, Native.Observations); Goals = new(Native.Context, sessions, desktop ? this : null);
        Source = new(Native.Context, Native.Observations, Native.Clock, goals: Goals);
    }
    internal bool Flag(string name) => Config.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    internal async Task<CommandContext> Authority(CancellationToken ct)
    {
        var epoch = await Native.Context.IdentityAsync(ct);
        return new(epoch, "synthetic", () => Task.CompletedTask, () => { });
    }
    public Task<DesktopOwnerObservation?> OwnerAsync(string id, NativeReadScope scope, JsonElement? metadata, CancellationToken ct) => Task.FromResult<DesktopOwnerObservation?>(new(id, "owner", new JsonObject { ["resumeState"] = "resumed" }, "default", null, 1, () => true));
    public Task<DesktopPendingObservation> PendingAsync(string id, CancellationToken ct) => throw new InvalidOperationException("Goal reads must not inspect pending messages.");
    public async ValueTask DisposeAsync() { await Source.DisposeAsync(); await sessions.DisposeAsync(); }
}

internal sealed class GoalHttpSource(string? error) : ICodexSource, IGoalSource
{
    internal List<object> Delivered { get; } = [];
    internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal bool Hold { get; set; }
    public Capabilities Capabilities => new();
    public SourceHealth Health => new("ready", null);
    public Task<string> IdentityAsync(CancellationToken ct) => Task.FromResult("epoch");
    public Task<GoalPage> GoalAsync(string id, string epoch, CancellationToken ct) => Task.FromResult(new GoalPage(id, "revision", null, [], true, null, null));
    public async Task MutateGoalAsync(string id, GoalMutation input, CommandContext authority, CancellationToken ct)
    {
        Entered.TrySetResult(); if (Hold) await Release.Task; await authority.Admit(); authority.Check(); Delivered.Add(new { id, input });
        if (error == "known") throw new ApiFault(409, "goal_conflict", "Synthetic conflict");
        if (error == "unknown") throw new ApiFault(504, "command_outcome_unknown", "Synthetic missing acknowledgement");
        if (error is not null) throw new InvalidOperationException("Synthetic failure");
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class GoalTests
{
    internal static Task<JsonDocument> Cases(CancellationToken ct) => Read();
    private static async Task<JsonDocument> Read() => JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!, "goal-cases.json"), TestContext.Current.CancellationToken), new JsonDocumentOptions { MaxDepth = 128 });
    internal static void Equal(JsonElement expected, object actual, string label)
    {
        static JsonNode? Sorted(JsonNode? node) => node switch
        {
            JsonObject fields => new JsonObject(fields.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => KeyValuePair.Create(pair.Key, Sorted(pair.Value)))),
            JsonArray items => new JsonArray(items.Select(Sorted).ToArray()), _ => node?.DeepClone()
        };
        using var doc = JsonDocument.Parse(NativeJson.Serialize(actual), new JsonDocumentOptions { MaxDepth = 128 }); var left = LegacyJson.Stringify(Sorted(LegacyJson.Own(expected))); var right = LegacyJson.Stringify(Sorted(LegacyJson.Own(doc.RootElement)));
        Assert.True(left == right, label + ": expected " + left[..Math.Min(800, left.Length)] + "; actual " + right[..Math.Min(800, right.Length)]);
    }
    [Fact(Timeout = 30000)]
    public async Task GoalPagesMatchActualLegacyControlsRevisionsUtf16AndFileBackedRestrictions()
    {
        using var data = await Cases(TestContext.Current.CancellationToken); var rows = data.RootElement.GetProperty("projections"); Assert.Equal(20, rows.GetArrayLength());
        foreach (var row in rows.EnumerateArray())
        {
            if (row.TryGetProperty("error", out var error)) { var failed = Assert.Throws<ApiFault>(() => GoalProjection.Page("chat", row.GetProperty("source"))); Assert.Equal(error.GetProperty("code").GetString(), failed.Code); Assert.Equal(error.GetProperty("status").GetInt32(), failed.Status); }
            else Equal(row.GetProperty("expected"), GoalProjection.Page("chat", row.GetProperty("source")), "goal page");
        }
    }
    [Fact(Timeout = 120000)]
    public async Task ProductionNativeGoalHttpPagesPreserveEverySupportedActionAndDesktopGuidanceForAndroid()
    {
        var ct = TestContext.Current.CancellationToken; using var data = await Cases(ct); var bridge = new JsonArray();
        foreach (var route in new[] { "session", "desktop" }) foreach (var row in data.RootElement.GetProperty("projections").EnumerateArray().Where(value => value.TryGetProperty("expected", out _)))
        {
            var seed = data.RootElement.GetProperty("native").EnumerateArray().First(value => value.GetProperty("route").GetString() == route && value.GetProperty("config").GetProperty("name").GetString() == "read");
            var config = (JsonObject)LegacyJson.Own(seed)!; config["initial"] = LegacyJson.Own(row.GetProperty("source").GetProperty("goal")); using var owned = JsonDocument.Parse(LegacyJson.Stringify(config), new JsonDocumentOptions { MaxDepth = 128 });
            await using var peer = new GoalPeer(owned.RootElement); await using var server = new ServerFixture { OverrideSource = peer.Source }; server.UseRealHttp(); var (phone, _) = await server.Phone(); using var client = phone;
            using var response = await client.GetAsync("/v1/threads/chat/goal", ct); response.EnsureSuccessStatusCode(); var raw = await response.Content.ReadAsStringAsync(ct); using var page = JsonDocument.Parse(raw);
            var expected = (JsonObject)LegacyJson.Own(row.GetProperty("expected"))!;
            if (route == "desktop") { expected["actions"] = new JsonArray(); expected["canCreate"] = false; expected["unavailableReason"] = "Goal controls are unavailable on this session connection."; }
            Equal(NativeQueueCommandPeer.Element(expected), page.RootElement, "production goal page"); Assert.Empty(peer.Writes);
            bridge.Add(new JsonObject { ["route"] = route, ["page"] = LegacyJson.Own(page.RootElement) });
        }
        Assert.Equal(26, bridge.Count);
        var fixtureDirectory = Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
        await File.WriteAllTextAsync(Path.Combine(fixtureDirectory, "csharp-goals-observed.json"), LegacyJson.Stringify(bridge), ct);
    }
    [Fact(Timeout = 60000)]
    public async Task NativeGoalsMatchActualSessionAndDesktopAdaptersWithoutImplicitMessagesOrForks()
    {
        var ct = TestContext.Current.CancellationToken; using var data = await Cases(ct); var rows = data.RootElement.GetProperty("native"); Assert.Equal(46, rows.GetArrayLength());
        foreach (var row in rows.EnumerateArray())
        {
            await using var peer = new GoalPeer(row); var authority = await peer.Authority(ct); var label = row.GetProperty("route").GetString() + "/" + row.GetProperty("config").GetProperty("name").GetString();
            async Task Run() { if (peer.Flag("read")) Equal(row.GetProperty("expected"), await peer.Goals.GoalAsync("chat", authority.Epoch, ct), label); else await peer.Goals.MutateGoalAsync("chat", row.GetProperty("input").Deserialize<GoalMutation>(ApiJson.Wire)!, authority, ct); }
            if (row.TryGetProperty("error", out var error)) { var failed = await Assert.ThrowsAsync<ApiFault>(Run); Assert.Equal(error.GetProperty("code").GetString(), failed.Code); Assert.Equal(error.GetProperty("status").GetInt32(), failed.Status); }
            else await Run();
            var writes = peer.Writes.Select(value => new { method = value.GetProperty("method"), @params = value.GetProperty("params") }).ToArray(); Equal(row.GetProperty("writes"), writes, label + " writes"); Equal(row.GetProperty("final"), peer.Current!, label + " final");
            Assert.True(row.GetProperty("goalReads").GetInt32() == peer.GoalReads, label + " read count");
            Assert.DoesNotContain(peer.Native.Requests, value => value.GetProperty("method").GetString() is "turn/start" or "thread/fork" or "thread/goal/delete");
        }
    }
    [Theory(Timeout = 30000)]
    [InlineData("create")]
    [InlineData("edit")]
    [InlineData("resume")]
    public async Task DisabledThreadGoalToolsRefuseActivationWhilePreservingExistingGoalControls(string action)
    {
        var ct = TestContext.Current.CancellationToken;
        using var rows = await Cases(ct);
        await using var peer = new GoalPeer(SessionGoalCase(rows, action)) { GoalToolsEnabled = false };
        var authority = await peer.Authority(ct);
        var page = await peer.Goals.GoalAsync("chat", authority.Epoch, ct);
        Assert.False(page.CanCreate);
        Assert.DoesNotContain("edit", page.Actions);
        Assert.DoesNotContain("resume", page.Actions);
        Assert.Equal(action switch { "create" => [], "edit" => ["remove", "pause"], _ => new[] { "remove" } }, page.Actions);
        var publicPage = JsonSerializer.SerializeToElement(page, ApiJson.Wire);
        Assert.Equal("goal_tools_disabled", publicPage.GetProperty("unavailableCode").GetString());
        Assert.Equal("Goal tools are disabled in this chat.", page.UnavailableReason);
        Assert.Empty(peer.Writes);

        var input = new GoalMutation(Guid.NewGuid().ToString(), page.Revision, action, action == "resume" ? null : "Fixture objective");
        var refused = await Assert.ThrowsAsync<ApiFault>(() => peer.Goals.MutateGoalAsync("chat", input, authority, ct));
        Assert.Equal("goal_tools_disabled", refused.Code);
        Assert.All(peer.FeatureReads, parameters => Assert.Equal("chat", parameters.GetProperty("threadId").GetString()));
        Assert.DoesNotContain(peer.Native.Requests, request => request.GetProperty("method").GetString() is "thread/goal/set" or "turn/start");
    }

    [Theory(Timeout = 30000)]
    [InlineData("pause")]
    [InlineData("remove")]
    public async Task DisabledGoalToolsNeverPreventStoppingAnExistingGoal(string action)
    {
        var ct = TestContext.Current.CancellationToken;
        using var rows = await Cases(ct);
        await using var peer = new GoalPeer(SessionGoalCase(rows, action)) { GoalToolsEnabled = false };
        var authority = await peer.Authority(ct);
        var page = await peer.Goals.GoalAsync("chat", authority.Epoch, ct);
        Assert.Contains(action, page.Actions);
        await peer.Goals.MutateGoalAsync("chat", new(Guid.NewGuid().ToString(), page.Revision, action), authority, ct);
        Assert.Single(peer.FeatureReads);
        Assert.Equal(action == "remove" ? "thread/goal/clear" : "thread/goal/set", peer.Writes[^1].GetProperty("method").GetString());
    }

    [Fact(Timeout = 30000)]
    public async Task UnloadedGoalPageStaysReadOnlyAndActivationRequiresScopedProofAfterResume()
    {
        var ct = TestContext.Current.CancellationToken;
        using var rows = await Cases(ct);
        await using var peer = new GoalPeer(SessionGoalCase(rows, "create")) { GoalToolsEnabled = null };
        peer.Native.Thread = JsonSerializer.SerializeToElement(new { id = "chat", status = new { type = "notLoaded" } });
        var authority = await peer.Authority(ct);
        var page = await peer.Goals.GoalAsync("chat", authority.Epoch, ct);
        Assert.True(page.CanCreate);
        Assert.Empty(peer.FeatureReads);
        Assert.Empty(peer.Writes);

        var input = new GoalMutation(Guid.NewGuid().ToString(), page.Revision, "create", "Fixture objective");
        var refused = await Assert.ThrowsAsync<ApiFault>(() => peer.Goals.MutateGoalAsync("chat", input, authority, ct));
        Assert.Equal("goal_tools_unverified", refused.Code);
        Assert.True(refused.Retryable);
        var methods = peer.Native.Requests.Select(request => request.GetProperty("method").GetString()).ToList();
        Assert.Contains("thread/resume", methods);
        Assert.True(methods.IndexOf("thread/resume") < methods.IndexOf("experimentalFeature/list"));
        Assert.DoesNotContain("thread/goal/set", methods);
    }

    private static JsonElement SessionGoalCase(JsonDocument rows, string action) =>
        rows.RootElement.GetProperty("native").EnumerateArray().First(value =>
            value.GetProperty("route").GetString() == "session" && value.GetProperty("config").GetProperty("name").GetString() == action);

    [Theory(Timeout = 60000)]
    [ClassData(typeof(HttpFixtureBatches))]
    public async Task GoalHttpMatchesActualFastifyValidationOrderedHashesAndKnownOrUncertainReplay(int batch)
    {
        var ct = TestContext.Current.CancellationToken; using var data = await Cases(ct); var rows = data.RootElement.GetProperty("http"); Assert.Equal(30, rows.GetArrayLength());
        foreach (var row in HttpFixtureBatches.Rows(rows, batch))
        {
            var config = row.GetProperty("config"); var source = new GoalHttpSource(config.TryGetProperty("error", out var error) ? error.GetString() : null); await using var server = new ServerFixture { OverrideSource = source }; var (phone, _) = await server.Phone(); using var client = phone;
            async Task<HttpResponseMessage> Post() => await client.PostAsync("/v1/threads/chat/goal", new StringContent(row.GetProperty("raw").Deserialize<string>(ApiJson.Wire)!, Encoding.UTF8, "application/json"), ct);
            using var response = await Post(); Assert.Equal(row.GetProperty("status").GetInt32(), (int)response.StatusCode);
            using var replay = await Post(); Assert.Equal(row.GetProperty("replayStatus").GetInt32(), (int)replay.StatusCode);
            if (response.IsSuccessStatusCode) { using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct)); Equal(row.GetProperty("response"), body.RootElement, "goal receipt"); Assert.Equal(await response.Content.ReadAsStringAsync(ct), await replay.Content.ReadAsStringAsync(ct)); }
            else
            {
                foreach (var pair in new[] { (Actual: response, Expected: row.GetProperty("response")), (Actual: replay, Expected: row.GetProperty("replay")) })
                {
                    using var body = JsonDocument.Parse(await pair.Actual.Content.ReadAsByteArrayAsync(ct)); Assert.Equal(pair.Expected.GetProperty("error").GetString(), body.RootElement.GetProperty("error").GetString()); Assert.Equal(pair.Expected.GetProperty("retryable").GetBoolean(), body.RootElement.GetProperty("retryable").GetBoolean());
                    // AJV owns its schema diagnostic wording; explicit domain
                    // refusals retain their exact existing public error body.
                    if (pair.Expected.GetProperty("error").GetString() != "invalid_request") Equal(pair.Expected, body.RootElement, "goal refusal");
                }
            }
            Equal(row.GetProperty("delivered"), source.Delivered, "goal delivered");
            if (row.TryGetProperty("payloadHash", out var expected)) { var bytes = await server.Services.GetRequiredService<IPrivateDocuments>().ReadAsync("operations.json", 131072, ct); using var journal = JsonDocument.Parse(bytes!); Assert.Equal(expected.GetString(), journal.RootElement.GetProperty("rows").EnumerateObject().Single().Value.GetProperty("hash").GetString()); }
        }
    }
    [Theory(Timeout = 60000)]
    [InlineData("create")]
    [InlineData("edit")]
    [InlineData("pause")]
    [InlineData("resume")]
    [InlineData("remove")]
    [InlineData("lost-readback")]
    [InlineData("reject")]
    public async Task GoalHttpUsesProductionNativeCommandsAndReopensDurableReceiptsWithoutRepeatingThem(string name)
    {
        var ct = TestContext.Current.CancellationToken; using var data = await Cases(ct); var row = data.RootElement.GetProperty("native").EnumerateArray().First(value => value.GetProperty("route").GetString() == "session" && value.GetProperty("config").GetProperty("name").GetString() == name);
        using var directory = new TestDirectory(); var state = Path.Combine(directory.Root, "state"); DeviceSession original; string reply;
        await using (var peer = new GoalPeer(row))
        await using (var server = new ServerFixture { OverrideSource = peer.Source, StateDirectory = state })
        {
            server.UseRealHttp(); var (phone, session) = await server.Phone(); original = session; using var client = phone;
            var raw = LegacyJson.Stringify(row.GetProperty("input")); using var response = await client.PostAsync("/v1/threads/chat/goal", new StringContent(raw, Encoding.UTF8, "application/json"), ct); reply = await response.Content.ReadAsStringAsync(ct);
            Assert.Equal(name == "reject" ? 409 : 200, (int)response.StatusCode); var writes = peer.Writes.Count;
            using var replay = await client.PostAsync("/v1/threads/chat/goal", new StringContent(raw, Encoding.UTF8, "application/json"), ct); Assert.Equal(response.StatusCode, replay.StatusCode); Assert.Equal(reply, await replay.Content.ReadAsStringAsync(ct)); Assert.Equal(writes, peer.Writes.Count);
            if (name != "reject") { using var body = JsonDocument.Parse(reply); Assert.Equal(name == "lost-readback" ? "uncertain" : "accepted", body.RootElement.GetProperty("status").GetString()); }
        }
        await using var nextPeer = new GoalPeer(row); await using var reopened = new ServerFixture { OverrideSource = nextPeer.Source, StateDirectory = state }; using var next = reopened.CreateClient(); next.DefaultRequestHeaders.Authorization = new("Bearer", original.AccessToken);
        using var saved = await next.PostAsync("/v1/threads/chat/goal", new StringContent(LegacyJson.Stringify(row.GetProperty("input")), Encoding.UTF8, "application/json"), ct); Assert.Equal(reply, await saved.Content.ReadAsStringAsync(ct)); Assert.Empty(nextPeer.Writes);
    }
    [Theory(Timeout = 30000)]
    [InlineData("pause", "device_revoked")]
    [InlineData("pause", "access_expired")]
    [InlineData("remove", "device_revoked")]
    [InlineData("remove", "access_expired")]
    public async Task BothNativeGoalWritersRecheckAuthorityAtTheActualQueuedJsonLineWithoutSendingBytes(string action, string code)
    {
        var ct = TestContext.Current.CancellationToken; using var data = await Cases(ct); var initial = data.RootElement.GetProperty("native")[0].GetProperty("initial"); var transport = new MessageWriterGate(); var clock = new AccountClock(); var rpc = new NativeRpc(transport, clock); var observations = new SessionThreadObservations(rpc);
        await using var context = new NativeSourceContext(rpc, observations); await using var sessions = new NativeSessionConnection(context, rpc, observations); await using var goals = new NativeGoals(context, sessions);
        transport.Inner.OnSend = request =>
        {
            switch (request.GetProperty("method").GetString())
            {
                case "initialize": case "initialized": break;
                case "account/read": transport.Inner.Reply(request, new { account = new { type = "chatgpt", id = "synthetic-user" }, workspaceRouting = new { chatgptAccountId = "workspace-one" } }); break;
                case "thread/read": transport.Inner.Reply(request, new { thread = new { id = "chat", status = new { type = "idle" } } }); break;
                case "thread/resume": transport.Inner.Reply(request, new { thread = new { id = "chat" }, model = "m" }); break;
                case "thread/goal/get": transport.Inner.Reply(request, new { goal = initial }); break;
                default: throw new InvalidOperationException("A denied goal writer must not send its frame.");
            }
        };
        var epoch = await context.IdentityAsync(ct); var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); Task? blocker = null; var admits = 0; var authorized = true; var checks = 0;
        async Task Admit()
        {
            if (++admits != 3) return; transport.Block = true; blocker = rpc.ReadAsync("thread/read", new { threadId = "blocker" }, ct); await transport.Entered.Task.WaitAsync(ct); ready.TrySetResult();
        }
        void Verify() { checks++; if (!authorized) throw new ApiFault(401, code, "Synthetic final-writer refusal."); }
        var authority = new CommandContext(epoch, "synthetic", Admit, Verify); var page = GoalProjection.Page("chat", NativeQueueCommandPeer.Element(new { goal = initial }));
        var sending = goals.MutateGoalAsync("chat", new(Guid.NewGuid().ToString(), page.Revision, action), authority, ct);
        try
        {
            await ready.Task.WaitAsync(ct); Assert.False(sending.IsCompleted); authorized = false; transport.Release.TrySetResult(); await blocker!;
            var denied = await Assert.ThrowsAsync<ApiFault>(() => sending); Assert.Equal(code, denied.Code); Assert.Equal(401, denied.Status); Assert.True(checks >= 2);
            Assert.DoesNotContain("thread/goal/set", transport.Inner.Methods); Assert.DoesNotContain("thread/goal/clear", transport.Inner.Methods); Assert.False(transport.Inner.Closed);
        }
        finally { transport.Release.TrySetResult(); }
    }
    [Fact(Timeout = 30000)]
    public async Task GoalShutdownBoundsPendingChangesClosesAdmissionSynchronouslyAndDrainsHeldPreparation()
    {
        var ct = TestContext.Current.CancellationToken; using var data = await Cases(ct); var row = data.RootElement.GetProperty("native").EnumerateArray().First(value => value.GetProperty("route").GetString() == "session" && value.GetProperty("config").GetProperty("name").GetString() == "pause");
        await using var peer = new GoalPeer(row); var original = await peer.Authority(ct); var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var admits = 0;
        var authority = original with { Admit = async () => { if (++admits == 3) { ready.TrySetResult(); await release.Task; } } }; var input = row.GetProperty("input").Deserialize<GoalMutation>(ApiJson.Wire)!;
        var first = peer.Goals.MutateGoalAsync("chat", input, authority, ct); await ready.Task.WaitAsync(ct); var pending = Enumerable.Range(0, 15).Select(_ => peer.Goals.MutateGoalAsync("chat", input, authority, ct)).ToArray();
        var refused = Assert.Throws<ApiFault>(() => { _ = peer.Goals.MutateGoalAsync("chat", input, authority, ct); }); Assert.Equal("source_busy", refused.Code);
        var closing = peer.Goals.DisposeAsync().AsTask();
        try
        {
            Assert.False(closing.IsCompleted); Assert.Throws<ApiFault>(() => { _ = peer.Goals.MutateGoalAsync("chat", input, authority, ct); });
            // Let shutdown cancel queued waiters before releasing the held lane;
            // otherwise admission closure can win their cancellation race.
            foreach (var waiting in pending) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
            release.TrySetResult();
            var failed = await Assert.ThrowsAsync<ApiFault>(() => first); Assert.Equal("source_changed", failed.Code);
            await closing; Assert.Single(peer.Writes); Assert.Equal("thread/resume", peer.Writes[0].GetProperty("method").GetString());
        }
        finally { release.TrySetResult(); await closing; }
    }
    [Fact(Timeout = 30000)]
    public async Task GoalCallerCancellationCannotAbandonItsJournalOrReleaseStateBeforeSettlement()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); var state = Path.Combine(directory.Root, "state"); var source = new GoalHttpSource(null) { Hold = true };
        var server = new ServerFixture { OverrideSource = source, StateDirectory = state }; server.UseRealHttp(); var (phone, session) = await server.Phone(); using var client = phone;
        var request = new GoalMutation(Guid.NewGuid().ToString(), "revision", "edit", "Keep my objective 🌍\ud800"); using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            var sending = client.PostAsJsonAsync("/v1/threads/chat/goal", request, ApiJson.Wire, caller.Token); await source.Entered.Task.WaitAsync(ct); caller.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
            var stopping = server.Services.GetRequiredService<CodexMobile.Server.Hosting.ServerLifetime>().StopAsync(ct); Assert.False(stopping.IsCompleted);
            await Assert.ThrowsAsync<IOException>(async () => await CodexMobile.Infrastructure.Persistence.StateLease.AcquireAsync(state, 17900, ct)); source.Release.TrySetResult(); await stopping; await server.DisposeAsync();
            var nextSource = new GoalHttpSource(null); await using var reopened = new ServerFixture { OverrideSource = nextSource, StateDirectory = state }; using var next = reopened.CreateClient(); next.DefaultRequestHeaders.Authorization = new("Bearer", session.AccessToken);
            using var replay = await next.PostAsJsonAsync("/v1/threads/chat/goal", request, ApiJson.Wire, ct); replay.EnsureSuccessStatusCode(); using var body = JsonDocument.Parse(await replay.Content.ReadAsByteArrayAsync(ct)); Assert.Equal("accepted", body.RootElement.GetProperty("status").GetString()); Assert.Empty(nextSource.Delivered); Assert.Single(source.Delivered);
        }
        finally { source.Release.TrySetResult(); await server.DisposeAsync(); }
    }
}
