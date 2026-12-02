using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Observation;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Observation;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class AnswerPeer : INativeConsentOwner, INativeAnswerSender, IQuestionSource, INativeReadOwner, IAsyncDisposable
{
    public NativeSourcePeer Native { get; } = new();
    public NativeQuestions Questions { get; }
    public NativeQuestionAnswers Answers { get; }
    public NativeCodexSource Source { get; }
    public JsonElement Input = JsonSerializer.SerializeToElement(new { });
    public JsonArray Pending = [];
    public QuestionPage Page = new(1, "chat", [new("question", "turn", "Which?", ["A", "B"], null)], false, true, null, "fixture", 0);
    public bool OwnerCurrent = true, PendingCurrent = true, Replied;
    public bool HoldReply { get; set; }
    public bool HoldOwners { get; set; }
    public int OwnerReads;
    public Channel<string> OwnerEntered { get; } = Channel.CreateUnbounded<string>();
    public TaskCompletionSource OwnerRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int PendingReads, Admissions, Invalidations;
    public Action? BeforeReply;
    public Action? AfterReply { get; set; }
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ConcurrentQueue<JsonObject> Replies { get; } = new();
    public ConcurrentQueue<JsonObject> Sends { get; } = new();
    public AnswerPeer()
    {
        Native.Thread = JsonSerializer.SerializeToElement(new { id = "chat" });
        Questions = new(Native.Context, Native.Observations, Native.Clock, this);
        Answers = new(Native.Context, this, this, this, (id, _) => { Questions.Invalidate(id); Interlocked.Increment(ref Invalidations); });
        Source = new(Native.Context, Native.Observations, Native.Clock, questions: Questions, answers: Answers);
        Native.ExtraSend = (stream, request) => throw new InvalidOperationException("Consent must not read transcript or send raw RPC.");
    }
    private bool Flag(string name) => Input.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    private string? Text(string name) => Input.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.Deserialize<string>(ApiJson.Wire) : null;
    public async Task<DesktopOwnerObservation> OwnerAsync(string id, NativeReadScope scope, JsonElement metadata, CancellationToken ct)
    { Interlocked.Increment(ref OwnerReads); Native.Context.Check(scope); if (HoldOwners) { OwnerEntered.Writer.TryWrite(id); await OwnerRelease.Task; } return new(id, Text("owner") ?? "owner", new() { ["resumeState"] = "resumed" }, "default", "turn", 1, () => OwnerCurrent); }
    async Task<DesktopOwnerObservation?> INativeReadOwner.OwnerAsync(string id, NativeReadScope scope, JsonElement? metadata, CancellationToken ct) => await OwnerAsync(id, scope, metadata ?? default, ct);
    public Task<DesktopPendingObservation> PendingAsync(string id, CancellationToken ct) => FreshPendingAsync(id, ct);
    public Task<DesktopPendingObservation> FreshPendingAsync(string id, CancellationToken ct)
    {
        Interlocked.Increment(ref PendingReads); if (Replied && Flag("afterError")) throw new ApiFault(503, "desktop_state_unavailable", "Synthetic readback unavailable.");
        return Task.FromResult(new DesktopPendingObservation(Replied ? Text("afterOwner") ?? Text("owner") ?? "owner" : Text("owner") ?? "owner", 1,
            Replied && Input.TryGetProperty("afterOtherId", out var other) ? new JsonArray(new JsonObject { ["id"] = ObservationPeer.Node(other) }) : Replied && !Flag("afterPresent") ? [] : (JsonArray)Pending.DeepClone(), "waiting", true, () => PendingCurrent));
    }
    public async Task ReplyAsync(DesktopOwnerObservation owner, DesktopPendingObservation pending, JsonNode requestId, JsonObject response, Action verify, CancellationToken ct)
    {
        BeforeReply?.Invoke(); verify();
        Replies.Enqueue(new() { ["owner"] = owner.Owner, ["id"] = owner.ThreadId, ["requestId"] = requestId.DeepClone(), ["response"] = response.DeepClone() }); Replied = true;
        Entered.TrySetResult(); if (HoldReply) await Release.Task; AfterReply?.Invoke();
        if (Flag("lostAck")) throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost acknowledgement.");
        if (Flag("refused")) throw new ApiFault(422, "command_rejected", "Synthetic known refusal.");
    }
    public Task<QuestionPage> QuestionsAsync(string id, string epoch, CancellationToken ct) => Task.FromResult(Page);
    public async Task SendAnswerAsync(string id, string turnId, string operationId, string text, string epoch, Func<Task> admit, Action verify, CancellationToken ct)
    {
        await admit(); verify();
        Sends.Enqueue(new() { ["id"] = id, ["message"] = new JsonObject { ["operationId"] = operationId, ["text"] = text, ["model"] = null, ["effort"] = null, ["pluginIds"] = new JsonArray(), ["attachmentIds"] = new JsonArray() }, ["attachments"] = new JsonArray(), ["epoch"] = epoch });
    }
    public async Task<CommandContext> Start()
    { var epoch = await Source.IdentityAsync(TestContext.Current.CancellationToken); return new(epoch, "host:phone", () => { Interlocked.Increment(ref Admissions); return Task.CompletedTask; }, () => { }); }
    public async ValueTask DisposeAsync() { Release.TrySetResult(); OwnerRelease.TrySetResult(); await Source.DisposeAsync(); await Native.DisposeAsync(); }
}

