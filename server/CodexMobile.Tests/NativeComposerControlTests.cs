using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Composer;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.Observation;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class ComposerControlPeer : INativeMessageOwner, IAsyncDisposable
{
    public NativeSourcePeer Native { get; } = new(_ => new CatalogObservations());
    public NativeMessages Messages { get; }
    public NativeCodexSource Source { get; }
    public JsonElement Row { get; }
    public JsonObject Settings { get; }
    public List<object> Writes { get; } = [];
    public bool HoldOwner, HoldWrite, OwnerCurrent = true, Authorized = true;
    public TaskCompletionSource OwnerRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Channel<string> OwnerEntered { get; } = Channel.CreateUnbounded<string>();
    public Channel<JsonElement> Written { get; } = Channel.CreateUnbounded<JsonElement>();
    private JsonElement resume;
    public bool Flag(string name) => Row.GetProperty("config").TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    public ComposerControlPeer(JsonElement row, bool preferLoadedSession = false)
    {
        Row = row.Clone(); Settings = NativeMessagePeer.Node(row.GetProperty("settings"))!.AsObject(); resume = row.GetProperty("resume").Clone(); Native.Thread = row.GetProperty("metadata").Clone();
        Messages = new(Native.Context, Native.Observations, new NativeComposerCatalog(Native.Context, Native.Clock), new NativeSessionConnection(Native.Context, Native.Rpc, Native.Observations, sharedDesktop: preferLoadedSession), row.GetProperty("route").GetString() == "desktop" ? this : null, preferLoadedSession: preferLoadedSession);
        Source = new(Native.Context, Native.Observations, Native.Clock, messages: Messages);
        Native.ExtraSend = (stream, request) =>
        {
            var method = request.GetProperty("method").GetString()!;
            switch (method)
            {
                case "model/list": stream.Reply(request, Row.GetProperty("models")); return;
                case "plugin/installed": if (Flag("pluginOutage")) stream.Error(request, -32000, "Synthetic outage"); else stream.Reply(request, Row.GetProperty("plugins")); return;
                case "configRequirements/read": if (Flag("requirementsOutage")) stream.Error(request, -32000, "Synthetic outage"); else stream.Reply(request, new { requirements = (object?)null }); return;
                case "thread/turns/list": stream.Reply(request, new { data = new[] { new { id = "turn", status = Flag("active") ? "inProgress" : "completed" } } }); return;
                case "thread/resume": Writes.Add(new { method, @params = request.GetProperty("params").Clone() }); if (HoldWrite) Written.Writer.TryWrite(request); else stream.Reply(request, resume); return;
                case "thread/settings/update":
                    Writes.Add(new { method, @params = request.GetProperty("params").Clone() });
                    if (HoldWrite) { Written.Writer.TryWrite(request); return; }
                    if (Flag("lostAck")) { stream.Disconnect(); return; }
                    if (Flag("rejected")) { stream.Error(request, -32000, "Synthetic conflict"); return; }
                    if (!Flag("noReadback")) UpdateResume(request.GetProperty("params")); stream.Reply(request, new { }); return;
                default: throw new InvalidOperationException("Unexpected composer native request: " + method);
            }
        };
    }
    private void UpdateResume(JsonElement update)
    {
        // Keep the native mode's lone-UTF16 property names without the JsonNode
        // property-name decoder used by ordinary test fixture objects.
        var data = resume.EnumerateObject().ToDictionary(pair => pair.Name, pair => (object?)pair.Value.Clone(), StringComparer.Ordinal);
        foreach (var pair in update.EnumerateObject())
            if (pair.Name is "model" or "effort" or "serviceTier") data[pair.Name == "effort" ? "reasoningEffort" : pair.Name] = Flag("defaultReadback") && pair.Name == "serviceTier" && pair.Value.ValueKind == JsonValueKind.Null ? "default" : pair.Value.Clone();
        resume = NativeMessagePeer.Element(data);
    }
    public async Task<string> Start(CancellationToken ct) => await Source.IdentityAsync(ct);
    public CommandContext Authority(string epoch) => new(epoch, "synthetic-device", () => { Check(); return Task.CompletedTask; }, Check);
    private void Check() { if (!Authorized) throw new ApiFault(401, "device_revoked", "Synthetic revocation"); }
    public async Task<DesktopOwnerObservation?> OwnerAsync(string id, NativeReadScope scope, JsonElement? metadata, CancellationToken ct)
    {
        Native.Context.Check(scope);
        if (HoldOwner) { OwnerEntered.Writer.TryWrite(id); await OwnerRelease.Task; }
        return new(id, Flag("wrongOwner") && Writes.Count != 0 ? "other" : "owner", (JsonObject)Settings.DeepClone(), "plan", Flag("active") ? "turn" : null, 1, () => OwnerCurrent);
    }
    public Task<DesktopPendingObservation> PendingAsync(string id, CancellationToken ct) => throw new InvalidOperationException("Options never read pending consent.");
    public Task UpdateModelAsync(DesktopOwnerObservation owner, string model, string? effort, string expectedModel, string? expectedEffort, Action verify, CancellationToken ct) => throw new InvalidOperationException("Speed uses the explicit partial composer update.");
    public Task StartMessageAsync(DesktopOwnerObservation owner, JsonObject parameters, Action verify, CancellationToken ct) => throw new InvalidOperationException("Composer controls never send chat input.");
    public async Task UpdateComposerAsync(DesktopOwnerObservation owner, JsonObject settings, string expectedModel, string? expectedEffort, Action verify, CancellationToken ct)
    {
        verify(); Assert.True(owner.IsCurrent); var write = new { method = "composer", owner = owner.Owner, threadId = owner.ThreadId, settings, expected = new { model = expectedModel, effort = expectedEffort } }; Writes.Add(write);
        if (HoldWrite) { Written.Writer.TryWrite(NativeMessagePeer.Element(write)); await OwnerRelease.Task; }
        if (Flag("lostAck")) throw new ApiFault(504, "command_outcome_unknown", "Synthetic missing acknowledgement");
        if (Flag("rejected")) throw new ApiFault(409, "composer_settings_conflict", "Synthetic conflict");
        if (!Flag("noReadback")) { Settings["model"] = settings["model"]?.DeepClone(); Settings["reasoningEffort"] = settings["effort"]?.DeepClone(); Settings["serviceTier"] = Flag("defaultReadback") && settings["serviceTier"] is null ? JsonValue.Create("default") : settings["serviceTier"]?.DeepClone(); }
    }
    public void ReplyResume(JsonElement request) => Native.Stream.Reply(request, resume);
    public ValueTask DisposeAsync() => Source.DisposeAsync();
}

