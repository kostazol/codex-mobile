using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Goals;
using CodexMobile.Core.Observation;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Composer;

/// <summary>Goal observation and explicit session commands. Desktop goals remain owner-controlled.</summary>
public sealed class NativeGoals(NativeSourceContext source, NativeSessionConnection sessions, INativeReadOwner? owners = null, Action<string, string>? invalidate = null) : IGoalSource, IAsyncDisposable
{
    private readonly NativeActionLifetime actions = new();
    private sealed class Lane { internal readonly SemaphoreSlim Mutex = new(1, 1); internal int References; }
    private readonly object gate = new();
    private readonly Dictionary<string, Lane> lanes = new(StringComparer.Ordinal);
    public Task<GoalPage> GoalAsync(string id, string epoch, CancellationToken ct) => actions.Run(async owned =>
    {
        QuestionQuery.Validate(id); var scope = source.Capture(epoch); await source.RequireAsync(scope, owned).ConfigureAwait(false);
        return await Read(id, scope, owned, includeActivationAvailability: true).ConfigureAwait(false);
    }, ct);
    private async Task<GoalPage> Read(string id, NativeReadScope scope, CancellationToken ct,
        bool changing = false, bool includeActivationAvailability = false)
    {
        var thread = await NativeThreadReads.Metadata(source, scope, id, ct).ConfigureAwait(false);
        var owner = owners is null ? null : await owners.OwnerAsync(id, scope, thread, ct).ConfigureAwait(false);
        string? unavailable = null;
        if (owner is null)
        {
            SubagentProjection.RequireWritable(thread);
            if (owners is not null && await owners.ExternalPhaseAsync(id, scope, thread, null, ct).ConfigureAwait(false) is not null)
            {
                if (changing) throw DesktopCompatibilityFault.ExternalOwner(422);
                unavailable = "Manage goals in Desktop.";
            }
        }
        else
        {
            NativeThreadReads.Guard(owner)!();
            if (changing) throw new ApiFault(409, "goal_controls_unavailable", "Goal controls are unavailable on this session connection. The installed host protocol does not expose them.");
            unavailable = "Goal controls are unavailable on this session connection.";
        }
        var raw = await source.ReadAsync(scope, "thread/goal/get", new { threadId = id }, ct).ConfigureAwait(false);
        ApiFault? activationUnavailable = null;
        if (includeActivationAvailability && unavailable is null &&
            Text(Field(Field(thread, "status"), "type")) is "idle" or "active" or "systemError")
            activationUnavailable = await ActivationUnavailable(id, scope, ct).ConfigureAwait(false);
        if (owner is not null) NativeThreadReads.Guard(owner)!(); source.Check(scope);
        return GoalProjection.Page(id, raw, unavailable, activationUnavailable);
    }

    private async Task<ApiFault?> ActivationUnavailable(string id, NativeReadScope scope, CancellationToken ct)
    {
        // The global goal API can persist an active goal even when this loaded
        // thread has disabled the runtime and goal tools in its own config.
        try
        {
            var response = await source.ReadAsync(scope, "experimentalFeature/list", new { threadId = id }, ct).ConfigureAwait(false);
            var rows = Field(response, "data");
            if (Bytes(response) <= 256 * 1024 && rows.ValueKind == JsonValueKind.Array &&
                Field(response, "nextCursor").ValueKind == JsonValueKind.Null)
            {
                var matching = rows.EnumerateArray().Where(row => Text(Field(row, "name")) == "goals").Take(2).ToArray();
                if (matching.Length == 1)
                {
                    var enabled = Field(matching[0], "enabled").ValueKind;
                    if (enabled == JsonValueKind.True) return null;
                    if (enabled == JsonValueKind.False)
                        return new ApiFault(409, "goal_tools_disabled", "Goal tools are disabled in this chat.");
                }
            }
        }
        catch (ApiFault failure) when (failure.Code != "source_changed")
        {
            source.Check(scope);
        }
        return new ApiFault(409, "goal_tools_unverified", "Could not check whether goal tools are enabled in this chat. Try again.", true);
    }