public sealed class NativeQuestionAnswerTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
    [Fact(Timeout = 30000)]
    public async Task NativeAnswersHaveIndependentAdmissionAndShutdownDrainsUncancellablePreparation()
    {
        var ct = TestContext.Current.CancellationToken; using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "native-answer-cases.json"), ct)); var row = fixtures.RootElement[0];
        await using var peer = new AnswerPeer { Pending = (JsonArray)ObservationPeer.Node(row.GetProperty("pending"))!, HoldOwners = true }; var context = await peer.Start(); var request = row.GetProperty("request").Deserialize<AnswerRequest>(ApiJson.Wire)!;
        try
        {
            var work = Enumerable.Range(0, 16).Select(_ => peer.Answers.AnswerAsync("chat", request, context, ct)).ToArray(); for (var index = 0; index < 16; index++) await peer.OwnerEntered.Reader.ReadAsync(ct); var reads = peer.Native.Requests.Count;
            Assert.Equal("source_busy", (await Assert.ThrowsAsync<ApiFault>(() => peer.Answers.AnswerAsync("chat", request, context, ct).WaitAsync(TimeSpan.FromSeconds(2), ct))).Code); Assert.Equal(16, peer.OwnerReads); Assert.Equal(reads, peer.Native.Requests.Count);
            var closing = peer.Source.DisposeAsync().AsTask(); Assert.False(closing.IsCompleted); peer.OwnerRelease.TrySetResult(); await closing;
            foreach (var task in work) Assert.NotNull(await Record.ExceptionAsync(() => task)); Assert.Empty(peer.Replies); Assert.Empty(peer.Sends);
            Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => peer.Answers.AnswerAsync("chat", request, context, ct))).Code);
        }
        finally { peer.OwnerRelease.TrySetResult(); }
    }
    [Fact(Timeout = 60000)]
    public async Task QuestionValidationAndReplyEnvelopesMatchActualLegacyUtf16Rules()
    {
        var ct = TestContext.Current.CancellationToken; using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "question-reply-cases.json"), ct)); Assert.Equal(19, fixtures.RootElement.GetArrayLength());
        foreach (var row in fixtures.RootElement.EnumerateArray())
        {
            var page = row.GetProperty("page").Deserialize<QuestionPage>(ApiJson.Wire)!; var request = row.GetProperty("request").Deserialize<AnswerRequest>(ApiJson.Wire)!;
            string Format() => QuestionAnswerRules.Text(QuestionAnswerRules.Validate(page, request), request.Answer);
            if (row.TryGetProperty("error", out var expected)) { var error = Assert.Throws<ApiFault>(Format); Assert.Equal(expected.GetProperty("code").GetString(), error.Code); Assert.Equal(expected.GetProperty("status").GetInt32(), error.Status); }
            else Assert.Equal(row.GetProperty("expectedText").Deserialize<string>(ApiJson.Wire), Format());
        }
    }

    [Fact(Timeout = 60000)]
    public async Task NativeQuestionRepliesMatchActualLegacyConsentAndOrdinaryDeliveryContracts()
    {
        var ct = TestContext.Current.CancellationToken; using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "native-answer-cases.json"), ct), new JsonDocumentOptions { MaxDepth = 128 }); Assert.Equal(30, fixtures.RootElement.GetArrayLength());
        foreach (var row in fixtures.RootElement.EnumerateArray())
        {
            await using var peer = new AnswerPeer { Input = row.Clone(), Pending = (JsonArray)ObservationPeer.Node(row.GetProperty("pending"))!, Page = row.GetProperty("page").Deserialize<QuestionPage>(ApiJson.Wire)! }; peer.Native.Thread = row.GetProperty("metadata").Clone(); var context = await peer.Start();
            if (row.TryGetProperty("wrongEpoch", out var changed) && changed.ValueKind == JsonValueKind.True) context = context with { Epoch = "former" };
            var request = row.GetProperty("request").Deserialize<AnswerRequest>(ApiJson.Wire)!;
            if (row.TryGetProperty("error", out var expected))
            {
                var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Answers.AnswerAsync("chat", request, context, ct));
                var saferReadback = row.GetProperty("name").GetString() == "readback-unavailable";
                Assert.Equal(saferReadback ? "command_outcome_unknown" : expected.GetProperty("code").GetString(), error.Code); Assert.Equal(saferReadback ? 504 : expected.GetProperty("status").GetInt32(), error.Status);
            }
            else await peer.Answers.AnswerAsync("chat", request, context, ct);
            Assert.True(JsonNode.DeepEquals(ObservationPeer.Node(row.GetProperty("replies")), new JsonArray(peer.Replies.Select(value => value.DeepClone()).ToArray())), row.GetProperty("name").GetString());
            Assert.True(JsonNode.DeepEquals(ObservationPeer.Node(row.GetProperty("sends")), JsonSerializer.SerializeToNode(peer.Sends.ToArray(), ApiJson.Wire)), row.GetProperty("name").GetString());
            Assert.Equal(row.GetProperty("pendingReads").GetInt32(), peer.PendingReads);
            Assert.All(peer.Native.Requests, native => Assert.Contains(native.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/read" }));
        }
    }

    [Fact(Timeout = 30000)]
    public async Task ConsentRechecksOwnerPendingAndDeviceAtActualDispatchAndNeverSendsText()
    {
        var ct = TestContext.Current.CancellationToken; using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "native-answer-cases.json"), ct)); var row = fixtures.RootElement[0];
        foreach (var kind in new[] { "owner", "pending", "device" })
        {
            await using var peer = new AnswerPeer { Pending = (JsonArray)ObservationPeer.Node(row.GetProperty("pending"))! }; var context = await peer.Start(); var request = row.GetProperty("request").Deserialize<AnswerRequest>(ApiJson.Wire)!;
            var authorized = true; context = context with { Check = () => { if (!authorized) throw new ApiFault(401, "unauthorized", "Synthetic revoked device."); } };
            peer.BeforeReply = () => { if (kind == "owner") peer.OwnerCurrent = false; if (kind == "pending") peer.PendingCurrent = false; if (kind == "device") authorized = false; };
            var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Answers.AnswerAsync("chat", request, context, ct)); Assert.Equal(kind == "device" ? "unauthorized" : "source_changed", error.Code); Assert.Empty(peer.Replies); Assert.Empty(peer.Sends);
        }
    }
}
