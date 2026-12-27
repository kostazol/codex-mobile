using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Queues;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;
using static CodexMobile.Infrastructure.Codex.Composer.NativeMessageInput;

namespace CodexMobile.Infrastructure.Codex.Composer;

public sealed partial class NativeMessages
{
    public async Task<ComposerOptions> NewComposerAsync(string epoch, CancellationToken ct)
    {
        var scope = source.Capture(epoch);
        var choices = await catalog.ReadAsync(scope.Epoch, ct).ConfigureAwait(false);
        var permissions = NativePermissions.NewChat(await Requirements(scope, ct).ConfigureAwait(false));
        source.Check(scope);
        return new(choices.Models, choices.Plugins, choices.PluginsAvailable, choices.PluginsUnavailableReason,
            new(false, null), permissions, [new("default", "Default"), new("plan", "Plan")],
            null, null, "default", true, false, null);
    }

    public Task<ComposerOptions> ComposerAsync(string id, string epoch, CancellationToken ct) => composerReads.ReadAsync(id, epoch, (scope, owned) => ReadComposer(id, scope, owned), ct);
    private async Task<NativeReadResult<ComposerOptions>> ReadComposer(string id, NativeReadScope scope, CancellationToken ct)
    {
        var choices = await catalog.ReadAsync(scope.Epoch, ct).ConfigureAwait(false);
        var thread = await NativeThreadReads.Metadata(source, scope, id, ct).ConfigureAwait(false);
        var owner = await CurrentOwner(id, scope, thread, ct).ConfigureAwait(false);
        JsonObject settings; ComposerPermissions permissions; bool canSend, canStop; string? reason; string mode;
        if (owner is not null)
        {
            settings = new(); canSend = canStop = false; reason = null; mode = "default";
            try
            {
                SubagentProjection.RequireWritable(thread); settings = owner.Settings; mode = owner.Mode;
                canSend = Text(settings, "resumeState") == "resumed"; canStop = canSend && !string.IsNullOrEmpty(owner.ActiveTurnId);
                if (!canSend) reason = "The session connection is not ready. Refresh before sending.";
            }
            catch (Core.ApiFault error) { reason = error.Message; }
            var policy = settings["permissionObservation"] as JsonObject;
            permissions = NativePermissions.Observe(Element(policy?["current"]), Element(policy?["latest"]), policy is null ? default : await Requirements(scope, ct).ConfigureAwait(false));
        }
        else
        {
            if (owners is not null && await owners.ExternalPhaseAsync(id, scope, thread, null, ct).ConfigureAwait(false) is { } desktopPhase)
            {
                var canHandoff = desktopPhase == "idle" && await CanAttemptHandoffAsync(id, scope, thread, ct).ConfigureAwait(false);
                var canWake = desktopPhase != "idle" || desktopWake is not null && await desktopWake.AvailableAsync(id, ct).ConfigureAwait(false);
                return new(new ComposerOptions([], choices.Plugins, choices.PluginsAvailable, choices.PluginsUnavailableReason,
                    new(false, null), new(false, null, [], false, "Manage permissions in Desktop."), [new("default", "Desktop settings")],
                    null, null, "default", canWake && !SubagentProjection.IsSubagent(thread), false,
                    canWake ? "Desktop controls the chat settings and immediate actions." : "The PC server cannot wake this idle Desktop queue.")
                    { QueueOnly = true, CanAttemptDesktopHandoff = canHandoff, LastSavedDesktopSettings = ReadLastSavedDesktopSettings(thread) }, Cacheable: false);
            }
            var session = await sessions.ReadAsync(id, scope, ct).ConfigureAwait(false); settings = session.Settings;
            canSend = !SubagentProjection.IsSubagent(session.Thread); canStop = canSend && !string.IsNullOrEmpty(session.TurnId);
            reason = canSend ? null : "Subagent chats are read-only."; mode = Text(settings["collaborationMode"] as JsonObject ?? new(), "mode") ?? "default";
            permissions = NativePermissions.Observe(Element(settings), default, await Requirements(scope, ct).ConfigureAwait(false));
        }
        if (canSend && permissions.Known && permissions.Available.Length != 0) permissions = permissions with { CanSelect = true, UnavailableReason = null };
        string? Selected(string key) { var value = Text(settings, key); return owner is not null && string.IsNullOrEmpty(value) ? null : value; }
        var known = settings.ContainsKey("serviceTier");
        var selectedModel = Selected("model");
        var speed = new ComposerSpeed(known, Text(settings, "serviceTier"));
        if (owner is null && canSend && selectedModel is not null)
        {
            speed = speed with
            {
                DesktopWritable = desktopSpeed is not null && settings.ContainsKey("effort") && speed.SelectedTier != "flex",
                LastKnownTier = !known && savedSpeed is not null
                    ? await savedSpeed.ReadAsync(id, selectedModel, ct, scope.AccountId).ConfigureAwait(false) : null
            };
            source.Check(scope);
        }
        var page = new ComposerOptions(choices.Models, choices.Plugins, choices.PluginsAvailable, choices.PluginsUnavailableReason,
            speed, permissions, [new("default", "Default"), new("plan", "Plan")],
            selectedModel, Selected(owner is not null ? "reasoningEffort" : "effort"), mode == "plan" ? "plan" : "default", canSend, canStop, reason);
        return new(page, NativeThreadReads.Guard(owner), false);
    }

