using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.Observation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class ObservedMessageOwner(INativeMessageOwner inner) : INativeMessageOwner
{
    public Func<Task>? BeforeStart { get; set; }
    public Func<Task>? BeforeModel { get; set; }
    public TaskCompletionSource Queued { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task<DesktopOwnerObservation?> OwnerAsync(string id, NativeReadScope scope, JsonElement? metadata, CancellationToken ct) => inner.OwnerAsync(id, scope, metadata, ct);
    public Task<DesktopPendingObservation> PendingAsync(string id, CancellationToken ct) => inner.PendingAsync(id, ct);
    public async Task StartMessageAsync(DesktopOwnerObservation owner, JsonObject parameters, Action verify, CancellationToken ct)
    { if (BeforeStart is { } before) await before(); var sending = inner.StartMessageAsync(owner, parameters, verify, ct); Queued.TrySetResult(); await sending; }
    public async Task UpdateModelAsync(DesktopOwnerObservation owner, string model, string? effort, string expectedModel, string? expectedEffort, Action verify, CancellationToken ct)
    { if (BeforeModel is { } before) await before(); var sending = inner.UpdateModelAsync(owner, model, effort, expectedModel, expectedEffort, verify, ct); Queued.TrySetResult(); await sending; }
    public async Task UpdateComposerAsync(DesktopOwnerObservation owner, JsonObject settings, string expectedModel, string? expectedEffort, Action verify, CancellationToken ct)
    { if (BeforeModel is { } before) await before(); var sending = inner.UpdateComposerAsync(owner, settings, expectedModel, expectedEffort, verify, ct); Queued.TrySetResult(); await sending; }
}

public sealed class NativeMessageAdmissionTests
{
    private static void Configure(NativeSourcePeer native)
    {
        native.ExtraSend = (stream, request) =>
        {
            switch (request.GetProperty("method").GetString())
            {
                case "model/list": stream.Reply(request, new { data = new[] { new { model = "model", supportedReasoningEfforts = new[] { new { reasoningEffort = "low" } }, defaultReasoningEffort = "low" }, new { model = "model-new", supportedReasoningEfforts = new[] { new { reasoningEffort = "high" } }, defaultReasoningEffort = "high" } } }); break;
                case "plugin/installed": stream.Reply(request, new { marketplaces = Array.Empty<object>() }); break;
                case "thread/turns/list": stream.Reply(request, new { data = new[] { new { id = "turn", status = "inProgress" } } }); break;
                case "thread/items/list": stream.Reply(request, new { data = new[] { new { turnId = "turn", item = new { id = "form", type = "agentMessage", questions = new[] { new { title = "Which?", options = new[] { "A", "B" } } } } } } }); break;
                default: throw new InvalidOperationException("Desktop answers must use the current IPC owner, never direct session mutations.");
            }
        };
    }
    private static NativeCodexSource Source(NativeSourcePeer native, DesktopPeerFixture desktop, INativeMessageOwner writer)
    {
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop.Subscriptions);
        var questions = new NativeQuestions(native.Context, native.Observations, native.Clock, reads);
        var messages = new NativeMessages(native.Context, native.Observations, new NativeComposerCatalog(native.Context, native.Clock), new NativeSessionConnection(native.Context, native.Rpc, native.Observations), writer, (id, _) => questions.Invalidate(id));
        var answers = new NativeQuestionAnswers(native.Context, questions, sender: messages, invalidate: (id, _) => questions.Invalidate(id));
        return new(native.Context, native.Observations, native.Clock, questions: questions, answers: answers, messages: messages);
    }
    [Fact(Timeout = 60000)]
    public async Task OrdinaryDesktopAnswerRechecksRealLogoutAndExpiryAtQueuedWriterAndKeepsKnownFailure()
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var expire in new[] { false, true })
        {
            await using var desktop = await DesktopPeerFixture.CreateAsync(); await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop.Subscriptions)); Configure(native);
            var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop.Subscriptions); var owner = new ObservedMessageOwner(new NativeMessageOwner(reads, desktop.Commands));
            var clock = new AccountClock(); await using var server = new ServerFixture { OverrideSource = Source(native, desktop, owner), ConfigureServices = services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock); } }; server.UseRealHttp();
            var (phone, _) = await server.Phone(); using var client = phone; var (other, secondSession) = await server.Phone(); using var second = other;
            var page = (await client.GetFromJsonAsync<QuestionPage>("/v1/threads/fixture/questions", ApiJson.Wire, ct))!; Assert.True(page.CanAnswer); var question = Assert.Single(page.Questions);
            var request = new AnswerRequest(Guid.NewGuid().ToString(), question.Id, question.TurnId, "A"); Task? blocking = null;
            owner.BeforeStart = async () => { desktop.Stream.BlockBodyWrites = true; desktop.Stream.BodyWriteRelease = new(TaskCreationOptions.RunContinuationsAsynchronously); blocking = desktop.Client.RequestAsync(DesktopOperation.ReadModelSettings, new { conversationId = "fixture" }, "owner", ct); await desktop.Stream.BodyWriteStarted.Task.WaitAsync(ct); };
            try
            {
                var sending = client.PostAsJsonAsync("/v1/threads/fixture/questions/respond", request, ApiJson.Wire, ct); await owner.Queued.Task.WaitAsync(ct); var headers = desktop.Stream.HeaderWrites;
                if (expire) clock.Now = clock.Now.AddDays(1); else { using var logout = await client.PostAsync("/v1/auth/logout", null, ct); logout.EnsureSuccessStatusCode(); }
                desktop.Stream.BodyWriteRelease!.TrySetResult();
                try { await blocking!; }
                catch (Exception blockedReadError) { throw new InvalidOperationException("Synthetic queued-writer read failed; expiry=" + expire + "; connections=" + desktop.Factory.Connections.Count + "; transport=" + desktop.Stream.Diagnostics(), blockedReadError); }
                // A mutation that removed the writer guard must fail by observed
                // bytes/journal outcome rather than hanging for a missing ACK.
                if (await Task.WhenAny(sending, desktop.Operations.Reader.WaitToReadAsync(ct).AsTask()) != sending && desktop.Operations.Reader.TryRead(out var unsafeCommand)) desktop.Stream.Reply(unsafeCommand, new { result = new { turn = new { id = "turn" } } });
                using var denied = await sending; Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode); Assert.Equal(headers, desktop.Stream.HeaderWrites); Assert.False(desktop.Operations.Reader.TryRead(out _));
                using var journal = JsonDocument.Parse((await server.Services.GetRequiredService<IPrivateDocuments>().ReadAsync("operations.json", 131072, ct))!);
                var row = journal.RootElement.GetProperty("rows").EnumerateObject().Single().Value;
                Assert.True(row.TryGetProperty("failure", out var failure)); Assert.Equal(401, failure.GetProperty("status").GetInt32()); Assert.Equal(expire ? "access_expired" : "device_revoked", failure.GetProperty("code").GetString());
                if (expire)
                {
                    using var refreshed = await second.PostAsJsonAsync("/v1/auth/refresh", new RefreshRequest(secondSession.RefreshToken, Guid.NewGuid().ToString()), ct); refreshed.EnsureSuccessStatusCode();
                    var session = (await refreshed.Content.ReadFromJsonAsync<DeviceSession>(ApiJson.Wire, ct))!; second.DefaultRequestHeaders.Authorization = new("Bearer", session.AccessToken);
                }
                owner.BeforeStart = null; var retry = second.PostAsJsonAsync("/v1/threads/fixture/questions/respond", request, ApiJson.Wire, ct); var command = await desktop.Operations.Reader.ReadAsync(ct);
                Assert.Equal("thread-follower-start-turn", command["method"]!.GetValue<string>()); desktop.Stream.Reply(command, new { result = new { turn = new { id = "turn" } } }); using var accepted = await retry; accepted.EnsureSuccessStatusCode();
                Assert.Equal(1, desktop.Stream.Methods.Count(method => method == "thread-follower-start-turn"));
            }
            finally { desktop.Stream.BodyWriteRelease?.TrySetResult(); }
        }
    }
    [Fact(Timeout = 60000)]
    public async Task RealMessageOwnerModelUpdateRechecksQueuedAuthorityWithoutChangingSettings()
    {
        var ct = TestContext.Current.CancellationToken; await using var desktop = await DesktopPeerFixture.CreateAsync(); await using var native = new NativeSourcePeer(_ => new DesktopThreadObservations(desktop.Subscriptions)); Configure(native);
        var reads = new NativeDesktopReadOwner(native.Context, native.Observations, desktop.Subscriptions); var owner = new ObservedMessageOwner(new NativeMessageOwner(reads, desktop.Commands));
        await using var messages = new NativeMessages(native.Context, native.Observations, new NativeComposerCatalog(native.Context, native.Clock), new NativeSessionConnection(native.Context, native.Rpc, native.Observations), owner);
        var epoch = await native.Context.IdentityAsync(ct); var authorized = true; Task? blocking = null;
        owner.BeforeModel = async () => { desktop.Stream.BlockBodyWrites = true; desktop.Stream.BodyWriteRelease = new(TaskCreationOptions.RunContinuationsAsynchronously); blocking = desktop.Client.RequestAsync(DesktopOperation.ReadModelSettings, new { conversationId = "fixture" }, "owner", ct); await desktop.Stream.BodyWriteStarted.Task.WaitAsync(ct); };
        void Check() { if (!authorized) throw new ApiFault(401, "device_revoked", "Synthetic revocation during model preparation."); }
        try
        {
            var sending = messages.SendAsync("fixture", new(Guid.NewGuid().ToString(), "Synthetic", "model-new", "high", [], []), [], new(epoch, "synthetic", () => { Check(); return Task.CompletedTask; }, Check), false, ct);
            await owner.Queued.Task.WaitAsync(ct); var headers = desktop.Stream.HeaderWrites; authorized = false; desktop.Stream.BodyWriteRelease!.TrySetResult(); await blocking!;
            if (await Task.WhenAny(sending, desktop.Operations.Reader.WaitToReadAsync(ct).AsTask()) != sending && desktop.Operations.Reader.TryRead(out var unsafeCommand)) { desktop.Model = "model-new"; desktop.Effort = "high"; desktop.Stream.Reply(unsafeCommand, new { applied = true }); }
            var denied = await Assert.ThrowsAsync<ApiFault>(() => sending); Assert.Equal("device_revoked", denied.Code); Assert.Equal(headers, desktop.Stream.HeaderWrites); Assert.Equal("model", desktop.Model); Assert.Equal("low", desktop.Effort);
            Assert.False(desktop.Operations.Reader.TryRead(out _));
        }
        finally { desktop.Stream.BodyWriteRelease?.TrySetResult(); }
    }
}
