using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.Observation;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class LifecyclePeer : IAsyncDisposable
{
    internal NativeSourcePeer Native { get; } = new();
    internal NativeChatLifecycle Chats { get; }
    internal NativeCodexSource Source { get; }
    internal NativeCatalog Catalog { get; }
    internal NativeSessionConnection Sessions { get; }
    internal JsonObject Metadata { get; }
    internal JsonObject Target { get; }
    internal JsonElement Config { get; }
    internal List<object> Writes { get; } = [];
    internal List<object> Checkpoints { get; } = [];
    internal int ItemReads;
    internal Action<string>? AfterCommand { get; set; }
    internal bool Flag(string name) => Config.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    internal LifecyclePeer(JsonElement row, IChatProjectMemberships? memberships = null, IDesktopThreadActivityTool? projectAssignments = null,
        CatalogState? projectState = null, JsonElement[]? nativeProjects = null)
    {
        Config = row.GetProperty("config").Clone(); Metadata = (JsonObject)LegacyJson.Own(row.GetProperty("metadata"))!; Target = (JsonObject)LegacyJson.Own(row.GetProperty("target"))!; Target["name"] = LegacyJson.Own(row.GetProperty("result").GetProperty("thread").GetProperty("name"));
        Native.Clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("now").GetInt64()); Native.ThreadForId = id => NativeQueueCommandPeer.Element(id == "chat" ? Metadata : Target);
        var state = projectState ?? new CatalogState(row.GetProperty("root").GetString()!);
        if (Flag("projectless")) state.Saved = JsonSerializer.SerializeToElement(new Dictionary<string, object> { ["local-projects"] = new { }, ["thread-project-assignments"] = new { }, ["projectless-thread-ids"] = new[] { "chat" } });
        Catalog = new(Native.Context, Native.Observations, Native.Clock, state, projectAssignments: projectAssignments); Sessions = new(Native.Context, Native.Rpc, Native.Observations); Chats = new(Native.Context, Native.Observations, Catalog, Sessions, Native.Clock, memberships); Source = new(Native.Context, Native.Observations, Native.Clock, Catalog, chats: Chats);
        Native.ExtraSend = (stream, request) =>
        {
            var method = request.GetProperty("method").GetString(); var parameters = request.GetProperty("params");
            if (method == "project/list" && nativeProjects is not null) { stream.Reply(request, new { data = nativeProjects, nextCursor = (string?)null }); return; }
            if (method == "project/list") { stream.Reply(request, new { data = Flag("missingProject") ? Array.Empty<object>() : [new { id = "p1", name = "Synthetic project" }, new { id = "p2", name = "Other project" }], nextCursor = (string?)null }); return; }
            if (method == "project/read") { stream.Reply(request, new { project = new { id = "p1", name = "Synthetic project", roots = new[] { new { path = row.GetProperty("root").GetString() } } } }); return; }
            if (method == "thread/list" && projectState is not null)
            {
                var listed = (JsonObject)Metadata.DeepClone();
                listed["updatedAt"] ??= 100;
                var seed = JsonSerializer.SerializeToElement(new { id = "catalog-seed", name = "Project catalog seed", source = "appServer", updatedAt = 100, projectId = (string?)null });
                stream.Reply(request, new { data = new[] { NativeQueueCommandPeer.Element(listed), seed }, nextCursor = (string?)null });
                return;
            }
            if (method == "thread/turns/list") { stream.Reply(request, new { data = new[] { new { id = Flag("wrongTail") ? "later" : "turn", status = Flag("activeTail") ? "inProgress" : "completed" } } }); return; }
            if (method == "thread/items/list")
            {
                ItemReads++;
                if (Flag("loop") || Flag("badCursor") || Flag("twoPages") && !parameters.TryGetProperty("cursor", out _)) { stream.Reply(request, new { data = Array.Empty<object>(), nextCursor = Flag("badCursor") ? (object)new { invalid = true } : "page2" }); return; }
                if (Flag("largePage")) { stream.Reply(request, new { data = Enumerable.Range(0, 51).Select(_ => new { id = "other" }).ToArray(), nextCursor = (string?)null }); return; }
                stream.Reply(request, new { data = new[] { new { turnId = Flag("wrongTurn") ? "other" : "turn", item = new { id = Flag("missingItem") ? "absent" : row.GetProperty("input").GetProperty("messageId").Deserialize<string>(ApiJson.Wire), type = Flag("userItem") ? "userMessage" : "agentMessage" } } }, nextCursor = (string?)null }); return;
            }
            Writes.Add(new { method, @params = parameters.Clone() });
            if (Flag("rejected")) { stream.Error(request, -32000, "Synthetic refusal"); return; }
            if (method == "thread/name/set" && !Flag("noReadback")) (parameters.GetProperty("threadId").GetString() == "chat" ? Metadata : Target)["name"] = LegacyJson.Own(parameters.GetProperty("name"));
            if (Flag("lostAck")) { stream.Disconnect(); return; }
            AfterCommand?.Invoke(method!);
            if (method == "thread/name/set") stream.Reply(request, new { }); else if (method is "thread/start" or "thread/fork") stream.Reply(request, row.GetProperty("result")); else throw new InvalidOperationException("Unexpected native lifecycle operation.");
        };
    }
    internal async Task<CommandContext> Authority(CancellationToken ct) => new(await Native.Context.IdentityAsync(ct), "synthetic", () => Task.CompletedTask, () => { });
    internal BranchCheckpoints Hooks() => new(() => { Checkpoints.Add(new { kind = "dispatch" }); return Task.CompletedTask; }, thread => { Checkpoints.Add(new { kind = "created", thread }); return Task.CompletedTask; });
    public async ValueTask DisposeAsync() { await Source.DisposeAsync(); await Sessions.DisposeAsync(); }
}

