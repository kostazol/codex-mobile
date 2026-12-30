using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Observation;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class NativeMessagePeer : INativeMessageOwner, IAsyncDisposable
{
    public NativeSourcePeer Native { get; }
    public CatalogObservations Status { get; } = new();
    public NativeMessages Messages { get; }
    public NativeQuestions Questions { get; }
    public NativeQuestionAnswers Answers { get; }
    public NativeCodexSource Source { get; }
    public List<object> Writes { get; } = [];
    public JsonElement Row { get; }
    public JsonElement Config => Row.GetProperty("config");
    public JsonObject OwnerSettings { get; }
    public MessageRequest Input { get; }
    public ResolvedUpload[] Attachments { get; }
    public bool Authorized = true, OwnerCurrent = true, HoldOwner, HoldStart;
    public string ActiveOwnerTurnId { get; set; } = "turn";
    public int OwnerReads, Invalidations;
    public Action? BeforeStart;
    public TaskCompletionSource OwnerRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Channel<string> OwnerEntered { get; } = Channel.CreateUnbounded<string>();
    public Channel<JsonElement> Started { get; } = Channel.CreateUnbounded<JsonElement>();
    private bool resumed, notified, sent;
    public bool Flag(string key) => Config.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
    private string? Label(string key) => Config.TryGetProperty(key, out var value) ? value.GetString() : null;
    public static JsonNode? Node(JsonElement value) => ObservationPeer.Node(value);
    public static JsonElement Element(object value) { using var document = JsonDocument.Parse(NativeJson.Serialize(value), new JsonDocumentOptions { MaxDepth = 128 }); return document.RootElement.Clone(); }
    public NativeMessagePeer(JsonElement row, INativeTitleGeneration? titleGeneration = null, bool preferLoadedSession = false)
    {
        Row = row.Clone(); var desktop = Row.GetProperty("route").GetString() == "desktop";
        Native = new(_ => Status); Native.Thread = Row.GetProperty("metadata").Clone();
        Input = Row.GetProperty("input").Deserialize<MessageRequest>(ApiJson.Wire)!;
        Attachments = Config.TryGetProperty("attachments", out var attachments) ? attachments.EnumerateArray().Select(value => new ResolvedUpload(value.Deserialize<UploadedAttachment>(ApiJson.Wire)!, value.GetProperty("path").Deserialize<string>(ApiJson.Wire)!)).ToArray() : [];
        OwnerSettings = new() { ["model"] = "model-a", ["reasoningEffort"] = "low", ["resumeState"] = Label("resumeState") ?? "resumed", ["permissionObservation"] = new JsonObject { ["current"] = Node(Row.GetProperty("policy")), ["latest"] = new JsonObject() } };
        var catalog = new NativeComposerCatalog(Native.Context, Native.Clock); var sessions = new NativeSessionConnection(Native.Context, Native.Rpc, Status, sharedDesktop: preferLoadedSession);
        void Invalidate(string id, string epoch) { Interlocked.Increment(ref Invalidations); Questions?.Invalidate(id); }
        Messages = new(Native.Context, Status, catalog, sessions, desktop ? this : null, Invalidate,
            titles: titleGeneration is null ? null : new NativeThreadTitles(Native.Context, titleGeneration, Invalidate), preferLoadedSession: preferLoadedSession);
        Questions = new(Native.Context, Status, Native.Clock); Answers = new(Native.Context, Questions, sender: Messages, invalidate: Invalidate);
        Source = new(Native.Context, Status, Native.Clock, questions: Questions, answers: Answers, messages: Messages);
        Native.ThreadForId = _ =>
        {
            if (!desktop && Flag("notification") && resumed && !notified)
            {
                notified = true; var settings = Row.GetProperty("policy").EnumerateObject().ToDictionary(pair => pair.Name, pair => (object?)pair.Value.Clone(), StringComparer.Ordinal);
                settings["model"] = "model-b"; settings["effort"] = "high"; settings["serviceTier"] = "priority"; settings["collaborationMode"] = Row.GetProperty("resume").GetProperty("collaborationMode").Clone();
                Native.Stream.Feed(Encoding.UTF8.GetString(NativeJson.Serialize(new { method = "thread/settings/updated", @params = new { threadId = "chat", threadSettings = settings } })));
            }
            if (!sent || !Flag("otherTitle")) return Native.Thread;
            var thread = Node(Native.Thread)!.AsObject(); thread["name"] = "Changed elsewhere"; return Element(thread);
        };
        Native.ExtraSend = (stream, request) =>
        {
            var method = request.GetProperty("method").GetString()!;
            if (method == "model/list") { stream.Reply(request, Row.GetProperty("models")); return; }
            if (method == "plugin/installed") { if (Flag("pluginOutage")) stream.Error(request, -32000, "Synthetic plugin outage"); else stream.Reply(request, Row.GetProperty("plugins")); return; }
            if (method == "configRequirements/read") { if (Flag("requirementsOutage")) stream.Error(request, -32000, "Synthetic requirement outage"); else stream.Reply(request, new { requirements = (object?)null }); return; }
            if (method == "thread/turns/list") { stream.Reply(request, new { data = new[] { new { id = "turn", status = Label("latestStatus") ?? (Flag("active") ? "inProgress" : "completed") } } }); return; }
            if (method == "thread/items/list") { stream.Reply(request, new { data = new[] { new { turnId = "turn", item = new { id = "form", type = "agentMessage", questions = new[] { new { title = "Which?", options = new[] { "A", "B" } } } } } } }); return; }
            Assert.Contains(method, new[] { "thread/resume", "thread/settings/update", "turn/start", "turn/steer", "thread/name/set" });
            Writes.Add(new { method, @params = request.GetProperty("params").Clone() });
            if (method == "thread/resume") { resumed = true; stream.Reply(request, Row.GetProperty("resume")); return; }
            if (method == "thread/settings/update") { if (Flag("changeAccount")) Native.AccountId = "workspace-two"; stream.Reply(request, new { }); return; }
            if (method == "thread/name/set") { if (Flag("titleFailure")) stream.Error(request, -32000, "Synthetic naming failure"); else stream.Reply(request, new { }); return; }
            Started.Writer.TryWrite(request); if (HoldStart) return;
            if (Flag("lostAck")) { stream.Disconnect(); return; }
            if (Flag("rejected")) { stream.Error(request, -32000, "Synthetic command rejection"); return; }
            sent = true; stream.Reply(request, Flag("invalidAck") ? new { } : method == "turn/steer" ? new { turnId = "turn" } : (object)new { turn = new { id = "created-turn" } });
        };
    }
    public async Task<string> Start(CancellationToken ct)
    { var epoch = await Source.IdentityAsync(ct); Status.Rows = [new("chat", "Synthetic", 0, Flag("active") ? "running" : "idle", false, null)]; return epoch; }
    public CommandContext Authority(string epoch) => new(epoch, "synthetic-device", () => { Check(); return Task.CompletedTask; }, Check);
    private void Check() { if (!Authorized) throw new ApiFault(401, "device_revoked", "Synthetic revoked device"); }
    public async Task<DesktopOwnerObservation?> OwnerAsync(string id, NativeReadScope scope, JsonElement? metadata, CancellationToken ct)
    {
        var read = Interlocked.Increment(ref OwnerReads); Native.Context.Check(scope);
        if (HoldOwner) { OwnerEntered.Writer.TryWrite(id); await OwnerRelease.Task; }
        return new(id, Flag("ownerChanged") && read > 1 ? "replacement" : "owner", (JsonObject)OwnerSettings.DeepClone(), "plan", Flag("active") && !Flag("omitOwnerTurn") ? ActiveOwnerTurnId : null, 1, () => OwnerCurrent);
    }
    public Task<DesktopPendingObservation> PendingAsync(string id, CancellationToken ct) => throw new InvalidOperationException("Message sending does not consent to pending requests.");
    public Task UpdateModelAsync(DesktopOwnerObservation owner, string model, string? effort, string expectedModel, string? expectedEffort, Action verify, CancellationToken ct)
    {
        verify(); Assert.True(owner.IsCurrent); Writes.Add(new JsonObject { ["method"] = "model", ["owner"] = owner.Owner, ["threadId"] = owner.ThreadId, ["settings"] = new JsonObject { ["model"] = model, ["effort"] = effort }, ["expected"] = new JsonObject { ["model"] = expectedModel, ["effort"] = expectedEffort } });
        if (!Flag("readbackConflict")) { OwnerSettings["model"] = model; OwnerSettings["reasoningEffort"] = effort; }
        if (Flag("changeAccount")) Native.AccountId = "workspace-two"; return Task.CompletedTask;
    }
    public Task UpdateComposerAsync(DesktopOwnerObservation owner, JsonObject settings, string expectedModel, string? expectedEffort, Action verify, CancellationToken ct)
    {
        verify(); Assert.True(owner.IsCurrent);
        Writes.Add(new JsonObject { ["method"] = "composer", ["settings"] = settings.DeepClone() });
        OwnerSettings["model"] = settings["model"]?.DeepClone(); OwnerSettings["reasoningEffort"] = settings["effort"]?.DeepClone();
        if (settings.TryGetPropertyValue("serviceTier", out var tier)) OwnerSettings["serviceTier"] = tier?.DeepClone();
        return Task.CompletedTask;
    }
    public Task StartMessageAsync(DesktopOwnerObservation owner, JsonObject parameters, Action verify, CancellationToken ct)
    {
        BeforeStart?.Invoke(); verify(); if (!owner.IsCurrent) throw ApiFault.SourceChanged();
        Writes.Add(new JsonObject { ["owner"] = owner.Owner, ["method"] = "thread-follower-start-turn", ["params"] = parameters.DeepClone() });
        if (Flag("lostAck")) throw new ApiFault(504, "command_outcome_unknown", "Synthetic missing acknowledgement");
        if (Flag("rejected")) throw new ApiFault(422, "command_rejected", "Synthetic rejection"); return Task.CompletedTask;
    }
    public ValueTask DisposeAsync() => Source.DisposeAsync();
}