public sealed class NativeComposerControlTests
{
    private static ComposerControlPeer SessionWithSettings(string? omit = null, string? tier = null, string route = "session")
    {
        var metadata = new { id = "chat", model = "model", status = new { type = "idle" } };
        var resume = new JsonObject
        {
            ["thread"] = JsonSerializer.SerializeToNode(metadata), ["model"] = metadata.model,
            ["reasoningEffort"] = null, ["serviceTier"] = tier
        };
        if (omit is not null) resume.Remove(omit);
        return new(NativeMessagePeer.Element(new
        {
            route, metadata, resume, config = new { }, settings = new { },
            plugins = new { marketplaces = Array.Empty<object>() },
            models = new { data = new[] { new { metadata.model, serviceTiers = new[] { new { id = "priority" } } } } }
        }));
    }

    [Theory(Timeout = 30000)]
    [InlineData(true, "notLoaded")]
    [InlineData(true, "idle")]
    [InlineData(false, "notLoaded")]
    public async Task SharedComposerReadUsesFreshSettingsAfterSessionCloses(bool notifyClose, string runtime)
    {
        var ct = TestContext.Current.CancellationToken;
        var original = new { id = "chat", model = "sol", reasoningEffort = "xhigh", status = new { type = "idle" } };
        var latest = new { id = "chat", model = "astra", reasoningEffort = "ultra", status = new { type = runtime } };
        var models = new { data = new[]
        {
            new { model = original.model, supportedReasoningEfforts = new[] { new { reasoningEffort = original.reasoningEffort } }, defaultReasoningEffort = original.reasoningEffort },
            new { model = latest.model, supportedReasoningEfforts = new[] { new { reasoningEffort = latest.reasoningEffort } }, defaultReasoningEffort = latest.reasoningEffort }
        } };
        await using var peer = new ComposerControlPeer(NativeMessagePeer.Element(new
        {
            route = "session", metadata = original,
            resume = new { thread = original, original.model, original.reasoningEffort, serviceTier = "priority" },
            config = new { }, settings = new { }, plugins = new { marketplaces = Array.Empty<object>() }, models
        }), preferLoadedSession: true);
        var epoch = await peer.Start(ct);
        await peer.Messages.ConnectSessionAsync("chat", peer.Authority(epoch), ct);
        var connected = await peer.Messages.ComposerAsync("chat", epoch, ct);
        Assert.Equal(original.model, connected.SelectedModel);
        Assert.Equal(original.reasoningEffort, connected.SelectedEffort);
        Assert.Equal(new ComposerSpeed(true, "priority"), connected.Speed);

        if (notifyClose)
            peer.Native.Stream.Feed(JsonSerializer.Serialize(new { method = "thread/closed", @params = new { threadId = "chat" } }));
        peer.Native.Thread = NativeMessagePeer.Element(latest);
        var refreshed = await peer.Messages.ComposerAsync("chat", epoch, ct);
        Assert.Equal(latest.model, refreshed.SelectedModel);
        Assert.Equal(latest.reasoningEffort, refreshed.SelectedEffort);
        Assert.Equal(new ComposerSpeed(false, null), refreshed.Speed);
        Assert.Equal("thread/resume", NativeMessagePeer.Element(Assert.Single(peer.Writes)).GetProperty("method").GetString());
    }

