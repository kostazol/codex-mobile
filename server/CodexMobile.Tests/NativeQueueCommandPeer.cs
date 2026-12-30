using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Queues;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Queues;

namespace CodexMobile.Tests;

internal sealed class QueueCheckpoints(IQueueClaimCheckpoints? inner = null) : IQueueClaimCheckpoints
{
    public List<object> Trace { get; } = [];
    public async Task ReserveAsync(JsonElement value) { if (inner is not null) await inner.ReserveAsync(value); Trace.Add(new { kind = "reserve", item = value.Clone() }); }
    public async Task ClaimedAsync(JsonElement? value = null)
    {
        if (inner is not null) await inner.ClaimedAsync(value);
        Trace.Add(value is { } item ? new { kind = "claimed", item = item.Clone() } : (object)new { kind = "claimed" });
    }
    public async Task ReplacingAsync(JsonElement value) { if (inner is not null) await inner.ReplacingAsync(value); Trace.Add(new { kind = "replacing", item = value.Clone() }); }
}

internal sealed class NativeQueueCommandPeer : INativeQueueOwner, INativeStopOwner, IDesktopPendingQueue, INativeQueueImages, INativeQueueInputPreparer, IAsyncDisposable
{
    public NativeSourcePeer Native { get; }
    public CatalogObservations Status { get; } = new();
    public NativeMessages Messages { get; }
    public NativeQueues Queues { get; }
    public JsonElement Row { get; }
    public JsonElement Config => Row.GetProperty("config");
    public JsonObject Settings { get; }
    public JsonArray NativeRows { get; private set; }
    public JsonArray PendingRows { get; private set; }
    public List<object> Writes { get; } = [];
    public List<JsonElement> ImagePreparations { get; } = [];
    public ObservedAttachments Retained { get; } = new();
    public Func<ResolvedUpload, CancellationToken, Task<JsonObject>>? ReadImage { get; set; }
    public Func<JsonArray, CancellationToken, Task>? BeforeSet { get; set; }
    public Func<CancellationToken, Task>? BeforeStart { get; set; }
    public Action? StartVerify { get; private set; }
    public Action? SetVerify { get; private set; }
    public int ImageReads;
    public bool Authorized = true, OwnerCurrent = true, Claimed;
    public bool ExternalOwner { get; set; }
    private int queueReads;
    public bool Desktop => Row.GetProperty("route").GetString() == "desktop";
    public bool Flag(string name) => Config.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    public bool Active => !Config.TryGetProperty("active", out var value) || value.ValueKind == JsonValueKind.True;
    public static JsonNode? Node(JsonElement value) => LegacyJson.Own(value);
    public static JsonElement Element(object value) { using var document = JsonDocument.Parse(NativeJson.Serialize(value), new JsonDocumentOptions { MaxDepth = 128 }); return document.RootElement.Clone(); }
    public NativeQueueCommandPeer(JsonElement row, IObservedAttachmentRetention? uploads = null, DeviceAuthorization? authorization = null, MediaRoots? media = null, bool preferLoadedSession = false)
    {
        Row = row.Clone(); Native = new(_ => Status); Native.Thread = Row.GetProperty("metadata").Clone(); Native.Clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(Row.GetProperty("now").GetInt64());
        NativeRows = (JsonArray)Node(Row.GetProperty("initialSource").GetProperty("data"))!; PendingRows = (JsonArray)Node(Row.GetProperty("initialPending"))!;
        Settings = new() { ["resumeState"] = "resumed", ["model"] = "model-a", ["reasoningEffort"] = "low" };
        if (!Flag("noMode")) Settings["collaborationModeObservation"] = Node(Row.GetProperty("mode"));
        if (!Flag("noTier")) Settings["serviceTier"] = "priority";
        var choices = new NativeComposerCatalog(Native.Context, Native.Clock);
        var sessions = new NativeSessionConnection(Native.Context, Native.Rpc, Status, sharedDesktop: preferLoadedSession);
        Messages = new(Native.Context, Status, choices, sessions, Desktop ? this : null, time: Native.Clock, preferLoadedSession: preferLoadedSession);
        var auth = authorization ?? new DeviceAuthorization(new MemoryDocuments(), Native.Clock);
        var retention = new NativeHistoryAttachments(Native.Context, media ?? new("C:\\synthetic\\uploads", "C:\\synthetic"), uploads ?? Retained, auth, Native.Clock);
        Queues = new(Native.Context, Status, choices, sessions, Messages, retention, Desktop ? this : null, this, this, media is null ? new("C:\\synthetic", "C:\\synthetic\\uploads") : new(null, media.UploadsDirectory, media.CodexHome, media.DesktopTempDirectory), time: Native.Clock, inputPreparer: this);
        Native.ExtraSend = (stream, request) =>
        {
            var method = request.GetProperty("method").GetString()!;
            if (method == "model/list") { stream.Reply(request, Row.GetProperty("models")); return; }
            if (method == "plugin/installed") { if (Flag("pluginOutage")) stream.Error(request, -32000, "Synthetic plugin outage"); else stream.Reply(request, Row.GetProperty("plugins")); return; }
            if (method == "configRequirements/read") { stream.Reply(request, new { requirements = (object?)null }); return; }
            if (method == "thread/turns/list")
            {
                var turn = Flag("turnChangedAfterDelete") && Claimed ? "replacement-turn" : "turn";
                var active = Flag("phaseChangedAfterDelete") && Claimed ? !Active : Active;
                stream.Reply(request, new { data = new[] { new { id = turn, status = active ? "inProgress" : "completed" } } }); return;
            }
            if (method == "thread/queue/list")
            {
                queueReads++; if (Flag("changedBeforeDelete") && queueReads == 2) { var first = (JsonObject)((JsonArray)NativeRows[0]!["input"]!)[0]!; first["text"] = (string?)first["text"] + " changed"; }
                var queue = new JsonObject { ["data"] = NativeRows.DeepClone() }; if (Flag("cursor")) queue["nextCursor"] = "more"; stream.Reply(request, queue); return;
            }
            Writes.Add(new { method, @params = request.GetProperty("params").Clone() });
            if (method == "thread/resume") { stream.Reply(request, Row.GetProperty("resume")); return; }
            if (method == "thread/settings/update") { stream.Reply(request, new { }); return; }
            if (method.StartsWith("thread/queue/", StringComparison.Ordinal))
            {
                var parameters = request.GetProperty("params");
                if (method == "thread/queue/delete")
                {
                    if (Flag("deleteFalse")) { stream.Reply(request, new { deleted = false }); return; }
                    var at = NativeRows.Select((item, index) => (item, index)).FirstOrDefault(pair => (string?)pair.item!["id"] == parameters.GetProperty("queuedSubmissionId").GetString(), (null, -1)).index;
                    if (at >= 0)
                    {
                        NativeRows.RemoveAt(at);
                        Claimed = true;
                        if (Flag("phaseChangedAfterDelete"))
                        {
                            var metadata = Node(Native.Thread)!.AsObject();
                            metadata["status"]!["type"] = Active ? "idle" : "active";
                            Native.Thread = Element(metadata);
                        }
                    }
                    stream.Reply(request, Flag("invalidDelete") ? new { } : (object)new { deleted = true }); return;
                }
                if (method == "thread/queue/add") { stream.Reply(request, Flag("invalidAdd") ? new { } : (object)new { queuedSubmission = new { id = "added", clientUserMessageId = parameters.GetProperty("clientUserMessageId").Clone() } }); return; }
                if (method == "thread/queue/update") { stream.Reply(request, new { queuedSubmission = new { id = parameters.GetProperty("queuedSubmissionId").Clone() } }); return; }
                stream.Reply(request, new { }); return;
            }
            if (Flag("lostDelivery")) { stream.Disconnect(); return; }
            if (method == "turn/steer" && Config.TryGetProperty("steerRefusal", out var refusal)) { stream.Error(request, -32600, refusal.GetString()!); return; }
            stream.Reply(request, method == "turn/steer" ? new { turnId = "turn" } : (object)new { turn = new { id = "created-turn" } });
        };
    }
    public async Task<string> Start(CancellationToken ct)
    { var epoch = await Native.Source.IdentityAsync(ct); Status.Rows = [new("chat", "Synthetic", 0, Active ? "running" : "idle", false, null)]; return epoch; }
    public string CurrentQueueRevision()
    {
        var source = new JsonObject { ["data"] = NativeRows.DeepClone() };
        if (Flag("cursor")) source["nextCursor"] = "more";
        var queue = Element(source);
        return Desktop ? DesktopQueueProjection.QueueRevision(queue, Element(PendingRows), !ExternalOwner, canMutateLegacy: !ExternalOwner)
            : NativeQueueProjection.QueueRevision(queue, true, null);
    }
    public CommandContext Authority(string epoch) => new(epoch, "synthetic-device", () => { Check(); return Task.CompletedTask; }, Check);
    public void Check() { if (!Authorized) throw new ApiFault(401, "device_revoked", "Synthetic revocation"); }
    public Task<DesktopOwnerObservation?> OwnerAsync(string id, NativeReadScope scope, JsonElement? metadata, CancellationToken ct)
    {
        Native.Context.Check(scope); var selected = Flag("changedOwner") && Claimed ? "replacement" : "owner";
        if (ExternalOwner) return Task.FromResult<DesktopOwnerObservation?>(null);
        return Task.FromResult<DesktopOwnerObservation?>(new(id, selected, (JsonObject)Settings.DeepClone(), "plan", Active ? "turn" : null, 1, () => OwnerCurrent && selected == (Flag("changedOwner") && Claimed ? "replacement" : "owner")));
    }
    public Task<string?> ExternalPhaseAsync(string id, NativeReadScope scope, JsonElement thread, string? turnId, CancellationToken ct)
    {
        if (!ExternalOwner) return Task.FromResult<string?>(null);
        Native.Context.Check(scope);
        return Task.FromResult<string?>(thread.GetProperty("status").GetProperty("type").GetString() == "notLoaded" ? "running" : null);
    }
    public Task<DesktopPendingObservation> PendingAsync(string id, CancellationToken ct) => throw new InvalidOperationException("Queue operations do not consent to questions.");
    public Task<JsonElement> ReadAsync(string id, CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult(Element(PendingRows)); }
    public async Task<JsonObject> ReadAsync(ResolvedUpload upload, CancellationToken ct)
    {
        ImageReads++; if (ReadImage is { } read) return await read(upload, ct);
        return new() { ["id"] = upload.File.Id, ["filename"] = upload.File.Name, ["src"] = "data:" + upload.File.MimeType + ";base64," + Convert.ToBase64String(await File.ReadAllBytesAsync(upload.Path, ct)), ["localPath"] = upload.Path };
    }
    public Task<long> MeasureAsync(ResolvedUpload upload, CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult(upload.File.Size); }
    Task<JsonArray> INativeQueueInputPreparer.PrepareAsync(JsonArray input, CancellationToken ct)
    {
        ImagePreparations.Add(Element(input));
        return FixturePreparedImagesAsync(input, ct);
    }
    public async Task<JsonArray> FixturePreparedImagesAsync(JsonArray input, CancellationToken ct)
    {
        // The frozen oracle uses synthetic placeholders for its image files.
        // This peer checks the new wire representation with their exact bytes.
        var result = (JsonArray)input.DeepClone();
        for (var index = 0; index < result.Count; index++)
        {
            if ((string?)result[index]?["type"] != "localImage") continue;
            var path = (string?)result[index]?["path"];
            var file = Row.GetProperty("attachments").EnumerateArray().Single(row => NativeQueueCommandTests.Text(row, "path") == path);
            var mime = NativeQueueCommandTests.Text(file, "mimeType");
            var data = Convert.ToBase64String(await File.ReadAllBytesAsync(path!, ct));
            result[index] = new JsonObject { ["type"] = "image", ["url"] = $"data:{mime};base64,{data}", ["detail"] = null };
        }
        return result;
    }
    public Task UpdateModelAsync(DesktopOwnerObservation owner, string model, string? effort, string expectedModel, string? expectedEffort, Action verify, CancellationToken ct) => Update(owner, new() { ["model"] = model, ["effort"] = effort }, expectedModel, expectedEffort, verify, "model");
    public Task UpdateComposerAsync(DesktopOwnerObservation owner, JsonObject settings, string expectedModel, string? expectedEffort, Action verify, CancellationToken ct) => Update(owner, settings, expectedModel, expectedEffort, verify, "composer");
    private Task Update(DesktopOwnerObservation owner, JsonObject settings, string expectedModel, string? expectedEffort, Action verify, string method)
    {
        verify(); Writes.Add(new { method, owner = owner.Owner, threadId = owner.ThreadId, settings = settings.DeepClone(), expected = new { model = expectedModel, effort = expectedEffort } });
        Settings["model"] = settings["model"]?.DeepClone(); Settings["reasoningEffort"] = settings["effort"]?.DeepClone();
        if (settings.TryGetPropertyValue("serviceTier", out var tier)) Settings["serviceTier"] = tier?.DeepClone();
        return Task.CompletedTask;
    }
    public async Task StartMessageAsync(DesktopOwnerObservation owner, JsonObject parameters, Action verify, CancellationToken ct)
    { StartVerify = verify; if (BeforeStart is { } before) await before(ct); verify(); Writes.Add(new { owner = owner.Owner, method = "thread-follower-start-turn", @params = parameters.DeepClone() }); if (Flag("lostDelivery")) throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost delivery acknowledgement"); }
    public async Task SetQueueAsync(DesktopOwnerObservation owner, JsonArray messages, Action verify, CancellationToken ct)
    {
        SetVerify = verify;
        if (BeforeSet is { } before) await before(messages, ct);
        verify(); Writes.Add(new { method = "set", owner = owner.Owner, threadId = owner.ThreadId, messages = messages.DeepClone() });
        PendingRows = Flag("missingSet") ? [] : (JsonArray)messages.DeepClone(); foreach (var row in PendingRows.OfType<JsonObject>()) ((JsonObject)row["submission"]!)["status"] = Flag("pausedSet") ? "outcome-unknown" : "queued";
        if (Flag("changeAfterSet")) Native.AccountId = "workspace-two";
        if (Flag("lostSet")) throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost admission acknowledgement");
    }
    public Task<JsonNode?> ClaimAsync(DesktopOwnerObservation owner, string itemId, Action verify, CancellationToken ct)
    {
        verify(); Writes.Add(new { method = "claim", owner = owner.Owner, threadId = owner.ThreadId, itemId });
        var at = NativeRows.Select((value, index) => (value, index)).Where(pair => (string?)pair.value!["id"] == itemId).Select(pair => pair.index).DefaultIfEmpty(-1).First();
        var index = PendingRows.Select((value, index) => (value, index)).Where(pair => (string?)pair.value!["id"] == itemId).Select(pair => pair.index).DefaultIfEmpty(-1).First();
        if (at < 0 && index < 0) return Task.FromResult<JsonNode?>(null);
        var original = at >= 0 ? (JsonObject)NativeRows[at]! : null;
        JsonObject message;
        if (original is not null)
        {
            message = (JsonObject)Node(Row.GetProperty("original").GetProperty("desktopRestore").GetProperty("message"))!;
            // This is the same synthetic original coordinator representation
            // generated for native claims, including private fields and mode.
            message["id"] = original["id"]?.DeepClone(); var raw = ((JsonArray)original["input"]!)[0]!["text"]?.DeepClone(); message["text"] = raw?.DeepClone(); ((JsonObject)message["context"]!)["prompt"] = raw;
        }
        else message = (JsonObject)PendingRows[index]!.DeepClone();
        var removed = new JsonObject { ["message"] = message };
        if (original is not null) { removed["serverSubmission"] = original.DeepClone(); removed["preserveSerializedContext"] = true; }
        removed["previousMessageId"] = index > 0 ? PendingRows[index - 1]!["id"]?.DeepClone() : null;
        removed["nextMessageId"] = index >= 0 && index + 1 < PendingRows.Count ? PendingRows[index + 1]!["id"]?.DeepClone() : null;
        removed["index"] = Math.Max(index, 0); removed["canRestore"] = !Config.TryGetProperty("canRestore", out var canRestore) || canRestore.ValueKind != JsonValueKind.False;
        if (at >= 0) NativeRows.RemoveAt(at); if (index >= 0) PendingRows.RemoveAt(index); Claimed = true;
        if (Flag("claimChanged") && removed["serverSubmission"] is JsonObject changed) { var first = (JsonObject)((JsonArray)changed["input"]!)[0]!; first["text"] = (string?)first["text"] + " changed"; }
        if (Flag("lostClaim")) throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost claim acknowledgement");
        return Task.FromResult<JsonNode?>(removed);
    }
    public Task SteerClaimedAsync(DesktopOwnerObservation owner, JsonObject removed, Action verify, CancellationToken ct)
    { verify(); Writes.Add(new { method = "steerClaimed", owner = owner.Owner, threadId = owner.ThreadId, removed = removed.DeepClone() }); if (Flag("lostDelivery")) throw new ApiFault(504, "command_outcome_unknown", "Synthetic lost delivery acknowledgement"); return Task.CompletedTask; }
    public Task InterruptAsync(DesktopOwnerObservation owner, JsonObject parameters, Action verify, CancellationToken ct)
    { verify(); Writes.Add(new { method = "stop", owner = owner.Owner, threadId = owner.ThreadId, parameters = parameters.DeepClone() }); return Task.CompletedTask; }
    public async ValueTask DisposeAsync() { await Queues.DisposeAsync(); await Messages.DisposeAsync(); await Native.DisposeAsync(); }
}
