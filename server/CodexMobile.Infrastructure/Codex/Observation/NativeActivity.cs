using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Observation;
using CodexMobile.Core.Subagents;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Observation;

public sealed class NativeActivity : IActivitySource, IAsyncDisposable
{
    private readonly NativeSourceContext context;
    private readonly IThreadObservations observations;
    private readonly TimeProvider clock;
    private readonly INativeReadOwner? owners;
    private readonly ISubagentSource? subagents;
    private readonly bool sharedContinuation;
    private readonly bool sharedMessageEditing;
    private readonly NativeReadCache<ActivitySnapshot> reads;
    public NativeActivity(NativeSourceContext context, IThreadObservations observations, TimeProvider clock, INativeReadOwner? owners = null, ISubagentSource? subagents = null,
        bool sharedContinuation = false, bool sharedMessageEditing = false)
    { this.context = context; this.observations = observations; this.clock = clock; this.owners = owners; this.subagents = subagents; this.sharedContinuation = sharedContinuation; this.sharedMessageEditing = sharedMessageEditing; reads = new(context, clock, 16, TimeSpan.FromSeconds(2)); }
    public Task<ActivitySnapshot> ActivityAsync(string id, string epoch, CancellationToken ct)
    { ActivityQuery.Validate(id); return reads.ReadAsync(id, epoch, (scope, token) => Read(id, scope, token), ct); }
    private async Task<NativeReadResult<ActivitySnapshot>> Read(string id, NativeReadScope scope, CancellationToken ct)
    {
        var owner = owners is null ? null : await owners.OwnerAsync(id, scope, null, ct).ConfigureAwait(false); string phase;
        JsonElement metadata = default;
        if (owner is null)
        {
            metadata = await NativeThreadReads.Metadata(context, scope, id, ct).ConfigureAwait(false); phase = SessionThreadObservations.Phase(metadata);
            if (observations is SessionThreadObservations sessions) sessions.Update(metadata, scope.Version);
        }
        else phase = observations.Observed().FirstOrDefault(thread => thread.Id == id)?.Phase ?? "unknown";
        var latestTask = context.ReadAsync(scope, "thread/turns/list", new { threadId = id, limit = 1, sortDirection = "desc", itemsView = "summary" }, ct); var goalTask = Goal(id, scope, ct);
        await Task.WhenAll(latestTask, goalTask).ConfigureAwait(false); var latest = await latestTask.ConfigureAwait(false); var goal = await goalTask.ConfigureAwait(false); var turns = NativeThreadReads.Rows(latest, "activity_source_invalid", "Codex supplied unavailable activity turns."); var turn = turns.FirstOrDefault(); var turnId = Text(Field(turn, "id"));
        if (turn.ValueKind != JsonValueKind.Undefined && turnId is null) throw new ApiFault(502, "activity_source_invalid", "Codex supplied an unavailable activity turn.");
        if (phase == "unknown" && owner is null && owners is not null && turnId is not null)
            phase = await owners.ExternalPhaseAsync(id, scope, metadata, turnId, ct).ConfigureAwait(false) ?? phase;
        var source = turnId is null ? JsonSerializer.SerializeToElement(new { data = Array.Empty<object>() }) : await context.ReadAsync(scope, "thread/items/list", new { threadId = id, turnId, limit = 20, sortDirection = "desc" }, ct).ConfigureAwait(false);
        if ((long)Bytes(latest) + Bytes(source) > 4 * 1024 * 1024) throw new ApiFault(502, "source_budget_exceeded", "Activity exceeded its source budget.");
        var rows = NativeThreadReads.Rows(source, "activity_source_invalid", "Codex supplied unavailable activity items.").Reverse().ToArray(); if (turnId is not null) TimelineProjection.ValidateTurnScope(turnId, rows);
        var projected = ActivityProjection.Project(rows, 20, phase is "running" or "waiting" ? "inProgress" : Text(Field(turn, "status"))); var participants = LiveActivityProjection.Participants(rows, [], id);
        if (LiveActivityProjection.Events(rows).Events.Count != 0)
        {
            try
            {
                if (subagents is null) throw new ApiFault(501, "not_supported", "Subagent discovery is unavailable.");
                var children = await subagents.SubagentsAsync(id, scope.Epoch, null, ct).ConfigureAwait(false); context.Check(scope); participants = LiveActivityProjection.Participants(rows, children.Agents, id); participants = participants with { ParticipantsTruncated = children.Truncated || participants.ParticipantsTruncated };
            }
            catch (OperationCanceledException) { throw; }
            catch (ApiFault error) when (error.Code == "source_changed") { throw; }
            catch { context.Check(scope); participants = participants with { ParticipantsTruncated = true }; }
        }
        var more = UsageProjection.Truthy(Field(source, "nextCursor")); var failure = ActivityProjection.Failure(turn);
        var sharedRetry = sharedContinuation && owner is null && !SubagentProjection.IsSubagent(metadata) &&
            (NativeThreadReads.QuietRuntime(metadata, "idle") || NativeThreadReads.QuietRuntime(metadata, "notLoaded") ||
                NativeThreadReads.QuietRuntime(metadata, "systemError"));
        if (failure?.Kind == "capacity" && phase is not ("running" or "waiting") && (owner is not null || sharedRetry))
            failure = failure with { CanRetry = true };
        var idleOwner = owner is { ActiveTurnId: null } && DesktopStatusProjection.Text(owner.Settings["resumeState"]) == "resumed";
        var sharedIdle = sharedContinuation && !SubagentProjection.IsSubagent(metadata) &&
            (NativeThreadReads.QuietRuntime(metadata, "idle") || NativeThreadReads.QuietRuntime(metadata, "notLoaded"));
        var stoppedOwner = phase == "idle" && idleOwner || phase is ("idle" or "unknown") && sharedIdle;
        var canContinue = stoppedOwner && ActivityProjection.InterruptedTurnId(turn) is not null ||
            phase is not ("running" or "waiting") && failure?.Kind == "usage_limit" &&
            (idleOwner || sharedIdle || sharedContinuation && !SubagentProjection.IsSubagent(metadata) && NativeThreadReads.QuietRuntime(metadata, "systemError"));
        var canEditMessages = sharedMessageEditing && NativeEditInput.SupportedThread(metadata) && !SubagentProjection.IsSubagent(metadata) &&
            NativeEditInput.Terminal(turn) && goal.GoalKnown && goal.Goal?.Status != "active" &&
            (NativeThreadReads.QuietRuntime(metadata, "idle") || NativeThreadReads.QuietRuntime(metadata, "notLoaded"));
        var value = new ActivitySnapshot(1, id, turnId, phase, projected.Items, projected.Truncated || more, LiveActivityProjection.Progress(rows), participants.Participants, participants.ParticipantsTruncated || more, goal.GoalKnown, goal.Goal, "", clock.GetUtcNow().ToUnixTimeMilliseconds())
        { Failure = failure, CanContinue = canContinue, CanEditMessages = canEditMessages };
        while (DataBytes(value) > 64000 && value.Items.Length > 0) value = value with { Items = value.Items[1..], Truncated = true };
        while (DataBytes(value) > 64000 && value.Participants.Length > 0) value = value with { Participants = value.Participants[1..], ParticipantsTruncated = true };
        context.Check(scope); return new(value with { Revision = Revision(Data(value)) }, NativeThreadReads.Guard(owner));
    }
    private static Dictionary<string, JsonElement> Data(ActivitySnapshot value) => JsonSerializer.SerializeToElement(value, ApiJson.Wire).EnumerateObject().Where(pair => pair.Name is not ("revision" or "observedAt")).ToDictionary(pair => pair.Name, pair => pair.Value);
    private static int DataBytes(ActivitySnapshot value) => NativeJson.Serialize(Data(value)).Length;
    private async Task<GoalObservation> Goal(string id, NativeReadScope scope, CancellationToken ct)
    {
        try { return GoalProjection.Project(id, await context.ReadAsync(scope, "thread/goal/get", new { threadId = id }, ct).ConfigureAwait(false)); }
        catch (OperationCanceledException) { throw; } catch (ApiFault error) when (error.Code == "source_changed") { throw; } catch { context.Check(scope); return new(false, null); }
    }
    public void Invalidate() => reads.Invalidate();
    public void Invalidate(string id) => reads.Invalidate(id);
    public ValueTask DisposeAsync() => reads.DisposeAsync();
}