    public Task MutateGoalAsync(string id, GoalMutation request, CommandContext authority, CancellationToken ct) => actions.Run(async owned =>
    {
        QuestionQuery.Validate(id); GoalText.Validate(request); Lane lane;
        lock (gate) { if (!lanes.TryGetValue(id, out lane!)) lanes.Add(id, lane = new()); lane.References++; }
        var entered = false;
        try
        {
            await lane.Mutex.WaitAsync(owned).ConfigureAwait(false); entered = true;
            var original = authority; authority = authority with { Admit = async () => { actions.RequireOpen(); await original.Admit().ConfigureAwait(false); actions.RequireOpen(); }, Check = () => { actions.RequireOpen(); original.Check(); } };
            var scope = source.Capture(authority.Epoch); await source.RequireAsync(scope, owned).ConfigureAwait(false); await authority.Admit().ConfigureAwait(false);
            var before = await Read(id, scope, owned, changing: true).ConfigureAwait(false);
            if (before.Revision != request.ExpectedRevision) throw new ApiFault(409, "goal_conflict", "The goal changed. Refresh it before applying your change.");
            if (request.Action == "create" ? !before.CanCreate : before.Goal is null || !before.Actions.Contains(request.Action, StringComparer.Ordinal)) throw new ApiFault(409, "goal_unavailable", "This action is unavailable for the current goal.");
            using var hold = await sessions.HoldAsync(id, scope, owned).ConfigureAwait(false);
            if (hold is not null && owners is not null)
            {
                var rechecked = await Read(id, scope, owned, changing: true).ConfigureAwait(false);
                if (rechecked.Revision != before.Revision) throw new ApiFault(409, "goal_conflict", "The goal changed. Refresh it.");
            }
            await sessions.PrepareAsync(id, scope, authority, owned).ConfigureAwait(false);
            if (request.Action is "create" or "edit" or "resume")
            {
                var unavailable = await ActivationUnavailable(id, scope, owned).ConfigureAwait(false);
                if (unavailable is not null) throw unavailable;
            }
            var current = await Read(id, scope, owned, changing: true).ConfigureAwait(false);
            if (current.Revision != before.Revision) throw new ApiFault(409, "goal_conflict", "The goal changed. Refresh it.");
            var writes = request.Action is "create" or "edit"; var status = request.Action == "pause" ? "paused" : "active";
            var parameters = new JsonObject { ["threadId"] = id, ["origin"] = "user" };
            if (request.Action != "remove") { parameters["status"] = status; if (writes) parameters["objective"] = GoalText.Trim(request.Objective!); }
            await source.RequireAsync(scope, owned).ConfigureAwait(false); await authority.Admit().ConfigureAwait(false);
            void Verify() { actions.RequireOpen(); owned.ThrowIfCancellationRequested(); source.Check(scope); authority.RequireDispatch(); }
            var result = await source.CommandAsync(scope, request.Action == "remove" ? NativeCommand.ClearGoal : NativeCommand.SetGoal, parameters, Verify, owned).ConfigureAwait(false);
            invalidate?.Invoke(id, scope.Epoch);
            try
            {
                await source.RequireAsync(scope, owned).ConfigureAwait(false); var after = await Read(id, scope, owned).ConfigureAwait(false);
                if (request.Action == "remove" ? Field(result, "cleared").ValueKind == JsonValueKind.True && after.Goal is null : after.Goal?.Status == status && (!writes || after.Goal?.Objective == GoalText.Trim(request.Objective!))) return true;
            }
            catch { /* An admitted write without reliable confirmation is never replayed. */ }
            throw new ApiFault(504, "command_outcome_unknown", "The goal change could not be confirmed. Refresh before another action.");
        }
        finally
        {
            if (entered) lane.Mutex.Release();
            lock (gate) if (--lane.References == 0) { lanes.Remove(id); lane.Mutex.Dispose(); }
        }
    }, ct);
    public ValueTask DisposeAsync() => actions.DisposeAsync();
}
