using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Queues;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Composer;

internal sealed record NativeSessionReading(JsonElement Thread, string? TurnId, JsonObject Settings);

/// <summary>Explicit native session connection and private settings; reads never resume a session.</summary>
public sealed class NativeSessionConnection : IAsyncDisposable
{
    // A passive composer can observe a settings notification without ever resuming the thread.
    // Only owner changes replace the token. Metadata can advance the watermark during a resume.
    private sealed record Entry(NativeReadScope Scope, JsonObject? Settings, double? MetadataAt = null, bool Matched = false)
    {
        internal object Owner { get; } = new();
    }
    private readonly NativeSourceContext context;
    private readonly NativeRpc rpc;
    private readonly IThreadObservations observations;
    private readonly NativeSessionHandoff? handoff;
    private readonly bool sharedDesktop;
    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Id, long Generation), Access> admissions = new();
    private long version = -1;
    private bool closed;
    private sealed class Access
    {
        internal int Mutations;
        internal Admission? Exclusive;
    }
    private enum Admission { Mutation, Archive, ReleasedSend, Continuation, MessageEdit }
    private sealed class SessionHold(NativeSessionConnection owner, (string Id, long Generation) key, Access access, Admission admission) : IDisposable
    {
        internal IDisposable? Native;
        private int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            try { Native?.Dispose(); }
            finally
            {
                lock (owner.gate)
                {
                    if (admission == Admission.Mutation) access.Mutations--;
                    else access.Exclusive = null;
                    if (access.Exclusive is null && access.Mutations == 0) owner.admissions.Remove(key);
                }
            }
        }
    }

    private SessionHold Enter(string id, NativeReadScope scope, Admission admission)
    {
        context.Check(scope);
        return Enter(id, scope.Generation, admission);
    }

    private SessionHold Enter(string id, long generation, Admission admission)
    {
        lock (gate)
        {
            if (closed) throw ApiFault.SourceChanged();
            var key = (id, generation);
            if (!admissions.TryGetValue(key, out var access)) access = new();
            switch (access.Exclusive)
            {
                case Admission.Archive:
                    throw new ApiFault(409, "archive_in_progress", "This chat is being archived. No command was sent. Refresh before changing it.", true);
                case Admission.ReleasedSend: throw HandoffWaiting();
                case Admission.Continuation: throw ContinuationBusy();
                case Admission.MessageEdit: throw MessageEditBusy();
            }
            switch (admission)
            {
                case Admission.Archive:
                    if (access.Mutations != 0)
                        throw new ApiFault(409, "archive_busy", "A command is already being admitted for this chat. Wait for it to settle before archiving.", true);
                    break;
                case Admission.ReleasedSend:
                    // The enqueue route already holds its mutation admission.
                    if (access.Mutations != 1) throw HandoffWaiting();
                    break;
                case Admission.Continuation:
                    if (access.Mutations != 0) throw ContinuationBusy();
                    break;
                case Admission.MessageEdit:
                    if (access.Mutations != 0) throw MessageEditBusy();
                    break;
                default: access.Mutations++; break;
            }
            if (admission != Admission.Mutation) access.Exclusive = admission;
            admissions[key] = access;
            return new(this, key, access, admission);
        }
    }
    public NativeSessionConnection(NativeSourceContext context, NativeRpc rpc, IThreadObservations observations, TimeProvider? handoffClock = null, bool sharedDesktop = false)
    {
        this.context = context;
        this.rpc = rpc;
        this.observations = observations;
        this.sharedDesktop = sharedDesktop;
        if (handoffClock is not null) handoff = new(context, rpc, handoffClock);
        rpc.Notification += Changed;
    }

    internal async Task<IDisposable?> HoldAsync(string id, NativeReadScope scope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var hold = Enter(id, scope, Admission.Mutation);
        try
        {
            if (handoff is not null) hold.Native = await handoff.HoldAsync(id, scope, ct).ConfigureAwait(false);
            context.Check(scope);
            return hold;
        }
        catch { hold.Dispose(); throw; }
    }

    // Exclusion is independent of the optional Desktop handoff worker and spans
    // the final idle checks, archive acknowledgement and affirmative readback.
    internal IDisposable HoldArchive(string id, NativeReadScope scope) => Enter(id, scope, Admission.Archive);

    internal IDisposable HoldReleasedSend(string id, NativeReadScope scope) => Enter(id, scope, Admission.ReleasedSend);
    internal IDisposable HoldContinuation(string id, NativeReadScope scope) => Enter(id, scope, Admission.Continuation);
    internal IDisposable HoldMessageEdit(string id, NativeReadScope scope) => Enter(id, scope, Admission.MessageEdit);
    private static ApiFault ContinuationBusy() => new(409, "turn_continuation_busy", "A chat command is still being admitted. Refresh and try again.", true);
    private static ApiFault MessageEditBusy() => new(409, "edit_message_busy", "A chat command is still being admitted. Refresh and try again.", true);
    internal static ApiFault HandoffWaiting(string? reason = null) => new(422, "desktop_handoff_waiting",
        reason ?? "The chat is not ready to continue on the phone. No message was sent. Your draft has been kept.");

    internal async Task RequireHandoffTerminalAsync(string id, string turnId, NativeReadScope scope, CancellationToken ct)
    {
        var latest = await context.ReadAsync(scope, "thread/turns/list",
            new { threadId = id, limit = 1, sortDirection = "desc", itemsView = "summary" }, ct).ConfigureAwait(false);
        var turns = Field(latest, "data");
        if (Bytes(latest) > 1024 * 1024 || turns.ValueKind != JsonValueKind.Array || turns.GetArrayLength() != 1 ||
            Text(Field(turns[0], "id")) != turnId || Text(Field(turns[0], "status")) is not ("completed" or "failed" or "interrupted"))
            throw HandoffWaiting();
    }

    internal async Task RequireHandoffQueueEmptyAsync(string id, NativeReadScope scope, CancellationToken ct)
    {
        var queue = await context.ReadAsync(scope, "thread/queue/list", new { threadId = id, limit = 20 }, ct).ConfigureAwait(false);
        if (NativeQueueProjection.Source(queue).Length != 0 || Field(queue, "nextCursor").ValueKind != JsonValueKind.Null)
            throw HandoffWaiting();
    }

    internal async Task RequireHandoffGoalInactiveAsync(string id, NativeReadScope scope, CancellationToken ct)
    {
        var goal = GoalProjection.Project(id, await context.ReadAsync(scope, "thread/goal/get", new { threadId = id }, ct).ConfigureAwait(false));
        if (!goal.GoalKnown || goal.Goal?.Status == "active") throw HandoffWaiting();
    }

    // Desktop owns the writer. These admissions share exclusive session guards.
    internal IDisposable HoldOwnerMutation(string id, NativeReadScope scope) => Enter(id, scope, Admission.Mutation);

    public IDisposable HoldOwnerMutation(string id)
    {
        var state = rpc.CaptureState();
        if (!state.Available) throw ApiFault.SourceChanged();
        return Enter(id, state.Generation, Admission.Mutation);
    }

    internal async Task<IDisposable?> HoldCreatedAsync(string id, NativeReadScope scope, CancellationToken ct)
    {
        try { return await HoldAsync(id, scope, ct).ConfigureAwait(false); }
        finally { handoff?.Track(id, scope, preserveCompletion: false); }
    }

    internal Task<bool> RequestReleaseAsync(string id, NativeReadScope scope, CancellationToken ct) =>
        handoff?.RequestReleaseAsync(id, scope, ct) ?? Task.FromResult(false);

    private void RequireVersion(NativeReadScope scope)
    {
        if (closed || version > scope.Version) throw ApiFault.SourceChanged();
        if (version != scope.Version) { version = scope.Version; entries.Clear(); }
    }

    private void Store(string id, Entry entry)
    {
        if (!entries.ContainsKey(id) && entries.Count >= 32)
            entries.Remove(entries.FirstOrDefault(pair => pair.Value.Settings is null).Key ?? entries.Keys.First());
        entries[id] = entry;
    }

    internal void ObserveComposer(string id, NativeReadScope scope) => ObserveShared(id, scope);

    private object? ObserveShared(string id, NativeReadScope scope)
    {
        if (!sharedDesktop) return null;
        context.Check(scope);
        lock (gate)
        {
            RequireVersion(scope);
            if (!entries.TryGetValue(id, out var entry)) Store(id, entry = new(scope, null));
            return entry.Owner;
        }
    }

    private void Changed(RpcNotification notification)
    {
        if (notification.Method is not ("thread/settings/updated" or "thread/closed") ||
            notification.Parameters is not { } parameters || Text(Field(parameters, "threadId")) is not { } id) return;
        Entry? previous;
        lock (gate)
        {
            if (closed) return;
            if (notification.Method == "thread/closed")
            {
                if (sharedDesktop) entries.Remove(id);
                return;
            }
            previous = entries.GetValueOrDefault(id);
        }
        var settings = Field(parameters, "threadSettings");
        if (previous is null || settings.ValueKind != JsonValueKind.Object || Text(Field(settings, "model")) is null || Bytes(settings) >= 65536) return;
        try { context.Check(previous.Scope); } catch (ApiFault error) when (error.Code == "source_changed") { return; }
        var copy = (JsonObject)NativeJson.Own(settings)!;
        ReadSpeed(settings, copy);
        lock (gate)
            if (!closed && entries.TryGetValue(id, out var current) && ReferenceEquals(current.Owner, previous.Owner))
                entries[id] = new(previous.Scope, copy, current.MetadataAt);
    }

    // Only an explicit null or "default" confirms Normal. A missing field is unknown.
    private static void ReadSpeed(JsonElement source, JsonObject settings)
    {
        var tier = Field(source, "serviceTier");
        if (tier.ValueKind == JsonValueKind.Null) settings["serviceTier"] = null;
        else if (Text(tier) is { Length: > 0 and <= 200 } value) settings["serviceTier"] = value == "default" ? null : value;
        else settings.Remove("serviceTier");
    }

    private static JsonObject ModelSettings(JsonElement source)
    {
        var settings = new JsonObject { ["model"] = NativeJson.Own(Field(source, "model")) };
        if (source.TryGetProperty("reasoningEffort", out var effort)) settings["effort"] = NativeJson.Own(effort);
        return settings;
    }

    // A loaded thread can still describe the previous turn. First require a complete
    // metadata pair matching the owner's selection. Only a later, changed pair can
    // recover a missed settings notification. Never carry the old tier or permissions.
    private static Entry ReconcileMetadata(Entry entry, JsonElement thread)
    {
        var updated = Field(thread, "updatedAt");
        if (Text(Field(Field(thread, "status"), "type")) is not ("idle" or "active") ||
            updated.ValueKind != JsonValueKind.Number || !updated.TryGetDouble(out var at) || !double.IsFinite(at) ||
            at <= 0 || entry.MetadataAt is { } previous && (at < previous || at == previous && entry.Matched) ||
            NativeSetting(thread, "model") is not { } model || NativeSetting(thread, "reasoningEffort") is not { } effort) return entry;
        if (entry.Settings is { } settings && model == NativeMessageInput.Text(settings, "model") && effort == NativeMessageInput.Text(settings, "effort"))
            return entry with { MetadataAt = at, Matched = true };
        // An older matching read must not make a previously rejected pair appear new.
        return entry with { MetadataAt = at, Settings = entry.Matched ? ModelSettings(thread) : entry.Settings };
    }

    internal static string? NativeSetting(JsonElement source, string key)
    {
        var value = Text(Field(source, key));
        return value is { Length: > 0 and <= 200 } &&
            value.EnumerateRunes().All(rune => rune != Rune.ReplacementChar && !Rune.IsControl(rune) && !Rune.IsWhiteSpace(rune))
            ? value : null;
    }

    internal bool InheritsSharedSettings(MessageRequest input) => sharedDesktop &&
        input is { Model: null, Effort: null, Mode: null, PredictionTurnId: null, Delivery: not "prediction" };

    internal Task PrepareMessageAsync(string id, NativeReadScope scope, CommandContext authority, CancellationToken ct) =>
        PrepareAsync(id, scope, authority, ct, reportMessageWriterConflict: sharedDesktop);

    internal async Task PrepareAsync(string id, NativeReadScope scope, CommandContext authority, CancellationToken ct, bool reportMessageWriterConflict = false)
    {
        await context.RequireAsync(scope, ct).ConfigureAwait(false);
        SubagentProjection.RequireWritable(await NativeThreadReads.Metadata(context, scope, id, ct).ConfigureAwait(false));
        await context.RequireAsync(scope, ct).ConfigureAwait(false); await authority.Admit().ConfigureAwait(false);
        var owner = ObserveShared(id, scope);
        JsonElement result;
        try
        {
            result = await context.CommandAsync(scope, NativeCommand.ResumeThread, new { threadId = id, excludeTurns = true }, authority.RequireDispatch, ct).ConfigureAwait(false);
        }
        catch (ApiFault failure) when (reportMessageWriterConflict && failure.Code == "session_in_use")
        {
            // This resume was refused before any message payload or settings were sent.
            throw new ApiFault(422, failure.Code,
                "Another App Server owns this chat. If ChatGPT Desktop is open in ordinary mode, use Restart in shared mode in Codex Mobile Bridge. Your message was not sent and your draft was kept.", inner: failure);
        }
        catch (ApiFault failure) when (failure.Code == "command_outcome_unknown")
        {
            handoff?.Track(id, scope);
            throw;
        }
        handoff?.Track(id, scope);
        await context.RequireAsync(scope, ct).ConfigureAwait(false);
        var thread = Field(result, "thread");
        if (Text(Field(thread, "id")) != id || Bytes(result) > 1048576 || Text(Field(result, "model")) is null) throw new ApiFault(502, "session_invalid", "The server returned an invalid session.");
        Remember(id, scope, result, owner);
    }
    internal void Remember(string id, NativeReadScope scope, JsonElement result) => Remember(id, scope, result, null);

    private void Remember(string id, NativeReadScope scope, JsonElement result, object? owner)
    {
        var thread = Field(result, "thread");
        var settings = ModelSettings(result);
        ReadSpeed(result, settings);
        settings["activePermissionProfile"] = NativeJson.Own(Field(result, "activePermissionProfile"));
        foreach (var key in new[] { "collaborationMode", "approvalPolicy", "approvalsReviewer", "runtimeWorkspaceRoots" }) if (result.TryGetProperty(key, out var value)) settings[key] = NativeJson.Own(value);
        if (result.TryGetProperty("sandbox", out var sandbox)) settings["sandboxPolicy"] = NativeJson.Own(sandbox);
        context.Check(scope);
        lock (gate)
        {
            RequireVersion(scope);
            // A close or settings notification may have arrived while awaiting the resume acknowledgement.
            var current = entries.GetValueOrDefault(id);
            if (owner is null || ReferenceEquals(current?.Owner, owner))
            {
                var entry = new Entry(scope, settings, current?.MetadataAt);
                Store(id, sharedDesktop ? ReconcileMetadata(entry, thread) : entry);
            }
        }
        context.Check(scope); if (observations is SessionThreadObservations session) session.Update(thread, scope.Version);
    }
    internal async Task<NativeSessionReading> ReadAsync(string id, NativeReadScope scope, CancellationToken ct)
    {
        Entry? beforeRead = null;
        if (sharedDesktop) lock (gate) beforeRead = entries.GetValueOrDefault(id);
        var thread = await NativeThreadReads.Metadata(context, scope, id, ct).ConfigureAwait(false);
        if (observations is SessionThreadObservations session) session.Update(thread, scope.Version);
        string? turnId = null;
        if (SessionThreadObservations.Phase(thread) is "running" or "waiting")
        {
            var response = await context.ReadAsync(scope, "thread/turns/list", new { threadId = id, limit = 1, sortDirection = "desc", itemsView = "summary" }, ct).ConfigureAwait(false); var data = Field(response, "data");
            var latest = data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0 ? data[0] : default;
            if (Text(Field(latest, "status")) == "inProgress") turnId = Text(Field(latest, "id"));
            if (string.IsNullOrEmpty(turnId)) throw new ApiFault(409, "session_state_changed", "The running turn changed. Refresh the session.");
        }
        context.Check(scope); JsonObject settings;
        lock (gate)
        {
            if (closed) throw ApiFault.SourceChanged();
            var entry = version == scope.Version ? entries.GetValueOrDefault(id) : null;
            if (entry is not null && ReferenceEquals(entry, beforeRead))
            {
                // A close can be missed. Never retire a newer notification or resume on a late read.
                entry = Text(Field(Field(thread, "status"), "type")) == "notLoaded"
                    ? new(scope, null) : ReconcileMetadata(entry, thread);
                entries[id] = entry;
            }
            settings = entry?.Settings is { } current ? (JsonObject)current.DeepClone() : ModelSettings(thread);
        }
        return new(thread, turnId, settings);
    }
    public ValueTask DisposeAsync()
    {
        lock (gate) { closed = true; entries.Clear(); }
        rpc.Notification -= Changed;
        return handoff?.DisposeAsync() ?? ValueTask.CompletedTask;
    }
}