    private static ComposerLastSavedDesktopSettings? ReadLastSavedDesktopSettings(JsonElement thread)
    {
        // Only an unloaded thread reports its latest persisted settings here.
        if (Text(Field(Field(thread, "status"), "type")) != "notLoaded") return null;

        string? ReadSetting(string name)
        {
            var value = Text(Field(thread, name));
            return value is { Length: > 0 and <= 200 } &&
                value.EnumerateRunes().All(rune => rune != Rune.ReplacementChar && !Rune.IsControl(rune) && !Rune.IsWhiteSpace(rune))
                ? value : null;
        }

        var model = ReadSetting("model");
        var effort = ReadSetting("reasoningEffort");
        return model is null && effort is null ? null : new(model, effort);
    }

    private async Task<bool> CanAttemptHandoffAsync(string id, NativeReadScope scope, JsonElement thread, CancellationToken ct)
    {
        try
        {
            await RequireDesktopHandoffAsync(id, scope, thread, ct).ConfigureAwait(false);
            return true;
        }
        catch (Core.ApiFault failure) when (failure.Code is "desktop_handoff_waiting" or "queue_state_unavailable" or
            "source_budget_exceeded" or "codex_read_failed" or "codex_unavailable" or "goal_unavailable" or "source_busy")
        { return false; }
    }

    private async Task<string> RequireDesktopHandoffAsync(string id, NativeReadScope scope, JsonElement thread, CancellationToken ct)
    {
        if (owners is null || desktopPending is null || SubagentProjection.IsSubagent(thread) ||
            Field(thread, "ephemeral").ValueKind == JsonValueKind.True || Field(thread, "archived").ValueKind == JsonValueKind.True)
            throw NativeSessionConnection.HandoffWaiting();
        var turnId = await owners.ExternalHandoffTurnAsync(id, scope, thread, ct).ConfigureAwait(false);
        if (turnId is null) throw NativeSessionConnection.HandoffWaiting();
        await sessions.RequireHandoffTerminalAsync(id, turnId, scope, ct).ConfigureAwait(false);
        await RequireHandoffWorkSettledAsync(id, scope, ct).ConfigureAwait(false);
        return turnId;
    }