public sealed class NativeMessageTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
    private static void Same(JsonElement expected, object actual)
    { using var document = JsonDocument.Parse(NativeJson.Serialize(actual)); Assert.Equal(LegacyJson.Stringify(expected), LegacyJson.Stringify(document.RootElement)); }
    internal static async Task<JsonElement> Case(string route, string name, CancellationToken ct)
    {
        using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "native-message-cases.json"), ct));
        return fixtures.RootElement.EnumerateArray().Single(row => row.GetProperty("route").GetString() == route && row.GetProperty("config").GetProperty("name").GetString() == name).Clone();
    }
    [Fact(Timeout = 60000)]
    public async Task NativeDesktopAndSessionMessagesMatchActualLegacyRichInputsSettingsAndOutcomes()
    {
        var ct = TestContext.Current.CancellationToken; using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "native-message-cases.json"), ct));
        Assert.Equal(61, fixtures.RootElement.GetArrayLength());
        foreach (var row in fixtures.RootElement.EnumerateArray())
        {
            await using var peer = new NativeMessagePeer(row); var epoch = await peer.Start(ct);
            if (row.TryGetProperty("error", out var expected))
            {
                var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Messages.SendAsync("chat", peer.Input, peer.Attachments, peer.Authority(epoch), peer.Flag("idleOnly"), ct));
                Assert.Equal(expected.GetProperty("code").GetString(), error.Code); Assert.Equal(expected.GetProperty("status").GetInt32(), error.Status); Assert.Equal(expected.GetProperty("retryable").GetBoolean(), error.Retryable);
            }
            else
            {
                var action = await peer.Messages.SendAsync("chat", peer.Input, peer.Attachments, peer.Authority(epoch), peer.Flag("idleOnly"), ct);
                Assert.Equal(row.GetProperty("action").GetString(), action == CommandAction.Send ? "send" : "steer"); Assert.Equal(1, peer.Invalidations);
            }
            Same(row.GetProperty("writes"), peer.Writes);
        }
    }

    [Theory(Timeout = 30000)]
    [InlineData("active", CommandAction.Steer, "turn/steer")]
    [InlineData("idle", CommandAction.Send, "turn/start")]
    public async Task SharedSessionSendInheritsCurrentSettingsWhenDesktopChangesThemDuringFinalRead(string name, CommandAction expected, string method)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeMessagePeer(await Case("session", name, ct), preferLoadedSession: true);
        var epoch = await peer.Start(ct);
        var send = peer.Native.ExtraSend!;
        var metadata = peer.Native.ThreadForId!;
        var resumed = false;
        var readsAfterResume = 0;
        peer.Native.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() == "thread/resume") resumed = true;
            send(stream, request);
        };
        peer.Native.ThreadForId = id =>
        {
            if (resumed && ++readsAfterResume == 2)
                peer.Native.Stream.Feed(JsonSerializer.Serialize(new
                {
                    method = "thread/settings/updated", @params = new { threadId = "chat", threadSettings = new { model = "model-b", effort = "high", serviceTier = "priority" } }
                }));
            return metadata(id);
        };

        Assert.Equal(expected, await peer.Messages.SendAsync("chat", peer.Input, [], peer.Authority(epoch), false, ct));
        Assert.True(readsAfterResume >= 2);
        var writes = peer.Writes.Select(NativeMessagePeer.Element).ToArray();
        Assert.DoesNotContain(writes, write => write.GetProperty("method").GetString() == "thread/settings/update");
        var dispatched = Assert.Single(writes, write => write.GetProperty("method").GetString() == method).GetProperty("params");
        Assert.Equal("chat", dispatched.GetProperty("threadId").GetString());
        Assert.Equal(peer.Input.OperationId, dispatched.GetProperty("clientUserMessageId").GetString());
        var part = Assert.Single(dispatched.GetProperty("input").EnumerateArray());
        Assert.Equal("text", part.GetProperty("type").GetString());
        Assert.Equal(peer.Input.Text, part.GetProperty("text").GetString());
        if (expected == CommandAction.Steer) Assert.Equal("turn", dispatched.GetProperty("expectedTurnId").GetString());
        Assert.Equal(expected == CommandAction.Steer ? 4 : 3, dispatched.EnumerateObject().Count());
        var current = await peer.Messages.ComposerAsync("chat", epoch, ct);
        Assert.Equal("model-b", current.SelectedModel);
        Assert.Equal("high", current.SelectedEffort);
    }

    [Theory]
    [InlineData("desktop", "changed-model", true)]
    [InlineData("session", "changed-model", true)]
    [InlineData("session", "active-changed-model", true)]
    [InlineData("desktop", "changed-model", false)]
    [InlineData("session", "changed-model", false)]
    [InlineData("session", "active-changed-model", false)]
    public async Task ModelChangeKeepsCompatibleSpeedOrAppliesNearestAdvertisedFallback(string route, string name, bool supportsUltra)
    {
        var ct = TestContext.Current.CancellationToken;
        var row = LegacyJson.Own(await Case(route, name, ct))!.AsObject();
        row["resume"]!["serviceTier"] = "ultrafast";
        var tiers = new JsonArray(new JsonObject { ["id"] = "priority" });
        if (supportsUltra) tiers.Add(new JsonObject { ["id"] = "ultrafast" });
        row["models"]!["data"]![1]!["serviceTiers"] = tiers;
        await using var peer = new NativeMessagePeer(NativeMessagePeer.Element(row));
        peer.OwnerSettings["serviceTier"] = "ultrafast";
        var epoch = await peer.Start(ct);
        await peer.Messages.SendAsync("chat", peer.Input, [], peer.Authority(epoch), false, ct);

        var writes = peer.Writes.Select(NativeMessagePeer.Element).ToArray();
        var method = route == "desktop" ? supportsUltra ? "model" : "composer" : name.StartsWith("active", StringComparison.Ordinal) ? "thread/settings/update" : "turn/start";
        var settings = Assert.Single(writes, write => write.GetProperty("method").GetString() == method).GetProperty(route == "desktop" ? "settings" : "params");
        Assert.Equal("model-b", settings.GetProperty("model").GetString());
        Assert.Equal("high", settings.GetProperty("effort").GetString());
        Assert.Equal(!supportsUltra, settings.TryGetProperty("serviceTier", out var speed));
        if (!supportsUltra) Assert.Equal("priority", speed.GetString());
    }
    [Fact]
    public async Task NativeMessagePreparationRechecksDeviceAndOwnerBeforeTheFinalCommand()
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var revoke in new[] { true, false })
        {
            await using var peer = new NativeMessagePeer(await Case("desktop", "idle", ct)); var epoch = await peer.Start(ct);
            peer.BeforeStart = () => { if (revoke) peer.Authorized = false; else peer.OwnerCurrent = false; };
            var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Messages.SendAsync("chat", peer.Input, [], peer.Authority(epoch), false, ct));
            Assert.Equal(revoke ? "device_revoked" : "source_changed", error.Code); Assert.Empty(peer.Writes);
        }
    }
    [Fact]
    public async Task NativeMessagesBoundPreparationBeforeRpcAndSourceShutdownDrainsUncooperativeOwners()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new NativeMessagePeer(await Case("desktop", "idle", ct)) { HoldOwner = true }; var epoch = await peer.Start(ct);
        var sending = Enumerable.Range(0, 16).Select(_ => peer.Messages.SendAsync("chat", peer.Input, [], peer.Authority(epoch), false, ct)).ToArray();
        for (var index = 0; index < 16; index++) await peer.OwnerEntered.Reader.ReadAsync(ct);
        var busy = await Assert.ThrowsAsync<ApiFault>(() => peer.Messages.SendAsync("chat", peer.Input, [], peer.Authority(epoch), false, ct)); Assert.Equal("source_busy", busy.Code);
        var closing = peer.Source.DisposeAsync().AsTask(); Assert.False(closing.IsCompleted);
        var closed = await Assert.ThrowsAsync<ApiFault>(() => peer.Messages.SendAsync("chat", peer.Input, [], peer.Authority(epoch), false, ct)); Assert.Equal("source_changed", closed.Code);
        peer.OwnerRelease.TrySetResult(); foreach (var send in sending) await Assert.ThrowsAnyAsync<Exception>(() => send); await closing; await peer.Source.DisposeAsync(); Assert.Empty(peer.Writes);
    }
}