internal sealed class LifecycleHttpSource(string? error) : ICodexSource, IChatLifecycleSource
{
    internal List<object> Calls { get; } = [];
    internal string Name = "Original";
    internal static ThreadSummary Summary(string title = "Branch 🌍\ud800") => new("destination", title, 1000000, "idle", false, "Synthetic project") { ProjectId = "p1" };
    public Capabilities Capabilities => new() { CreateThreads = error != "disabled", RenameThreads = error != "disabled", MessageBranching = error != "disabled" };
    public SourceHealth Health => new("ready", null);
    public Task<string> IdentityAsync(CancellationToken ct) => Task.FromResult("epoch");
    private void Fail()
    {
        if (error == "known") throw new ApiFault(409, "command_rejected", "Synthetic refusal");
        if (error is "unknown" or "confirmed" or "confirm-later") throw new ApiFault(504, "command_outcome_unknown", "Synthetic missing acknowledgement");
        if (error == "generic") throw new InvalidOperationException("Synthetic failure");
    }
    public async Task<ThreadSummary> CreateThreadAsync(CreateThreadRequest input, CommandContext authority, CancellationToken ct)
    { await authority.Admit(); authority.Check(); Calls.Add(new { method = "create", input }); Fail(); return Summary("New chat"); }
    public async Task RenameThreadAsync(string id, RenameThreadRequest input, CommandContext authority, CancellationToken ct)
    { await authority.Admit(); authority.Check(); Calls.Add(new { method = "rename", id, input }); if (error == "confirmed") Name = input.Name; Fail(); Name = input.Name; }
    public Task<string> ThreadNameAsync(string id, string epoch, CancellationToken ct) { Calls.Add(new { method = "name", id }); return Task.FromResult(Name); }
    public async Task<ThreadSummary> BranchThreadAsync(string id, BranchRequest input, BranchCheckpoints hooks, ThreadSummary? known, CommandContext authority, CancellationToken ct)
    {
        await authority.Admit(); authority.Check(); Calls.Add(new { method = "branch", id, input, known }); Fail();
        if (known is null) { await hooks.Dispatch(); if (error is "created-unknown" or "created-repair") { await hooks.Created(Summary()); throw new ApiFault(504, "command_outcome_unknown", "Synthetic setup failure"); } }
        if (error == "created-unknown") throw new ApiFault(504, "command_outcome_unknown", "Synthetic setup failure"); return Summary();
    }
    public void InvalidateChats(string epoch) { if (error == "invalidation") throw ApiFault.SourceChanged(); }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class ChatLifecycleTests
{
    internal static async Task<JsonDocument> Cases(CancellationToken ct) => JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!, "lifecycle-cases.json"), ct), new JsonDocumentOptions { MaxDepth = 128 });
    [Fact(Timeout = 120000)]
    public async Task NativeChatLifecycleMatchesActualDesktopAndSessionCreationRenameAndMessageForks()
    {
        var ct = TestContext.Current.CancellationToken; using var data = await Cases(ct); var rows = data.RootElement.GetProperty("native"); Assert.Equal(90, rows.GetArrayLength());
        foreach (var row in rows.EnumerateArray())
        {
            await using var peer = new LifecyclePeer(row); var authority = await peer.Authority(ct); var kind = row.GetProperty("kind").GetString(); var label = row.GetProperty("route").GetString() + "/" + kind + "/" + row.GetProperty("config").GetProperty("name").GetString();
            async Task Run()
            {
                if (kind == "rename") await peer.Chats.RenameThreadAsync("chat", row.GetProperty("input").Deserialize<RenameThreadRequest>(ApiJson.Wire)!, authority, ct);
                else if (kind == "create") { var created = await peer.Chats.CreateThreadAsync(row.GetProperty("input").Deserialize<CreateThreadRequest>(ApiJson.Wire)!, authority, ct); GoalTests.Equal(row.GetProperty("expected"), created, label); }
                else { var branched = await peer.Chats.BranchThreadAsync("chat", row.GetProperty("input").Deserialize<BranchRequest>(ApiJson.Wire)!, peer.Hooks(), row.TryGetProperty("known", out var known) ? known.Deserialize<ThreadSummary>(ApiJson.Wire) : null, authority, ct); GoalTests.Equal(row.GetProperty("expected"), branched, label); }
            }
            if (row.TryGetProperty("error", out var error)) { var failed = await Assert.ThrowsAsync<ApiFault>(Run); Assert.True(failed.Code == error.GetProperty("code").GetString() && failed.Status == error.GetProperty("status").GetInt32(), label + ": " + failed.Code); }
            else await Run();
            GoalTests.Equal(row.GetProperty("writes"), peer.Writes, label + " writes"); GoalTests.Equal(row.GetProperty("checkpoints"), peer.Checkpoints, label + " checkpoints"); Assert.Equal(row.GetProperty("itemReads").GetInt32(), peer.ItemReads);
            Assert.DoesNotContain(peer.Native.Requests, value => value.GetProperty("method").GetString() is "turn/start" or "thread/resume" or "thread/goal/set");
        }
    }
    [Theory(Timeout = 120000)]
    [ClassData(typeof(HttpFixtureBatches))]
    public async Task ChatLifecycleHttpMatchesActualFastifyCoercionDomainErrorsOrderedHashesAndRecovery(int batch)
    {
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = TestContext.Current.CancellationToken };
        using var data = await Cases(parallel.CancellationToken);
        var rows = data.RootElement.GetProperty("http");
        Assert.Equal(80, rows.GetArrayLength());
        await Parallel.ForEachAsync(HttpFixtureBatches.Rows(rows, batch), parallel, async (row, ct) =>
        {
            var config = row.GetProperty("config"); var error = config.TryGetProperty("error", out var failure) ? failure.GetString() : null; var source = new LifecycleHttpSource(error); await using var server = new ServerFixture { OverrideSource = source }; var (phone, _) = await server.Phone(); using var client = phone;
            var kind = row.GetProperty("kind").GetString(); var path = kind == "create" ? "/v1/threads" : "/v1/threads/chat/" + (kind == "rename" ? "name" : "branch");
            async Task<HttpResponseMessage> Post() => await client.PostAsync(path, new StringContent(row.GetProperty("raw").Deserialize<string>(ApiJson.Wire)!, Encoding.UTF8, "application/json"), ct);
            using var response = await Post(); Assert.True((int)response.StatusCode == row.GetProperty("status").GetInt32(), kind + "/" + row.GetProperty("raw").GetString()![..Math.Min(100, row.GetProperty("raw").GetString()!.Length)] + " status: " + (int)response.StatusCode);
            if (error == "confirm-later") source.Name = "Name 🌍\ud800";
            using var replay = await Post(); Assert.Equal(row.GetProperty("replayStatus").GetInt32(), (int)replay.StatusCode);
            foreach (var pair in new[] { (Actual: response, Expected: row.GetProperty("response")), (Actual: replay, Expected: row.GetProperty("replay")) })
            {
                using var body = JsonDocument.Parse(await pair.Actual.Content.ReadAsByteArrayAsync(ct));
                if (pair.Actual.IsSuccessStatusCode || pair.Expected.GetProperty("error").GetString() is not ("invalid_request" or "body_too_large")) GoalTests.Equal(pair.Expected, body.RootElement, "lifecycle response");
                else { Assert.Equal(pair.Expected.GetProperty("error").GetString(), body.RootElement.GetProperty("error").GetString()); Assert.Equal(pair.Expected.GetProperty("retryable").GetBoolean(), body.RootElement.GetProperty("retryable").GetBoolean()); }
            }
            GoalTests.Equal(row.GetProperty("calls"), source.Calls, "lifecycle calls");
            if (row.TryGetProperty("payloadHash", out var hash))
            {
                var bytes = await server.Services.GetRequiredService<IPrivateDocuments>().ReadAsync(kind == "branch" ? "branches.json" : "operations.json", 131072, ct); using var journal = JsonDocument.Parse(bytes!); Assert.Equal(hash.GetString(), journal.RootElement.GetProperty("rows").EnumerateObject().Single().Value.GetProperty("hash").GetString());
            }
        });
    }
    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreationRevocationBeforeAnyDispatchIsKnownButAfterStartAcknowledgementRemainsUncertain(bool afterStart)
    {
        var ct = TestContext.Current.CancellationToken; using var data = await Cases(ct); var row = data.RootElement.GetProperty("native").EnumerateArray().First(value => value.GetProperty("kind").GetString() == "create" && value.GetProperty("config").GetProperty("name").GetString() == "normal");
        await using var peer = new LifecyclePeer(row); var authority = await peer.Authority(ct); var authorized = afterStart;
        if (afterStart) peer.AfterCommand = method => { if (method == "thread/start") authorized = false; };
        void Check() { if (!authorized) throw new ApiFault(401, "device_revoked", "Synthetic revocation."); }
        authority = authority with { Admit = () => { Check(); return Task.CompletedTask; }, Check = Check };
        var failed = await Assert.ThrowsAsync<ApiFault>(() => peer.Chats.CreateThreadAsync(row.GetProperty("input").Deserialize<CreateThreadRequest>(ApiJson.Wire)!, authority, ct));
        Assert.Equal(afterStart ? "command_outcome_unknown" : "device_revoked", failed.Code); Assert.Equal(afterStart ? 504 : 401, failed.Status); Assert.Equal(afterStart ? 1 : 0, peer.Writes.Count);
    }
    [Theory(Timeout = 30000)]
    [InlineData("create")]
    [InlineData("rename")]
    public async Task ConfirmedChatEffectsCannotBecomeKnownFailuresBecauseAnObsoleteCacheIsInvalidated(string kind)
    {
        var ct = TestContext.Current.CancellationToken; var source = new LifecycleHttpSource("invalidation"); await using var server = new ServerFixture { OverrideSource = source }; var (phone, _) = await server.Phone(); using var client = phone;
        var operation = Guid.NewGuid().ToString(); object input = kind == "create" ? new CreateThreadRequest(operation, "p1") : new RenameThreadRequest(operation, "New name"); var path = kind == "create" ? "/v1/threads" : "/v1/threads/chat/name";
        using var response = await client.PostAsJsonAsync(path, input, ApiJson.Wire, ct); response.EnsureSuccessStatusCode(); using var result = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct)); Assert.Equal("accepted", result.RootElement.GetProperty("status").GetString());
        using var replay = await client.PostAsJsonAsync(path, input, ApiJson.Wire, ct); replay.EnsureSuccessStatusCode(); Assert.Equal(await response.Content.ReadAsStringAsync(ct), await replay.Content.ReadAsStringAsync(ct)); Assert.Single(source.Calls);
    }
    [Fact(Timeout = 120000)]
    public async Task LifecycleHttpUsesProductionNativeFacadeAndRecoversLostAcknowledgementOrKnownForkWithoutRecreatingChats()
    {
        var ct = TestContext.Current.CancellationToken; using var data = await Cases(ct); var bridge = new JsonObject();
        foreach (var (kind, name) in new[] { ("create", "normal"), ("rename", "normal"), ("branch", "normal"), ("rename", "no-readback"), ("branch", "wrong-ancestor"), ("create", "lost-ack"), ("rename", "lost-ack"), ("branch", "lost-ack") })
        {
            var row = data.RootElement.GetProperty("native").EnumerateArray().First(value => value.GetProperty("route").GetString() == "session" && value.GetProperty("kind").GetString() == kind && value.GetProperty("config").GetProperty("name").GetString() == name);
            using var directory = new TestDirectory(); var state = Path.Combine(directory.Root, "state"); var path = kind == "create" ? "/v1/threads" : "/v1/threads/chat/" + (kind == "rename" ? "name" : "branch"); var raw = LegacyJson.Stringify(row.GetProperty("input")); DeviceSession saved; string final;
            await using (var peer = new LifecyclePeer(row))
            await using (var server = new ServerFixture { OverrideSource = peer.Source, StateDirectory = state })
            {
                server.UseRealHttp(); var (phone, session) = await server.Phone(); saved = session; using var client = phone;
                Assert.True(session.Capabilities.CreateThreads); Assert.True(session.Capabilities.RenameThreads); Assert.True(session.Capabilities.MessageBranching);
                async Task<HttpResponseMessage> Post() => await client.PostAsync(path, new StringContent(raw, Encoding.UTF8, "application/json"), ct);
                using var first = await Post();
                Assert.True((int)first.StatusCode == (name == "lost-ack" ? kind == "rename" ? 409 : 503 : kind == "rename" ? 200 : 201), kind + "/" + name + " first status " + (int)first.StatusCode);
                if (name == "lost-ack")
                {
                    using var failure = JsonDocument.Parse(await first.Content.ReadAsByteArrayAsync(ct)); Assert.Equal(kind == "rename" ? "source_changed" : "codex_unavailable", failure.RootElement.GetProperty("error").GetString());
                    // The existing monotonic reconnect gate refuses immediate
                    // reads; advance only the synthetic clock past its max30s.
                    peer.Native.Clock.Now += TimeSpan.FromSeconds(31);
                }
                if (name == "normal") { using var body = JsonDocument.Parse(await first.Content.ReadAsByteArrayAsync(ct)); bridge[kind] = LegacyJson.Own(body.RootElement); bridge["capabilities"] = LegacyJson.Own(JsonSerializer.SerializeToElement(session.Capabilities, ApiJson.Wire)); }
                var writes = peer.Writes.Count; var itemReads = peer.ItemReads;
                using var second = await Post(); second.EnsureSuccessStatusCode(); Assert.Equal(writes, peer.Writes.Count);
                if (kind == "branch") Assert.Equal(itemReads, peer.ItemReads);
                if (name == "no-readback") peer.Metadata["name"] = row.GetProperty("input").GetProperty("name").Deserialize<string>(ApiJson.Wire)!;
                if (name == "wrong-ancestor") peer.Target["forkedFromId"] = "chat";
                using var third = await Post(); third.EnsureSuccessStatusCode(); final = await third.Content.ReadAsStringAsync(ct); using var settled = JsonDocument.Parse(final);
                Assert.Equal(name == "lost-ack" && kind != "rename" ? "uncertain" : "accepted", settled.RootElement.GetProperty("status").GetString()); Assert.Equal(writes, peer.Writes.Count);
                if (kind == "branch" && name != "lost-ack") Assert.Equal("destination", settled.RootElement.GetProperty("thread").GetProperty("id").GetString());
                Assert.DoesNotContain(peer.Native.Requests, value => value.GetProperty("method").GetString() is "turn/start" or "thread/resume" or "thread/goal/set");
            }
            await using var nextPeer = new LifecyclePeer(row); await using var reopened = new ServerFixture { OverrideSource = nextPeer.Source, StateDirectory = state }; using var next = reopened.CreateClient(); next.DefaultRequestHeaders.Authorization = new("Bearer", saved.AccessToken);
            using var replay = await next.PostAsync(path, new StringContent(raw, Encoding.UTF8, "application/json"), ct); replay.EnsureSuccessStatusCode(); Assert.Equal(final, await replay.Content.ReadAsStringAsync(ct)); Assert.Empty(nextPeer.Writes);
        }
        var fixtureDirectory = Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
        await File.WriteAllTextAsync(Path.Combine(fixtureDirectory, "csharp-lifecycle-observed.json"), LegacyJson.Stringify(bridge), ct);
    }
    [Theory(Timeout = 60000)]
    [InlineData("create")]
    [InlineData("rename")]
    [InlineData("branch")]
    public async Task LifecycleShutdownBoundsAndDrainsPreparedCommandsWithoutDispatchingOrClosingBorrowedSessionResources(string kind)
    {
        var ct = TestContext.Current.CancellationToken; using var data = await Cases(ct); var row = data.RootElement.GetProperty("native").EnumerateArray().First(value => value.GetProperty("kind").GetString() == kind && value.GetProperty("config").GetProperty("name").GetString() == "normal");
        await using var peer = new LifecyclePeer(row); var original = await peer.Authority(ct); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var all = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var admits = 0;
        var authority = original with { Admit = async () => { var count = Interlocked.Increment(ref admits); if (count >= 2) { entered.TrySetResult(); if (count == 17) all.TrySetResult(); await release.Task; } } };
        Task Invoke() => kind switch
        {
            "create" => peer.Chats.CreateThreadAsync(row.GetProperty("input").Deserialize<CreateThreadRequest>(ApiJson.Wire)!, authority, ct),
            "rename" => peer.Chats.RenameThreadAsync("chat", row.GetProperty("input").Deserialize<RenameThreadRequest>(ApiJson.Wire)!, authority, ct),
            _ => peer.Chats.BranchThreadAsync("chat", row.GetProperty("input").Deserialize<BranchRequest>(ApiJson.Wire)!, peer.Hooks(), null, authority, ct)
        };
        var first = Invoke(); await entered.Task.WaitAsync(ct); var pending = Enumerable.Range(0, 15).Select(_ => Invoke()).ToArray(); await all.Task.WaitAsync(ct);
        var busy = Assert.Throws<ApiFault>(() => { _ = Invoke(); }); Assert.Equal("source_busy", busy.Code); var closing = peer.Chats.DisposeAsync().AsTask();
        try
        {
            Assert.False(closing.IsCompleted); Assert.Throws<ApiFault>(() => { _ = Invoke(); }); release.TrySetResult();
            foreach (var task in pending.Prepend(first)) { var denied = await Assert.ThrowsAsync<ApiFault>(() => task); Assert.Equal("source_changed", denied.Code); }
            await closing; Assert.Empty(peer.Writes); Assert.Empty(peer.Checkpoints);
            Assert.Equal(original.Epoch, await peer.Native.Context.IdentityAsync(ct)); var projects = await peer.Catalog.ProjectsAsync(original.Epoch, null, "", ct); Assert.NotEmpty(projects.Projects);
        }
        finally { release.TrySetResult(); await closing; }
    }
}
