using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Composer;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.Composer.NativeMessageInput;

namespace CodexMobile.Infrastructure.Codex.Composer;

public sealed partial class NativeMessages
{
    private static ApiFault SpeedUnknown() => new(504, "command_outcome_unknown", "The speed change could not be confirmed. Refresh the chat settings before trying again.");
    private static bool ObservedSettings(JsonObject settings, string effortKey) =>
        settings.ContainsKey(effortKey) && settings.ContainsKey("serviceTier");

    private static bool SpeedConfirmed(JsonObject settings, string effortKey, ComposerSpeedChange input) =>
        ObservedSettings(settings, effortKey) && Text(settings, "model") == input.Model &&
        Text(settings, effortKey) == input.Effort && (Text(settings, "serviceTier") == input.Tier ||
            input.Tier is null && Text(settings, "serviceTier") == "default");
    public Task ChangeSpeedAsync(string id, ComposerSpeedChange request, CommandContext authority, CancellationToken ct) => actions.Run(async owned =>
    {
        ComposerSpeedCommand.Validate(id, request); var scope = source.Capture(authority.Epoch); composerReads.Invalidate(id);
        try
        {
            await source.RequireAsync(scope, owned).ConfigureAwait(false); var thread = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false); SubagentProjection.RequireWritable(thread);
            var (owner, fallback) = await NativeOwnerRouting.HoldForMutationAsync(source, observations, owners, sessions, id, scope, thread, authority, owned).ConfigureAwait(false);
            using var hold = fallback;
            if (owner is null && desktopSpeed is not null)
                await SharedDesktopSpeed(id, request, scope, authority, owned).ConfigureAwait(false);
            else if (request.Expected.Known == false) throw SelectionConflict();
            else if (owner is null) await SessionSpeed(id, request, scope, authority, owned).ConfigureAwait(false);
            else await DesktopSpeed(id, request, owner, thread, scope, authority, owned).ConfigureAwait(false);
            return true;
        }
        finally { composerReads.Invalidate(id); }
    }, ct);

    private static ApiFault SelectionConflict() => new(409, "composer_settings_conflict",
        "The chat settings changed. Refresh before choosing a speed.");

    private async Task SharedDesktopSpeed(string id, ComposerSpeedChange input, NativeReadScope scope, CommandContext authority, CancellationToken ct)
    {
        var choices = await catalog.ReadAsync(scope.Epoch, ct).ConfigureAwait(false);
        var model = choices.Models.FirstOrDefault(value => value.Id == input.Model);
        if (model is null || (model.Efforts.Length == 0 ? input.Effort is not null :
            input.Effort is null || !model.Efforts.Contains(input.Effort, StringComparer.Ordinal)))
            throw new ApiFault(400, "invalid_model_selection", "Choose an available model and reasoning level.");
        Tier(model, input.Tier);
        var speed = input.Tier switch
        {
            null => "standard",
            "priority" or "fast" => "fast",
            "ultrafast" => "ultrafast",
            _ => throw new ApiFault(400, "invalid_service_tier", "This speed is unavailable for the selected model.")
        };
        // Desktop owns the next-turn choice. A speed click must never commit a draft model or effort.
        if (input.Model != input.Expected.Model || input.Effort != input.Expected.Effort) throw SelectionConflict();
        async Task<NativeSessionReading> BeforeWrite()
        {
            var session = await sessions.ReadAsync(id, scope, ct).ConfigureAwait(false);
            SubagentProjection.RequireWritable(session.Thread);
            var settings = session.Settings;
            if (!settings.ContainsKey("effort") || Text(settings, "model") != input.Model ||
                Text(settings, "effort") != input.Effort || settings.ContainsKey("serviceTier") != (input.Expected.Known != false) ||
                Text(settings, "serviceTier") != input.Expected.Tier || input.Expected.Tier == "flex") throw SelectionConflict();
            return session;
        }

        var before = await BeforeWrite().ConfigureAwait(false);
        await desktopSpeed!.SetSpeedAsync(id, before.TurnId ?? Guid.NewGuid().ToString(), input.OperationId, speed, async () =>
        {
            await BeforeWrite().ConfigureAwait(false);
            await Admit(scope, authority, ct).ConfigureAwait(false);
            authority.RequireDispatch();
        }, ct).ConfigureAwait(false);
        try
        {
            // A subscribed session receives thread/settings/updated. If it was never connected,
            // read the settings via resume only after the explicit command, never on a passive read.
            var observed = await sessions.ReadAsync(id, scope, ct).ConfigureAwait(false);
            if (!SpeedConfirmed(observed.Settings, "effort", input))
            {
                await sessions.PrepareAsync(id, scope, authority, ct).ConfigureAwait(false);
                observed = await sessions.ReadAsync(id, scope, ct).ConfigureAwait(false);
            }
            await source.RequireAsync(scope, ct).ConfigureAwait(false);
            if (SpeedConfirmed(observed.Settings, "effort", input)) return;
        }
        catch { /* An acknowledged Desktop write must not be sent again. */ }
        throw SpeedUnknown();
    }

    private async Task DesktopSpeed(string id, ComposerSpeedChange input, DesktopOwnerObservation owner, JsonElement thread, NativeReadScope scope, CommandContext authority, CancellationToken ct)
    {
        var choices = await catalog.ReadAsync(scope.Epoch, ct).ConfigureAwait(false);
        // Catalog I/O may outlive a Desktop tier change. Native CAS protects only
        // model/effort, so inspect speed again after those reads, as Desktop does.
        owner = await owners!.OwnerAsync(id, scope, thread, ct).ConfigureAwait(false) ?? throw ApiFault.SourceChanged();
        NativeThreadReads.Guard(owner)!(); source.Check(scope); var observed = owner.Settings;
        if (Text(observed, "resumeState") != "resumed" || !ObservedSettings(observed, "reasoningEffort")) throw new ApiFault(409, "composer_settings_unavailable", "Current speed is unavailable. Refresh this chat before changing it.");
        if (Text(observed, "model") != input.Expected.Model || Text(observed, "reasoningEffort") != input.Expected.Effort || Text(observed, "serviceTier") != input.Expected.Tier) throw new ApiFault(409, "composer_settings_conflict", "The chat settings changed. Refresh before choosing a speed.");
        if (Text(observed, "serviceTier") == "flex") throw new ApiFault(409, "composer_settings_unavailable", "Speed changes are unavailable for this session mode.");
        var model = choices.Models.FirstOrDefault(value => value.Id == input.Model);
        if (model is null || (model.Efforts.Length != 0 ? input.Effort is null || !model.Efforts.Contains(input.Effort, StringComparer.Ordinal) : input.Effort is not null)) throw new ApiFault(400, "invalid_model_selection", "Choose an available model and reasoning level.");
        Tier(model, input.Tier);
        await Admit(scope, authority, ct).ConfigureAwait(false);
        await owners!.UpdateComposerAsync(owner, new() { ["model"] = input.Model, ["effort"] = input.Effort, ["serviceTier"] = input.Tier }, input.Expected.Model, input.Expected.Effort, () => { source.Check(scope); authority.RequireDispatch(); }, ct).ConfigureAwait(false);
        // Once the write is acknowledged, any failed/changed readback is uncertainty.
        try
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var updated = await owners.OwnerAsync(id, scope, thread, ct).ConfigureAwait(false); await source.RequireAsync(scope, ct).ConfigureAwait(false);
                if (updated is null || updated.Owner != owner.Owner || !updated.IsCurrent) break;
                if (SpeedConfirmed(updated.Settings, "reasoningEffort", input)) return;
                if (attempt < 2) await Task.Delay(TimeSpan.FromMilliseconds(100), clock, ct).ConfigureAwait(false);
            }
        }
        catch { /* No acknowledged setting mutation can be replayed from a failed readback. */ }
        throw SpeedUnknown();
    }
    private async Task SessionSpeed(string id, ComposerSpeedChange input, NativeReadScope scope, CommandContext authority, CancellationToken ct)
    {
        await sessions.PrepareAsync(id, scope, authority, ct).ConfigureAwait(false); var session = await sessions.ReadAsync(id, scope, ct).ConfigureAwait(false);
        var choices = await catalog.ReadAsync(scope.Epoch, ct).ConfigureAwait(false); var settings = session.Settings;
        if (!ObservedSettings(settings, "effort") || Text(settings, "model") != input.Expected.Model || Text(settings, "effort") != input.Expected.Effort || Text(settings, "serviceTier") != input.Expected.Tier) throw new ApiFault(409, "composer_settings_conflict", "The session settings changed. Refresh before choosing a speed.");
        if (Text(settings, "serviceTier") == "flex") throw new ApiFault(409, "composer_settings_unavailable", "Speed changes are unavailable for this session mode.");
        var model = choices.Models.FirstOrDefault(value => value.Id == input.Model);
        if (model is null || input.Effort is not null && !model.Efforts.Contains(input.Effort, StringComparer.Ordinal)) throw new ApiFault(400, "invalid_model_selection", "Choose an available model and reasoning level.");
        Tier(model, input.Tier); var changed = Text(settings, "model") != input.Model || Text(settings, "effort") != input.Effort;
        var update = new JsonObject { ["threadId"] = id, ["serviceTier"] = input.Tier };
        if (changed)
        {
            update["model"] = input.Model; update["effort"] = input.Effort;
            if (settings["collaborationMode"] is JsonObject mode) update["collaborationMode"] = InheritedMode(mode, input.Model, input.Effort);
        }
        await Admit(scope, authority, ct).ConfigureAwait(false); await source.CommandAsync(scope, NativeCommand.UpdateSettings, update, authority.RequireDispatch, ct).ConfigureAwait(false);
        try
        {
            await sessions.PrepareAsync(id, scope, authority, ct).ConfigureAwait(false); var updated = await sessions.ReadAsync(id, scope, ct).ConfigureAwait(false);
            if (SpeedConfirmed(updated.Settings, "effort", input)) return;
        }
        catch { /* Applied, but a missing readback is not a fresh writable command. */ }
        throw SpeedUnknown();
    }
    private static void Tier(ComposerModel model, string? tier)
    { if (tier is not null && model.ServiceTiers?.Any(value => value.Id == tier) != true) throw new ApiFault(400, "invalid_service_tier", "This speed is unavailable for the selected model."); }
}
