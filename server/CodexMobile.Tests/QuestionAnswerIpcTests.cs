using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Observation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class ObservedConsentOwner(INativeConsentOwner inner) : INativeConsentOwner
{
    public Func<Task>? BeforeQueue { get; set; }
    public TaskCompletionSource Queued { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<DesktopOwnerObservation> OwnerAsync(string id, NativeReadScope scope, JsonElement metadata, CancellationToken ct) => inner.OwnerAsync(id, scope, metadata, ct);
    public Task<DesktopPendingObservation> FreshPendingAsync(string id, CancellationToken ct) => inner.FreshPendingAsync(id, ct);
    public async Task ReplyAsync(DesktopOwnerObservation owner, DesktopPendingObservation pending, JsonNode requestId, JsonObject response, Action verify, CancellationToken ct)
    { if (BeforeQueue is { } before) await before(); var sending = inner.ReplyAsync(owner, pending, requestId, response, verify, ct); Queued.TrySetResult(); await sending; }
}

public sealed class QuestionAnswerIpcTests
{
    private static async Task<JsonObject> State(CancellationToken ct)
    {
        using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!, "native-answer-cases.json"), ct));
        var requests = (JsonArray)ObservationPeer.Node(fixtures.RootElement[0].GetProperty("pending"))!; requests[0]!["params"]!["threadId"] = "fixture";
        requests[0]!["params"]!["arguments"] = new JsonObject { ["private-native-only"] = "never-mobile" };
        var state = JsonNode.Parse("{\"resumeState\":\"resumed\",\"threadRuntimeStatus\":{\"type\":\"active\",\"activeFlags\":[\"waitingForInput\"]},\"turns\":[],\"requests\":[]}")!.AsObject(); state["requests"] = requests; return state;
    }
    private static NativeCodexSource Source(NativeSourcePeer native, DesktopPeerFixture desktop, INativeConsentOwner owner)
    {
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop.Subscriptions); var questions = new NativeQuestions(native.Context, native.Observations, native.Clock, reads);
        var answers = new NativeQuestionAnswers(native.Context, questions, owner, invalidate: (id, _) => questions.Invalidate(id));
        return new(native.Context, native.Observations, native.Clock, questions: questions, answers: answers);
    }
    private static void Resolve(DesktopPeerFixture desktop)
    { var snapshot = desktop.Snapshot(); snapshot["requests"] = new JsonArray(); snapshot["threadRuntimeStatus"] = new JsonObject { ["type"] = "idle" }; desktop.SetSnapshot(snapshot, 2); }

    [Fact(Timeout = 60000)]
    public async Task McpHttpUsesOnlyExactFramedConsentAndDurablyReplaysAcknowledgedOrUncertainOutcome()
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var test in new[] { (Choice: "Allow once", Lost: false), (Choice: "Decline", Lost: false), (Choice: "Allow once", Lost: true) })
        {
            await using var desktop = await DesktopPeerFixture.CreateAsync(); desktop.SetSnapshot(await State(ct), 1);
            await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop.Subscriptions)); native.ExtraSend = (_, _) => throw new InvalidOperationException("MCP consent must not load transcripts or send raw RPC.");
            var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop.Subscriptions); var owner = new NativeDesktopCommandOwner(reads, desktop.Subscriptions, desktop.Commands);
            await using var server = new ServerFixture { OverrideSource = Source(native, desktop, owner) }; var (phone, _) = await server.Phone(); using var client = phone;
            var page = (await client.GetFromJsonAsync<QuestionPage>("/v1/threads/fixture/questions", ApiJson.Wire, ct))!; var question = Assert.Single(page.Questions); Assert.True(page.CanAnswer); Assert.DoesNotContain("never-mobile", question.Question);
            var request = new AnswerRequest(Guid.NewGuid().ToString(), question.Id, question.TurnId, test.Choice);
            var sending = client.PostAsJsonAsync("/v1/threads/fixture/questions/respond", request, ct); var command = await desktop.Operations.Reader.ReadAsync(ct);
            Assert.Equal("thread-follower-submit-mcp-server-elicitation-response", command["method"]!.GetValue<string>()); Assert.Equal("owner", command["targetClientId"]!.GetValue<string>());
            var parameters = command["params"]!.AsObject(); Assert.Equal(3, parameters.Count); Assert.Equal("fixture", parameters["conversationId"]!.GetValue<string>()); Assert.Equal(42d, parameters["requestId"]!.GetValue<double>());
            var response = parameters["response"]!.AsObject(); Assert.Equal(3, response.Count); Assert.Equal(test.Choice == "Allow once" ? "accept" : "decline", response["action"]!.GetValue<string>()); Assert.Null(response["_meta"]); if (test.Choice == "Allow once") Assert.Empty(response["content"]!.AsObject()); else Assert.Null(response["content"]);
            if (test.Lost) desktop.Stream.Disconnect(); else { Resolve(desktop); desktop.Stream.Reply(command, new { ok = true }); }
            using var reply = await sending; reply.EnsureSuccessStatusCode(); var result = await reply.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct); Assert.Equal(test.Lost ? CommandState.Uncertain : CommandState.Accepted, result!.Status);
            using var replay = await client.PostAsJsonAsync("/v1/threads/fixture/questions/respond", request, ct); replay.EnsureSuccessStatusCode(); Assert.Equal(result, await replay.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
            Assert.False(desktop.Operations.Reader.TryRead(out _)); Assert.Equal(1, desktop.Factory.Connections.Sum(stream => stream.Methods.Count(method => method == "thread-follower-submit-mcp-server-elicitation-response")));
            Assert.All(native.Requests, row => Assert.Contains(row.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/read" }));
        }
    }

    [Fact(Timeout = 30000)]
    public async Task McpHttpRechecksTheRealDeviceAtQueuedWriterAndCannotGrantAfterLogout()
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var expire in new[] { false, true })
        {
        await using var desktop = await DesktopPeerFixture.CreateAsync(); desktop.SetSnapshot(await State(ct), 1);
        await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop.Subscriptions)); native.ExtraSend = (_, _) => throw new InvalidOperationException("No consent transcript fallback.");
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop.Subscriptions); var owner = new ObservedConsentOwner(new NativeDesktopCommandOwner(reads, desktop.Subscriptions, desktop.Commands));
        var clock = new AccountClock(); await using var server = new ServerFixture { OverrideSource = Source(native, desktop, owner), ConfigureServices = services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock); } }; var (phone, _) = await server.Phone(); using var client = phone; var (other, secondSession) = await server.Phone(); using var second = other;
        var question = Assert.Single((await client.GetFromJsonAsync<QuestionPage>("/v1/threads/fixture/questions", ApiJson.Wire, ct))!.Questions); var request = new AnswerRequest(Guid.NewGuid().ToString(), question.Id, question.TurnId, "Allow once"); Task? blocking = null;
        owner.BeforeQueue = async () => { desktop.Stream.BlockBodyWrites = true; desktop.Stream.BodyWriteRelease = new(TaskCreationOptions.RunContinuationsAsynchronously); blocking = desktop.Client.RequestAsync(DesktopOperation.ReadModelSettings, new { conversationId = "fixture" }, "owner", ct); await desktop.Stream.BodyWriteStarted.Task.WaitAsync(ct); };
        try
        {
            var sending = client.PostAsJsonAsync("/v1/threads/fixture/questions/respond", request, ct); await owner.Queued.Task.WaitAsync(ct); var headers = desktop.Stream.HeaderWrites;
            if (expire) clock.Now = clock.Now.AddDays(1); else { using var logout = await client.PostAsync("/v1/auth/logout", null, ct); logout.EnsureSuccessStatusCode(); }
            desktop.Stream.BodyWriteRelease!.TrySetResult(); await blocking!;
            using var denied = await sending; Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode); Assert.Equal(headers, desktop.Stream.HeaderWrites); Assert.False(desktop.Operations.Reader.TryRead(out _));
            using var journal = JsonDocument.Parse((await server.Services.GetRequiredService<IPrivateDocuments>().ReadAsync("operations.json", 131072, ct))!);
            Assert.True(journal.RootElement.GetProperty("rows").EnumerateObject().Single().Value.TryGetProperty("failure", out var failed), "A proven pre-wire authorization refusal must not remain an unknown reservation."); Assert.Equal(401, failed.GetProperty("status").GetInt32()); if (expire) Assert.Equal("access_expired", failed.GetProperty("code").GetString());
            if (expire)
            {
                using var refreshed = await second.PostAsJsonAsync("/v1/auth/refresh", new RefreshRequest(secondSession.RefreshToken, Guid.NewGuid().ToString()), ct); refreshed.EnsureSuccessStatusCode(); var session = (await refreshed.Content.ReadFromJsonAsync<DeviceSession>(ApiJson.Wire, ct))!; second.DefaultRequestHeaders.Authorization = new("Bearer", session.AccessToken);
            }
            owner.BeforeQueue = null; var retry = second.PostAsJsonAsync("/v1/threads/fixture/questions/respond", request, ct); var command = await desktop.Operations.Reader.ReadAsync(ct); Resolve(desktop); desktop.Stream.Reply(command, new { ok = true }); using var accepted = await retry; accepted.EnsureSuccessStatusCode();
            Assert.Equal(1, desktop.Stream.Methods.Count(method => method == "thread-follower-submit-mcp-server-elicitation-response"));
        }
        finally { desktop.Stream.BodyWriteRelease?.TrySetResult(); }
        }
    }
}