    private async Task RequireHandoffWorkSettledAsync(string id, NativeReadScope scope, CancellationToken ct)
    {
        var pending = await desktopPending!.ReadAsync(id, ct).ConfigureAwait(false);
        source.Check(scope);
        DesktopPendingQueue.Validate(pending);
        if (pending.GetArrayLength() != 0) throw NativeSessionConnection.HandoffWaiting();
        await sessions.RequireHandoffGoalInactiveAsync(id, scope, ct).ConfigureAwait(false);
        await sessions.RequireHandoffQueueEmptyAsync(id, scope, ct).ConfigureAwait(false);
    }

    public async Task ConnectSessionAsync(string id, CommandContext authority, CancellationToken ct) =>
        _ = await connects.ReadAsync(id, authority.Epoch, async (scope, owned) =>
        {
            composerReads.Invalidate(id);
            try
            {
                await Admit(scope, authority, owned).ConfigureAwait(false); var thread = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false);
                var (owner, fallback, sharedQueue) = await NativeOwnerRouting.HoldAsync(source, observations, owners, sessions, id, scope, thread, authority, true, owned).ConfigureAwait(false);
                using var hold = fallback;
                if (sharedQueue)
                    throw NativeSessionConnection.HandoffWaiting("Desktop still controls this chat. Its writer must be released before full Mobile controls can be connected.");
                if (owner is null) await sessions.PrepareAsync(id, scope, authority, owned).ConfigureAwait(false);
                return new NativeReadResult<bool>(true, NativeThreadReads.Guard(owner), false);
            }
            finally { composerReads.Invalidate(id); }
        }, ct).ConfigureAwait(false);

    public async Task ConnectDesktopHandoffAsync(string id, CommandContext authority, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Do not coalesce explicit handoff with ordinary settings connection.
        // A disconnected phone stops waiting while owned native work settles.
        await actions.Run(async owned =>
        {
            var scope = source.Capture(authority.Epoch);
            composerReads.Invalidate(id);
            try
            {
                await Admit(scope, authority, owned).ConfigureAwait(false);
                using var hold = await sessions.HoldAsync(id, scope, owned).ConfigureAwait(false);
                using var exclusive = sessions.HoldReleasedSend(id, scope);
                var thread = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false);
                if (await CurrentOwner(id, scope, thread, owned).ConfigureAwait(false) is not null)
                    throw NativeSessionConnection.HandoffWaiting();
                var turnId = await RequireDesktopHandoffAsync(id, scope, thread, owned).ConfigureAwait(false);

                // The queue, goal and terminal reads can outlive the Desktop
                // observation. Reconfirm ownership and let resume arbitrate
                // the writer atomically. Never send or change settings here.
                thread = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false);
                if (await CurrentOwner(id, scope, thread, owned).ConfigureAwait(false) is not null ||
                    await owners!.ExternalHandoffTurnAsync(id, scope, thread, owned).ConfigureAwait(false) != turnId)
                    throw NativeSessionConnection.HandoffWaiting();
                await Admit(scope, authority, owned).ConfigureAwait(false);
                try { await sessions.PrepareAsync(id, scope, authority, owned).ConfigureAwait(false); }
                catch (Core.ApiFault failure) when (failure.Code == "session_in_use")
                {
                    throw NativeSessionConnection.HandoffWaiting("Desktop still holds the writer for this chat. Try again after Desktop releases it.");
                }

                await sessions.RequireHandoffTerminalAsync(id, turnId, scope, owned).ConfigureAwait(false);
                await RequireHandoffWorkSettledAsync(id, scope, owned).ConfigureAwait(false);
                thread = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false);
                if (!NativeThreadReads.QuietRuntime(thread, "idle") ||
                    await CurrentOwner(id, scope, thread, owned).ConfigureAwait(false) is not null)
                    throw NativeSessionConnection.HandoffWaiting();
                invalidate?.Invoke(id, scope.Epoch);
                return true;
            }
            finally { composerReads.Invalidate(id); }
        }, CancellationToken.None).WaitAsync(ct).ConfigureAwait(false);
    }
}