    private static JsonElement SharedThread(string model, string? reasoningEffort, long? updatedAt, string runtime = "idle") =>
        NativeMessagePeer.Element(new { id = "chat", model, reasoningEffort, updatedAt, status = new { type = runtime } });

    private static ComposerControlPeer SharedComposer()
    {
        var metadata = SharedThread("sol", "xhigh", 10);
        return new ComposerControlPeer(NativeMessagePeer.Element(new
        {
            route = "session", metadata, config = new { }, settings = new { },
            resume = new { thread = metadata, model = "sol", reasoningEffort = "xhigh", serviceTier = "priority" },
            plugins = new { marketplaces = Array.Empty<object>() },
            models = new { data = new[]
            {
                new { model = "sol", supportedReasoningEfforts = new[] { new { reasoningEffort = "xhigh" } }, defaultReasoningEffort = "xhigh" },
                new { model = "astra", supportedReasoningEfforts = new[] { new { reasoningEffort = "ultra" }, new { reasoningEffort = "high" } }, defaultReasoningEffort = "ultra" }
            } }
        }), preferLoadedSession: true);
    }

    private static void SelectOnDesktop(ComposerControlPeer peer) =>
        peer.Native.Stream.Feed(JsonSerializer.Serialize(new
        {
            method = "thread/settings/updated", @params = new
            {
                threadId = "chat", threadSettings = new { model = "astra", effort = "ultra", serviceTier = "ultrafast" }
            }
        }));

    [Fact(Timeout = 30000)]
    public async Task SharedComposerAcceptsANewerCompletePairAfterMissingAnUpdate()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = SharedComposer();
        var epoch = await peer.Start(ct);
        await peer.Messages.ConnectSessionAsync("chat", peer.Authority(epoch), ct);
        async Task<ComposerOptions> Read() => await peer.Messages.ComposerAsync("chat", epoch, ct);
        foreach (var unconfirmed in new[]
        {
            SharedThread("astra", "ultra", null), SharedThread("astra", "ultra", 10),
            SharedThread("astra", null, 11), SharedThread("astra", " ", 11)
        })
        {
            peer.Native.Thread = unconfirmed;
            var original = await Read();
            Assert.Equal("sol", original.SelectedModel);
            Assert.Equal("xhigh", original.SelectedEffort);
            Assert.Equal(new ComposerSpeed(true, "priority"), original.Speed);
        }

