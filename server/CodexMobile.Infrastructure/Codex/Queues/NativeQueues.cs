using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Observation;
using CodexMobile.Core.Queues;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;
using static CodexMobile.Infrastructure.Codex.Composer.NativeMessageInput;

namespace CodexMobile.Infrastructure.Codex.Queues;

public interface INativeQueueInputPreparer
{
    Task<JsonArray> PrepareAsync(JsonArray input, CancellationToken ct);
}

/// <summary>Native queue operations use the original Desktop coordinator or an explicitly connected direct session; never a second dispatcher.</summary>
public sealed partial class NativeQueues(NativeSourceContext source, IThreadObservations observations, NativeComposerCatalog catalog,
    NativeSessionConnection sessions, NativeMessages messages, NativeHistoryAttachments retention, INativeQueueOwner? owners = null, IDesktopPendingQueue? pending = null,
    INativeQueueImages? images = null, AttachmentContext? attachmentContext = null, Action<string, string>? invalidate = null, TimeProvider? time = null,
    IDesktopQueueWake? desktopWake = null, Action? wakeFailed = null, INativeQueueInputPreparer? inputPreparer = null) : IAsyncDisposable
{
    private readonly NativeActionLifetime actions = new();
    private readonly INativeQueueInputPreparer? prepareQueueInput = inputPreparer;
    private readonly NativeQueueWrites writes = new();
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    internal int WaitingMutations(string id) => writes.Waiting(id);
    internal int ActiveMutations => writes.Count;
    private Task<T> Write<T>(string id, Func<CancellationToken, Task<T>> work, CancellationToken ct)
    { QuestionQuery.Validate(id); return actions.Run(owned => writes.RunAsync(id, work, owned), ct); }
    private CommandContext QueueAuthority(CommandContext original, CancellationToken ct)
    {
        void Check() { actions.RequireOpen(); ct.ThrowIfCancellationRequested(); original.Check(); }
        async Task Admit() { Check(); await original.Admit().ConfigureAwait(false); Check(); }
        return original with { Admit = Admit, Check = Check };
    }
    private sealed record Snapshot(JsonElement Source, JsonElement Pending, int Count);
    private AttachmentContext Context(JsonElement thread) => (attachmentContext ?? new()) with { Cwd = NativeReadJson.Text(Field(thread, "cwd")) };
    private Task<DesktopOwnerObservation?> Owner(string id, NativeReadScope scope, JsonElement thread, CancellationToken ct) => NativeOwnerRouting.ReadAsync(source, observations, owners, id, scope, thread, ct);
    private async Task<DesktopOwnerObservation> RequireOwner(string id, NativeReadScope scope, CancellationToken ct) => await Owner(id, scope, await NativeThreadReads.Metadata(source, scope, id, ct).ConfigureAwait(false), ct).ConfigureAwait(false) ?? throw new ApiFault(409, "queue_conflict", "The session connection changed. Refresh before trying again.");
    private async Task Admit(NativeReadScope scope, CommandContext authority, CancellationToken ct)
    { actions.RequireOpen(); await source.RequireAsync(scope, ct).ConfigureAwait(false); await authority.Admit().ConfigureAwait(false); actions.RequireOpen(); source.Check(scope); authority.Check(); }
    private Action Verify(NativeReadScope scope, CommandContext authority, CancellationToken ct, DesktopOwnerObservation? owner = null) => () => { actions.RequireOpen(); ct.ThrowIfCancellationRequested(); source.Check(scope); authority.RequireDispatch(); NativeThreadReads.Guard(owner)?.Invoke(); };
    private static ApiFault Unknown(string message) => new(504, "command_outcome_unknown", message);
    private async Task<JsonElement> NativeQueue(string id, NativeReadScope scope, CancellationToken ct, bool allowRecoveryPreview = false)
    {
        var result = await source.ReadAsync(scope, "thread/queue/list", new { threadId = id, limit = 20 }, ct).ConfigureAwait(false);
        NativeQueueProjection.Source(result, allowRecoveryPreview);
        return result;
    }
    private async Task<JsonElement> Pending(string id, NativeReadScope scope, CancellationToken ct)
    {
        source.Check(scope); if (pending is null) throw new ApiFault(503, "queue_state_unavailable", "The current queue could not be read. Refresh before changing it.", true);
        var result = await pending.ReadAsync(id, ct).ConfigureAwait(false); source.Check(scope); DesktopPendingQueue.Validate(result); return result;
    }
    private async Task<Snapshot> ReadSnapshot(string id, NativeReadScope scope, CancellationToken ct, bool allowRecoveryPreview = false)
    {
        // Both reads must finish before their owners can drain or borrowed rows
        // can be used. A fault in one does not leave the other detached.
        var native = NativeQueue(id, scope, ct, allowRecoveryPreview); var local = Pending(id, scope, ct);
        await Task.WhenAll(native, local).ConfigureAwait(false);
        var nativeRows = Field(native.Result, "data");
        var count = nativeRows.GetArrayLength() + DesktopQueueProjection.UnmirroredPending(nativeRows.EnumerateArray(), local.Result).Length;
        DesktopQueueProjection.EnforceCombinedLimit(count);
        source.Check(scope); return new(native.Result, local.Result, count);
    }
    private QueuePage SharedDesktopPage(string id, JsonElement thread, Snapshot snapshot) =>
        DesktopQueueProjection.Project(id, snapshot.Source, snapshot.Pending, false, Context(thread), clock, canMutateLegacy: false) with
        { CanRestoreSavedNative = !SubagentProjection.IsSubagent(thread) };

    private async Task<QueuePage> Read(string id, NativeReadScope scope, CancellationToken ct, bool allowRecoveryPreview = false)
    {
        var thread = await NativeThreadReads.Metadata(source, scope, id, ct).ConfigureAwait(false); var owner = await Owner(id, scope, thread, ct).ConfigureAwait(false);
        if (owner is null)
        {
            if (owners is not null && await owners.ExternalPhaseAsync(id, scope, thread, null, ct).ConfigureAwait(false) is not null)
            {
                try { return SharedDesktopPage(id, thread, await ReadSnapshot(id, scope, ct, allowRecoveryPreview).ConfigureAwait(false)); }
                catch (NativeQueueReadBudgetFault) when (allowRecoveryPreview)
                {
                    var preview = await ReadRecoveryPreview(id, scope, Context(thread), ct).ConfigureAwait(false);
                    if (preview is not null) return preview;
                    throw;
                }
            }
            return NativeQueueProjection.Project(id, await NativeQueue(id, scope, ct).ConfigureAwait(false), !SubagentProjection.IsSubagent(thread), SubagentProjection.IsSubagent(thread) ? "Subagent chats are read-only." : null, Context(thread), clock);
        }
        var snapshot = await ReadSnapshot(id, scope, ct).ConfigureAwait(false); owner = await RequireOwner(id, scope, ct).ConfigureAwait(false);
        return DesktopQueueProjection.Project(id, snapshot.Source, snapshot.Pending, !SubagentProjection.IsSubagent(thread) && Text(owner.Settings, "resumeState") == "resumed", Context(thread), clock);
    }
    public Task<QueuePage> ReadAsync(string id, string epoch, CancellationToken ct, bool allowRecoveryPreview = false) => actions.Run(async owned =>
    {
        QuestionQuery.Validate(id); var scope = source.Capture(epoch); await source.RequireAsync(scope, owned).ConfigureAwait(false); return await Read(id, scope, owned, allowRecoveryPreview).ConfigureAwait(false);
    }, ct);
    public Task<QueueEvidence> InspectAsync(string id, JsonElement[] items, string epoch, Func<Task> authorize, CancellationToken ct) => actions.Run(async owned =>
    {
        QuestionQuery.Validate(id); var scope = source.Capture(epoch);
        return await QueueDeliveryInspection.InspectAsync(items, token => Read(id, scope, token), async (cursor, token) =>
        {
            var parameters = new JsonObject { ["threadId"] = id, ["limit"] = 50, ["sortDirection"] = "desc" }; if (cursor is not null) parameters["cursor"] = cursor;
            var value = await source.ReadAsync(scope, "thread/items/list", parameters, token).ConfigureAwait(false); var rows = Field(value, "data");
            if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 50 || Bytes(value) > 32 * 1024 * 1024) throw new InvalidDataException("Incomplete history proof.");
            await retention.RetainAsync(rows.EnumerateArray().ToArray(), attachmentContext ?? new(), scope, token).ConfigureAwait(false);
            return value;
        }, async token => { await authorize().ConfigureAwait(false); await source.RequireAsync(scope, token).ConfigureAwait(false); }, clock, owned).ConfigureAwait(false);
    }, ct);
    public Task<CommandAction> EnqueueAsync(string id, MessageRequest input, ResolvedUpload[] attachments, CommandContext authority, CancellationToken ct) => Write(id, async owned =>
    {
        authority = QueueAuthority(authority, owned);
        QuestionQuery.Validate(id); var scope = source.Capture(authority.Epoch); await Admit(scope, authority, owned).ConfigureAwait(false);
        var thread = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false); SubagentProjection.RequireWritable(thread);
        try
        {
            var (owner, fallback, sharedQueue) = await NativeOwnerRouting.HoldAsync(source, observations, owners, sessions, id, scope, thread, authority, true, owned).ConfigureAwait(false);
            using var hold = fallback;
            if (sharedQueue) return await EnqueueSharedDesktop(id, input, attachments, scope, authority, owned).ConfigureAwait(false);
            return owner is null ? await EnqueueSession(id, input, attachments, thread, scope, authority, owned).ConfigureAwait(false)
                : await EnqueueDesktop(id, input, attachments, thread, owner, scope, authority, owned).ConfigureAwait(false);
        }
        finally { invalidate?.Invoke(id, scope.Epoch); }
    }, ct);
    public Task<bool> MutateAsync(string id, QueueMutationRequest input, CommandContext authority, IQueueClaimCheckpoints? hooks, CancellationToken ct) => Write(id, async owned =>
    {
        authority = QueueAuthority(authority, owned);
        QuestionQuery.Validate(id); var scope = source.Capture(authority.Epoch); await Admit(scope, authority, owned).ConfigureAwait(false);
        var thread = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false); SubagentProjection.RequireWritable(thread);
        try
        {
            var (owner, fallback, sharedQueue) = await NativeOwnerRouting.HoldAsync(source, observations, owners, sessions, id, scope, thread, authority, true, owned).ConfigureAwait(false);
            using var hold = fallback;
            if (owner is null) await MutateSession(id, input, scope, authority, owned, sharedQueue).ConfigureAwait(false);
            else await MutateDesktop(id, input, thread, owner, scope, authority, hooks, owned).ConfigureAwait(false);
            return true;
        }
        finally { invalidate?.Invoke(id, scope.Epoch); }
    }, ct);
    public Task<bool> SendNowAsync(string id, string itemId, string expectedRevision, CommandContext authority, IQueueClaimCheckpoints hooks, CancellationToken ct) => Write(id, async owned =>
    {
        authority = QueueAuthority(authority, owned);
        QuestionQuery.Validate(id); var scope = source.Capture(authority.Epoch); await Admit(scope, authority, owned).ConfigureAwait(false);
        var thread = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false); SubagentProjection.RequireWritable(thread);
        try
        {
            var (owner, fallback) = await NativeOwnerRouting.HoldForMutationAsync(source, observations, owners, sessions, id, scope, thread, authority, owned).ConfigureAwait(false);
            using var hold = fallback;
            if (owner is null) await SendNowSession(id, itemId, expectedRevision, scope, authority, hooks, owned).ConfigureAwait(false);
            else await SendNowDesktop(id, itemId, expectedRevision, owner, scope, authority, hooks, owned).ConfigureAwait(false);
            return true;
        }
        finally { invalidate?.Invoke(id, scope.Epoch); }
    }, ct);
    public Task<bool> RecoverAsync(string id, JsonElement item, bool immediate, CommandContext authority, CancellationToken ct) => Write(id, async owned =>
    {
        authority = QueueAuthority(authority, owned);
        QuestionQuery.Validate(id); var scope = source.Capture(authority.Epoch); await Admit(scope, authority, owned).ConfigureAwait(false);
        var thread = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false); SubagentProjection.RequireWritable(thread);
        try
        {
            var (owner, fallback, sharedQueue) = await NativeOwnerRouting.HoldAsync(source, observations, owners, sessions, id, scope, thread, authority,
                allowSharedDesktopQueue: !immediate, owned).ConfigureAwait(false);
            using var hold = fallback;
            if (sharedQueue) await RecoverSharedDesktop(id, item, scope, authority, owned).ConfigureAwait(false);
            else if (owner is null) await RecoverSession(id, item, immediate, scope, authority, owned).ConfigureAwait(false);
            else await RecoverDesktop(id, item, immediate, owner, scope, authority, owned).ConfigureAwait(false);
            return true;
        }
        finally { invalidate?.Invoke(id, scope.Epoch); }
    }, ct);
    public ValueTask DisposeAsync() => actions.DisposeAsync();
}
