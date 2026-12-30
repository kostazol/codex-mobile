using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Catalog;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Composer;
using CodexMobile.Core.Dictation;
using CodexMobile.Core.History;
using CodexMobile.Core.Observation;
using CodexMobile.Core.Queues;
using CodexMobile.Core.Status;
using CodexMobile.Core.Subagents;
using CodexMobile.Infrastructure.Codex.History;

namespace CodexMobile.AcceptanceHost;

/// <summary>Normalized upstream substitution only. The HTTP/core/store/journal pipeline remains production C#.</summary>
internal sealed class ReferenceSource(ReferencePeer peer, string state) : ICodexSource, IProjectCatalogSource, IThreadCatalogSource,
    IHistorySource, ITimelineSource, IActivitySource, IQuestionSource, IActivityDetailSource, ISubagentSource, IComposerOptionsSource, IComposerPredictionSource,
    ISessionStatusSource, IChatMessageSource, IChatStopSource, IChatQueueSource, IQuestionAnswerSource, IChatLifecycleSource,
    IHistoricalAttachmentSource, IDictationSource, ISourceDiagnostics
{
    public SourceMetrics Metrics => peer.Metrics;
    private sealed record Configuration(string Epoch, Capabilities Capabilities);
    private Configuration? configuration;
    public Action<string> Invalidated { private get; set; } = _ => { };
    public async Task Initialize(CancellationToken ct) => configuration = await peer.Read<Configuration>("configuration", new { }, ct);
    public Capabilities Capabilities => configuration is { Capabilities: var available }
        ? available with { ComposerPredictions = true } : new();
    public SourceHealth Health => new(peer.Active ? "ready" : "waiting", peer.Active ? null : "fixture_unavailable");
    public Task<string> IdentityAsync(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult(configuration?.Epoch ?? throw new InvalidOperationException("Synthetic source not initialized.")); }
    public ValueTask DisposeAsync() => peer.DisposeAsync();
    public Task<ProjectPage> ProjectsAsync(string epoch, string? cursor, string query, CancellationToken ct) => peer.Read<ProjectPage>("projects", new { cursor, query }, ct);
    public Task<ThreadPage> ThreadsAsync(string epoch, string? cursor, ThreadFilter filter, CancellationToken ct) => peer.Read<ThreadPage>("list", new { cursor, filter }, ct);
    public Task<ThreadPage> SearchThreadsAsync(string expectedEpoch, string deviceId, string? cursor, ThreadFilter filter, string query, CancellationToken cancellationToken) =>
        peer.Read<ThreadPage>("search", new { deviceId, cursor, filter, query }, cancellationToken);
    public Task<HistoryPage> HistoryAsync(string id, string epoch, string? cursor, bool summaryOnly, CancellationToken ct) => peer.Read<HistoryPage>("history", new { id, cursor }, ct);
    public Task<TimelinePage> EventsAsync(string id, string turnId, string epoch, string? cursor, CancellationToken ct) => peer.Read<TimelinePage>("events", new { id, turnId, cursor }, ct);
    public Task<ActivitySnapshot> ActivityAsync(string id, string epoch, CancellationToken ct) => peer.Read<ActivitySnapshot>("activity", new { id }, ct);
    public Task<QuestionPage> QuestionsAsync(string id, string epoch, CancellationToken ct) => peer.Read<QuestionPage>("questions", new { id }, ct);
    public Task<ActivityDetail> ActivityDetailAsync(string id, string turnId, string itemId, string epoch, CancellationToken ct) => peer.Read<ActivityDetail>("activityDetail", new { id, turnId, itemId }, ct);
    public Task<SubagentPage> SubagentsAsync(string id, string epoch, string? cursor, CancellationToken ct) => peer.Read<SubagentPage>("subagents", new { id, cursor }, ct);
    public Task<ComposerOptions> NewComposerAsync(string epoch, CancellationToken ct) => peer.Read<ComposerOptions>("newComposer", new { }, ct);
    public Task<ComposerOptions> ComposerAsync(string id, string epoch, CancellationToken ct) => peer.Read<ComposerOptions>("composer", new { id }, ct);
    public async Task<ComposerPrediction> PredictAsync(string id, string turnId, bool manual, CommandContext authority, CancellationToken ct)
    {
        if (!manual || id != "chat-03") return new(turnId, null);
        var activity = await ActivityAsync(id, authority.Epoch, ct);
        var history = await HistoryAsync(id, authority.Epoch, null, false, ct);
        authority.RequireDispatch();
        return new(turnId, activity.TurnId == turnId && activity.Phase is ("idle" or "unknown") &&
            history.Turns.LastOrDefault() is { Status: "completed", Id: var latest } && latest == turnId
            ? "Review the completed result." : null);
    }
    public Task<SessionStatusPage> SessionStatusAsync(string threadId, string epoch, CancellationToken ct) => peer.Read<SessionStatusPage>("status", new { id = threadId }, ct);
    public Task<bool> QueueReadyAsync(string id, string epoch, CancellationToken ct) => peer.Read<bool>("queueReady", new { id }, ct);
    public Task<QueuePage> ReadQueueAsync(string id, string epoch, CancellationToken ct) => peer.Read<QueuePage>("queue", new { id }, ct);
    private static object[] Files(ResolvedUpload[] files) => files.Select(file => (object)new { file.File.Id, file.File.Name, file.File.MimeType, file.File.Size, file.File.ExpiresAt, path = file.Path }).ToArray();
    private static async Task Checkpoint(string name, CommandContext authority)
    { if (name != "dispatch") throw new InvalidDataException("Unexpected source checkpoint."); await authority.Admit(); authority.RequireDispatch(); }
    public async Task<CommandAction> SendAsync(string id, MessageRequest message, ResolvedUpload[] files, CommandContext authority, bool idleOnly, CancellationToken ct)
    {
        if (idleOnly && !await QueueReadyAsync(id, authority.Epoch, ct)) throw new ApiFault(409, "queue_waiting", "The synthetic owner is still working.");
        var action = await peer.Read<string>("send", new { id, message, files = Files(files) }, ct, (name, _) => Checkpoint(name, authority)); Invalidated(id); return Action(action);
    }
    private static CommandAction Action(string value) => value switch { "send" => CommandAction.Send, "steer" => CommandAction.Steer, "queue" => CommandAction.Queue, _ => throw new InvalidDataException("Unknown synthetic action.") };
    public async Task<CommandAction> EnqueueAsync(string id, MessageRequest message, ResolvedUpload[] files, CommandContext authority, CancellationToken ct)
        => Action(await peer.Read<string>("enqueue", new { id, message, files = Files(files), epoch = authority.Epoch }, ct, (name, _) => Checkpoint(name, authority)));
    public async Task StopAsync(string id, CommandContext authority, CancellationToken ct) { _ = await peer.Call("stop", new { id }, ct, (name, _) => Checkpoint(name, authority)); Invalidated(id); }
    public async Task MutateQueueAsync(string id, QueueMutationRequest request, CommandContext authority, IQueueClaimCheckpoints? hooks, CancellationToken ct)
        => _ = await peer.Call("mutateQueue", new { id, request, epoch = authority.Epoch }, ct, (name, _) => Checkpoint(name, authority));
    public async Task ClaimQueueAsync(string id, string itemId, string expectedRevision, CommandContext authority, IQueueClaimCheckpoints hooks, CancellationToken ct)
    {
        var page = await ReadQueueAsync(id, authority.Epoch, ct);
        if (page.Revision != expectedRevision) throw new ApiFault(409, "queue_conflict", "The queue changed. Refresh it.");
        _ = await peer.Call("claimQueue", new { id, itemId, epoch = authority.Epoch }, ct, async (name, value) =>
        {
            switch (name)
            {
                case "reserve": await hooks.ReserveAsync(value); break;
                case "claimed": await hooks.ClaimedAsync(value.ValueKind == JsonValueKind.Null ? null : value); break;
                case "replacing": await hooks.ReplacingAsync(value); break;
                default: await Checkpoint(name, authority); break;
            }
        }); Invalidated(id);
    }
    public async Task RecoverQueueAsync(string id, JsonElement original, bool immediate, CommandContext authority, CancellationToken ct)
        => _ = await peer.Call("recoverQueue", new { id, original, immediate, epoch = authority.Epoch }, ct, (name, _) => Checkpoint(name, authority));
    public async Task<QueueEvidence> InspectQueueAsync(string id, JsonElement[] originals, string epoch, Func<Task> authorize, CancellationToken ct)
    { await authorize(); return (await peer.Read<string>("evidence", new { id, originals }, ct)) switch { "queued" => QueueEvidence.Queued, "delivered" => QueueEvidence.Delivered, "absent" => QueueEvidence.Absent, _ => QueueEvidence.Unknown }; }
    public async Task AnswerAsync(string id, AnswerRequest request, CommandContext context, CancellationToken ct)
    { _ = await peer.Call("answer", new { id, request }, ct, (name, _) => Checkpoint(name, context)); Invalidated(id); }
    public Task<string> ThreadNameAsync(string id, string epoch, CancellationToken ct) => peer.Read<string>("threadName", new { id }, ct);
    public async Task RenameThreadAsync(string id, RenameThreadRequest request, CommandContext authority, CancellationToken ct)
        => _ = await peer.Call("rename", new { id, request, epoch = authority.Epoch }, ct, (name, _) => Checkpoint(name, authority));
    public Task<ThreadSummary> CreateThreadAsync(CreateThreadRequest request, CommandContext authority, CancellationToken ct)
        => peer.Read<ThreadSummary>("create", new { request, epoch = authority.Epoch }, ct, (name, _) => Checkpoint(name, authority));
    public Task<ThreadSummary> BranchThreadAsync(string id, BranchRequest request, BranchCheckpoints checkpoints, ThreadSummary? known, CommandContext authority, CancellationToken ct)
        => peer.Read<ThreadSummary>("branch", new { id, request, known, epoch = authority.Epoch }, ct, async (name, value) =>
        { if (name == "created") await checkpoints.Created(value.Deserialize<ThreadSummary>(ApiJson.Wire)!); else if (name == "dispatch") { await authority.Admit(); authority.RequireDispatch(); await checkpoints.Dispatch(); } else throw new InvalidDataException(); });
    public void InvalidateChats(string epoch) { }
    public async Task<string> TranscribeAsync(byte[] audio, string? language, string epoch, Func<CancellationToken, Task> verify, CancellationToken ct)
    { await verify(ct); return await peer.Read<string>("transcribe", new { language }, ct); }
    public async Task<AttachmentContent> ReadAttachmentAsync(string id, string turnId, string itemId, string attachmentId, string epoch, Func<Task> verify, CancellationToken ct)
    {
        await verify(); var value = await peer.Call("media", new { id, turnId, itemId, attachmentId }, ct);
        var descriptor = value.GetProperty("descriptor").Deserialize<HistoryAttachment>(ApiJson.Wire) ?? throw new InvalidDataException();
        var source = value.GetProperty("source"); var type = source.GetProperty("type").GetString()!; var data = source.GetProperty("value").GetString()!;
        if (type == "file")
        {
            var file = Path.GetFullPath(data); var boundary = Path.GetFullPath(Path.Combine(state, "uploads")) + Path.DirectorySeparatorChar;
            if (!file.StartsWith(boundary, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new InvalidDataException("Synthetic media left its owned files.");
        }
        // Reuse production provenance/decoding/MIME rules. In particular UTF-8
        // .txt exports must be text/plain for Android's external reader chooser.
        var content = await HistoricalMediaReader.ReadAsync(new NativeAttachment(descriptor, new NativeMediaSource(type, data)),
            new MediaRoots(Path.Combine(state, "uploads"), Path.Combine(state, "synthetic-codex-home"), Path.Combine(state, "synthetic-desktop-temp")), cancellationToken: ct);
        return new(content.Data, content.Name, content.MimeType);
    }

    public async Task UseDownloadAsync(string id, string turnId, string itemId, string attachmentId, string epoch,
        Func<Task> verify, Func<CancellationToken, Task> verifyTransfer, Func<AttachmentDownload, CancellationToken, Task> use,
        CancellationToken ct)
    {
        var content = await ReadAttachmentAsync(id, turnId, itemId, attachmentId, epoch, verify, ct);
        await verify();
        await use(new(new(content.Name, content.Data.LongLength), async destination =>
        {
            await verifyTransfer(ct);
            await destination.WriteAsync(content.Data.AsMemory(), ct);
        }), ct);
    }
}