        peer.Native.Thread = SharedThread("astra", "ultra", 11);
        var current = await Read();
        Assert.Equal("astra", current.SelectedModel);
        Assert.Equal("ultra", current.SelectedEffort);
        Assert.False(current.Speed.Known);
        peer.Native.Thread = SharedThread("sol", "xhigh", 10);
        Assert.Equal("astra", (await Read()).SelectedModel);
        peer.Native.Thread = SharedThread("astra", "high", 12);
        Assert.Equal("high", (await Read()).SelectedEffort);
        Assert.Single(peer.Writes);
    }

    [Fact(Timeout = 30000)]
    public async Task SharedComposerFollowsDesktopBeforeResumeAndPreservesAnUnmatchedNextTurn()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = SharedComposer();
        var epoch = await peer.Start(ct);
        Assert.Equal("sol", (await peer.Messages.ComposerAsync("chat", epoch, ct)).SelectedModel);
        SelectOnDesktop(peer);
        peer.Native.Thread = SharedThread("sol", "xhigh", 11);
        var selected = await peer.Messages.ComposerAsync("chat", epoch, ct);
        Assert.Equal("astra", selected.SelectedModel);
        Assert.Equal("ultra", selected.SelectedEffort);
        Assert.Equal(new ComposerSpeed(true, "ultrafast"), selected.Speed);
        peer.Native.Thread = SharedThread("astra", "ultra", 9);
        await peer.Messages.ComposerAsync("chat", epoch, ct);
        peer.Native.Thread = SharedThread("sol", "xhigh", 11);
        Assert.Equal("astra", (await peer.Messages.ComposerAsync("chat", epoch, ct)).SelectedModel);
        peer.Native.Thread = SharedThread("astra", "ultra", 12);
        Assert.Equal("ultra", (await peer.Messages.ComposerAsync("chat", epoch, ct)).SelectedEffort);
        peer.Native.Thread = SharedThread("sol", "xhigh", 13);
        var later = await peer.Messages.ComposerAsync("chat", epoch, ct);
        Assert.Equal("sol", later.SelectedModel);
        Assert.Equal("xhigh", later.SelectedEffort);
        Assert.False(later.Speed.Known);
        Assert.Empty(peer.Writes);
    }

    [Theory(Timeout = 30000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedComposerKeepsNotificationsArrivingDuringAnOlderOwnerRead(bool resume)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = SharedComposer();
        var epoch = await peer.Start(ct);
        if (resume)
        {
            peer.HoldWrite = true;
            var opening = peer.Messages.ConnectSessionAsync("chat", peer.Authority(epoch), ct);
            var request = await peer.Written.Reader.ReadAsync(ct);
            SelectOnDesktop(peer);
            peer.ReplyResume(request);
            await opening;
            Assert.Single(peer.Writes);
        }
        else
        {
            peer.Native.HoldThreads = true;
            var reading = peer.Messages.ComposerAsync("chat", epoch, ct);
            var request = await peer.Native.HeldThreads.Reader.ReadAsync(ct);
            SelectOnDesktop(peer);
            peer.Native.HoldThreads = false;
            peer.Native.Stream.Reply(request, new { thread = SharedThread("sol", "xhigh", 11, "notLoaded") });
            Assert.Equal("astra", (await reading).SelectedModel);
            Assert.Empty(peer.Writes);
        }
        var current = await peer.Messages.ComposerAsync("chat", epoch, ct);
        Assert.Equal("astra", current.SelectedModel);
        Assert.Equal("ultra", current.SelectedEffort);
        Assert.Equal(new ComposerSpeed(true, "ultrafast"), current.Speed);
    }

    [Fact(Timeout = 30000)]
    public async Task SharedComposerRejectsDelayedMetadataAndSettingsAcrossAnAccountSwitch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = SharedComposer();
        var epoch = await peer.Start(ct);
        await peer.Messages.ComposerAsync("chat", epoch, ct);
        SelectOnDesktop(peer);
        peer.Native.HoldThreads = true;
        var old = peer.Messages.ComposerAsync("chat", epoch, ct);
        var request = await peer.Native.HeldThreads.Reader.ReadAsync(ct);
        peer.Native.AccountId = "workspace-two";
        var next = await peer.Start(ct);
        Assert.NotEqual(epoch, next);
        SelectOnDesktop(peer);
        peer.Native.HoldThreads = false;
        peer.Native.Stream.Reply(request, new { thread = SharedThread("astra", "ultra", 12) });
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => old)).Code);
        var current = await peer.Messages.ComposerAsync("chat", next, ct);
        Assert.Equal("sol", current.SelectedModel);
        Assert.Equal("xhigh", current.SelectedEffort);
        Assert.False(current.Speed.Known);
        Assert.Empty(peer.Writes);
    }

    [Fact(Timeout = 30000)]
    public async Task DesktopSpeedRequiresAnObservedEffortEvenWhenTheExpectedValueIsNull()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = SessionWithSettings(route: "desktop");
        peer.Settings["model"] = "model";
        peer.Settings["resumeState"] = "resumed";
        peer.Settings["serviceTier"] = null;
        var epoch = await peer.Start(ct);
        var enable = new ComposerSpeedChange(Guid.NewGuid().ToString(), "model", null, "priority", new("model", null, null));
        var refused = await Assert.ThrowsAsync<ApiFault>(() => peer.Messages.ChangeSpeedAsync("chat", enable, peer.Authority(epoch), ct));
        Assert.Equal("composer_settings_unavailable", refused.Code);
        Assert.Empty(peer.Writes);
    }

    [Fact(Timeout = 30000)]
    public async Task SessionComposerDistinguishesMissingSpeedFromExplicitNormalAcrossNotifications()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = SessionWithSettings(omit: "serviceTier");
        var epoch = await peer.Start(ct);
        await peer.Messages.ConnectSessionAsync("chat", peer.Authority(epoch), ct);
        async Task<ComposerSpeed> Speed() => (await peer.Messages.ComposerAsync("chat", epoch, ct)).Speed;
        void Notify(object threadSettings) => peer.Native.Stream.Feed(JsonSerializer.Serialize(new
        {
            method = "thread/settings/updated", @params = new { threadId = "chat", threadSettings }
        }));
        Assert.Equal(new ComposerSpeed(false, null), await Speed());
        Notify(new { model = "model", effort = "ultra", serviceTier = (string?)null });
        Assert.Equal(new ComposerSpeed(true, null), await Speed());
        Notify(new { model = "model", effort = "ultra", serviceTier = "priority" });
        Assert.Equal(new ComposerSpeed(true, "priority"), await Speed());
        Notify(new { model = "model", effort = "ultra", serviceTier = "default" });
        Assert.Equal(new ComposerSpeed(true, null), await Speed());
        Notify(new { model = "model", effort = "ultra", serviceTier = false });
        Assert.Equal(new ComposerSpeed(false, null), await Speed());
        Notify(new { model = "model", effort = "ultra" });
        var refreshed = await peer.Messages.ComposerAsync("chat", epoch, ct);
        Assert.Equal("ultra", refreshed.SelectedEffort);
        Assert.Equal(new ComposerSpeed(false, null), refreshed.Speed);
        Assert.Single(peer.Writes);
    }

    [Theory(Timeout = 30000)]
    [InlineData("serviceTier")]
    [InlineData("reasoningEffort")]
    public async Task SessionSpeedRequiresObservedFieldsBeforeWritingAndAfterAcknowledgement(string field)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var missing = SessionWithSettings(omit: field);
        var epoch = await missing.Start(ct);
        var enable = new ComposerSpeedChange(Guid.NewGuid().ToString(), "model", null, "priority", new("model", null, null));
        var refused = await Assert.ThrowsAsync<ApiFault>(() => missing.Messages.ChangeSpeedAsync("chat", enable, missing.Authority(epoch), ct));
        Assert.Equal(409, refused.Status);
        Assert.DoesNotContain(missing.Native.Requests, request => request.GetProperty("method").GetString() == "thread/settings/update");

        await using var connected = SessionWithSettings(tier: "priority");
        var current = await connected.Start(ct);
        var send = connected.Native.ExtraSend!;
        var resumes = 0;
        connected.Native.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() == "thread/resume" && ++resumes == 2)
                stream.Reply(request, missing.Row.GetProperty("resume"));
            else send(stream, request);
        };
        var clear = new ComposerSpeedChange(Guid.NewGuid().ToString(), "model", null, null, new("model", null, "priority"));
        var unknown = await Assert.ThrowsAsync<ApiFault>(() => connected.Messages.ChangeSpeedAsync("chat", clear, connected.Authority(current), ct));
        Assert.Equal("command_outcome_unknown", unknown.Code);
        var write = Assert.Single(connected.Native.Requests, request => request.GetProperty("method").GetString() == "thread/settings/update").GetProperty("params");
        Assert.Equal(JsonValueKind.Null, write.GetProperty("serviceTier").ValueKind);
        Assert.False(write.TryGetProperty("effort", out _));
    }

    [Fact(Timeout = 30000)]
    public async Task SessionSpeedRechecksHostDispatchAuthorityAtTheActualQueuedSettingsWriter()
    {
        var ct = TestContext.Current.CancellationToken; var row = await Case("session", "speed", "fast", ct); var transport = new MessageWriterGate(); var clock = new AccountClock(); var rpc = new NativeRpc(transport, clock); var observations = new SessionThreadObservations(rpc);
        await using var context = new NativeSourceContext(rpc, observations); await using var sessions = new NativeSessionConnection(context, rpc, observations); await using var messages = new NativeMessages(context, observations, new NativeComposerCatalog(context, clock), sessions); var runtime = new CommandRuntime();
        transport.Inner.OnSend = request =>
        {
            switch (request.GetProperty("method").GetString())
            {
                case "initialize": case "initialized": break;
                case "account/read": transport.Inner.Reply(request, new { account = new { type = "chatgpt", id = "synthetic-user" }, workspaceRouting = new { chatgptAccountId = "workspace-one" } }); break;
                case "thread/read": transport.Inner.Reply(request, new { thread = row.GetProperty("metadata") }); break;
                case "thread/resume": transport.Inner.Reply(request, row.GetProperty("resume")); break;
                case "model/list": transport.Inner.Reply(request, row.GetProperty("models")); break;
                case "plugin/installed": transport.Inner.Reply(request, row.GetProperty("plugins")); break;
                case "thread/turns/list": transport.Inner.Reply(request, new { data = Array.Empty<object>() }); break;
                case "thread/settings/update": transport.Inner.Reply(request, new { }); break;
                default: throw new InvalidOperationException("Unexpected session speed operation.");
            }
        };
        var epoch = await context.IdentityAsync(ct); var admissions = 0; Task? blocker = null;
        var blockerPublished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Admit() { if (++admissions != 2) return; transport.Block = true; blocker = rpc.ReadAsync("thread/read", new { threadId = "blocker" }, ct); blockerPublished.TrySetResult(); await transport.Entered.Task.WaitAsync(ct); }
        var authority = new CommandContext(epoch, "synthetic", Admit, () => { }, runtime.RequireOpen); var changing = messages.ChangeSpeedAsync("chat", row.GetProperty("input").Deserialize<ComposerSpeedChange>(ApiJson.Wire)!, authority, ct);
        try
        {
            await transport.Entered.Task.WaitAsync(ct); await blockerPublished.Task.WaitAsync(ct); Assert.False(changing.IsCompleted); runtime.Close(); transport.Release.TrySetResult(); await blocker!;
            var failure = await Assert.ThrowsAsync<ApiFault>(() => changing); Assert.Equal("server_closing", failure.Code); Assert.DoesNotContain("thread/settings/update", transport.Inner.Methods); Assert.Single(transport.Inner.Methods, method => method == "thread/resume"); Assert.False(transport.Inner.Closed);
        }
        finally { transport.Release.TrySetResult(); if (blocker is not null) await blocker; }
    }
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
    internal static void Same(JsonElement expected, object actual)
    { using var document = JsonDocument.Parse(NativeJson.Serialize(actual), new JsonDocumentOptions { MaxDepth = 128 }); Assert.Equal(LegacyJson.Stringify(expected), LegacyJson.Stringify(document.RootElement)); }
    internal static async Task<JsonElement> Case(string route, string operation, string name, CancellationToken ct)
    { using var rows = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "composer-control-cases.json"), ct)); return rows.RootElement.EnumerateArray().Single(row => row.GetProperty("route").GetString() == route && row.GetProperty("operation").GetString() == operation && row.GetProperty("config").GetProperty("name").GetString() == name).Clone(); }
    [Fact(Timeout = 60000)]
    public async Task ComposerOptionsSpeedAndExplicitConnectionMatchActualLegacyAdaptersWithoutReadingPrivateModes()
    {
        var ct = TestContext.Current.CancellationToken; using var rows = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "composer-control-cases.json"), ct)); Assert.Equal(70, rows.RootElement.GetArrayLength());
        foreach (var row in rows.RootElement.EnumerateArray())
        {
            await using var peer = new ComposerControlPeer(row); var epoch = await peer.Start(ct); var operation = row.GetProperty("operation").GetString();
            async Task Execute()
            {
                if (peer.Flag("connectFirst") && row.GetProperty("route").GetString() == "session") await peer.Messages.ConnectSessionAsync("chat", peer.Authority(epoch), ct);
                if (operation == "options")
                {
                    var options = await peer.Messages.ComposerAsync("chat", epoch, ct);
                    var expectedOptions = LegacyJson.Own(row.GetProperty("expected"))!.AsObject();
                    expectedOptions.Remove("maxAttachmentBytes");
                    Same(JsonSerializer.SerializeToElement(expectedOptions, ApiJson.Wire), options);
                    Assert.DoesNotContain("PRIVATE_NOT_PROJECTED", Encoding.UTF8.GetString(NativeJson.Serialize(options)), StringComparison.Ordinal);
                }
                else if (operation == "speed") await peer.Messages.ChangeSpeedAsync("chat", row.GetProperty("input").Deserialize<ComposerSpeedChange>(ApiJson.Wire)!, peer.Authority(epoch), ct);
                else await peer.Messages.ConnectSessionAsync("chat", peer.Authority(epoch), ct);
            }
            if (row.TryGetProperty("error", out var expected))
            { var error = await Assert.ThrowsAsync<ApiFault>(Execute); Assert.Equal(expected.GetProperty("code").GetString(), error.Code); Assert.Equal(expected.GetProperty("status").GetInt32(), error.Status); }
            else await Execute();
            Same(row.GetProperty("writes"), peer.Writes);
            Assert.DoesNotContain(peer.Native.Requests, value => value.GetProperty("method").GetString() is "turn/start" or "turn/steer" or "thread/items/list");
        }
    }
    [Fact(Timeout = 30000)]
    public async Task ComposerOptionsHttpNeverResumesAndAdvertisesChunkUploadOnlyWhenComposed()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new ComposerControlPeer(await Case("session", "options", "idle", ct));
        await using var server = new ServerFixture { OverrideSource = peer.Source }; server.UseRealHttp(); var (phone, _) = await server.Phone(); using var client = phone;
        using var response = await client.GetAsync("/v1/threads/chat/composer?ignored=1", ct); response.EnsureSuccessStatusCode();
        var first = (await response.Content.ReadFromJsonAsync<ComposerOptions>(ApiJson.Wire, ct))!; Assert.False(first.Speed.Known); Assert.Null(first.FileUpload); Assert.True(first.CanSend); Assert.Empty(peer.Writes);
        using var connected = await client.PostAsJsonAsync("/v1/threads/chat/connect", new { extra = true }, ApiJson.Wire, ct); connected.EnsureSuccessStatusCode(); Assert.True((await connected.Content.ReadFromJsonAsync<ConnectedSession>(ApiJson.Wire, ct))!.Connected);
        var next = (await client.GetFromJsonAsync<ComposerOptions>("/v1/threads/chat/composer", ApiJson.Wire, ct))!; Assert.True(next.Speed.Known); Assert.Equal("plan", next.SelectedMode); Assert.Single(peer.Writes);
        var query = new ComposerQuery(peer.Source); var upload = await query.ReadAsync("chat", await peer.Start(ct), true, ct); Assert.Equal("chunks-v1", upload.FileUpload!.Protocol); Assert.Null(upload.FileUpload.MaxFileBytes); Assert.Equal(8, upload.FileUpload.MaxAttachments);
        using var tooLarge = new StringContent(JsonSerializer.Serialize(new { extra = new string('x', 8192) }), Encoding.UTF8, "application/json");
        using var denied = await client.PostAsync("/v1/threads/chat/connect", tooLarge, ct); Assert.Equal(HttpStatusCode.RequestEntityTooLarge, denied.StatusCode); Assert.Single(peer.Writes);
    }
    [Fact(Timeout = 30000)]
    public async Task ExplicitConnectCoalescesAbandonedCallersAndShutdownWaitsForItsOwnedNativeWrite()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new ComposerControlPeer(await Case("session", "connect", "idle", ct)) { HoldWrite = true }; var epoch = await peer.Start(ct);
        using var canceled = new CancellationTokenSource(); var first = peer.Messages.ConnectSessionAsync("chat", peer.Authority(epoch), canceled.Token); var request = await peer.Written.Reader.ReadAsync(ct);
        var second = peer.Messages.ConnectSessionAsync("chat", peer.Authority(epoch), ct); canceled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first); Assert.False(second.IsCompleted); Assert.Single(peer.Writes);
        peer.ReplyResume(request); await second; Assert.Single(peer.Writes);
        var third = peer.Messages.ConnectSessionAsync("chat", peer.Authority(epoch), ct); var another = await peer.Written.Reader.ReadAsync(ct); Assert.Equal(2, peer.Writes.Count);
        var closing = peer.Messages.DisposeAsync().AsTask(); Assert.False(closing.IsCompleted);
        var denied = await Assert.ThrowsAsync<ApiFault>(() => peer.Messages.ConnectSessionAsync("chat", peer.Authority(epoch), ct)); Assert.Equal("source_changed", denied.Code);
        peer.ReplyResume(another); await Assert.ThrowsAnyAsync<Exception>(() => third); await closing;
    }
    [Fact(Timeout = 30000)]
    public async Task ComposerReadCoalescingRechecksOwnerAndAccountAndClosesAdmissionBeforeDrain()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new ComposerControlPeer(await Case("desktop", "options", "idle", ct)) { HoldOwner = true }; var epoch = await peer.Start(ct);
        var first = peer.Messages.ComposerAsync("chat", epoch, ct); await peer.OwnerEntered.Reader.ReadAsync(ct); var second = peer.Messages.ComposerAsync("chat", epoch, ct);
        peer.Native.AccountId = "workspace-two"; peer.OwnerRelease.TrySetResult();
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => first)).Code); Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => second)).Code); Assert.Empty(peer.Writes);
        await peer.Messages.DisposeAsync(); Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => peer.Messages.ComposerAsync("chat", epoch, ct))).Code);
    }
    [Fact(Timeout = 30000)]
    public async Task SpeedReobservesCurrentTierAfterCatalogLoadingBeforeAdmittingAnyPartialUpdate()
    {
        var ct = TestContext.Current.CancellationToken; var row = await Case("desktop", "speed", "fast", ct); await using var peer = new ComposerControlPeer(row); var epoch = await peer.Start(ct);
        var previous = peer.Native.ExtraSend; var blocked = Channel.CreateUnbounded<JsonElement>();
        peer.Native.ExtraSend = (stream, request) => { if (request.GetProperty("method").GetString() == "model/list") blocked.Writer.TryWrite(request); else previous!(stream, request); };
        var changing = peer.Messages.ChangeSpeedAsync("chat", row.GetProperty("input").Deserialize<ComposerSpeedChange>(ApiJson.Wire)!, peer.Authority(epoch), ct); var reading = await blocked.Reader.ReadAsync(ct);
        peer.Settings["serviceTier"] = "flex"; peer.Native.Stream.Reply(reading, row.GetProperty("models"));
        var error = await Assert.ThrowsAsync<ApiFault>(() => changing); Assert.Equal("composer_settings_conflict", error.Code); Assert.Empty(peer.Writes);
    }
}
