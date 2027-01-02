using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Queues;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeTurnRetry(NativeSourceContext context, INativeCommandOwner? ownerSource, Action<string, string>? invalidate = null,
    NativeSessionConnection? sharedSessions = null, IDesktopPendingQueue? desktopQueue = null) : ITurnRetrySource, IAsyncDisposable
{
    private const string ContinuationContext =
        "This empty turn was started to continue the previous run. Pick up the remaining work from the current conversation and workspace. " +
        "Continue the task unless it is complete or requires user input. This instruction applies to this continuation turn only.";

    private enum TurnAction { CapacityRetry, InterruptedContinuation, UsageLimitContinuation }
    private readonly NativeActionLifetime actions = new();
    public async Task<Func<Action, Task>> PrepareTurnRetryAsync(string id, string turnId, string epoch, CancellationToken ct)
    {
        if (sharedSessions is null) return await PrepareDesktopAsync(id, turnId, epoch, TurnAction.CapacityRetry, ct).ConfigureAwait(false);
        TurnRetry.Validate(id, turnId);
        var scope = context.Capture(epoch);
        var metadata = await NativeThreadReads.Metadata(context, scope, id, ct).ConfigureAwait(false);
        var owner = ownerSource is null ? null : await ownerSource.OwnerAsync(id, scope, metadata, ct).ConfigureAwait(false);
        context.Check(scope);
        return owner is null
            ? await PrepareSharedContinuationAsync(sharedSessions, id, turnId, epoch, ct, capacityRetry: true).ConfigureAwait(false)
            : await PrepareDesktopAsync(id, turnId, epoch, TurnAction.CapacityRetry, ct).ConfigureAwait(false);
    }

    public Task<Func<Action, Task>> PrepareTurnContinuationAsync(string id, string turnId, string epoch, CancellationToken ct) => sharedSessions is null
        ? PrepareDesktopAsync(id, turnId, epoch, TurnAction.InterruptedContinuation, ct)
        : PrepareSharedContinuationAsync(sharedSessions, id, turnId, epoch, ct);

    private Task<Func<Action, Task>> PrepareDesktopAsync(string id, string turnId, string epoch, TurnAction action, CancellationToken ct,
        UsageLimitQuotaReader? readQuota = null) => actions.Run(async owned =>
    {
        var commands = ownerSource ?? throw new ApiFault(501, "not_supported", "Retry is unavailable for this session.");
        TurnRetry.Validate(id, turnId); var scope = context.Capture(epoch);
        var metadata = await NativeThreadReads.Metadata(context, scope, id, owned).ConfigureAwait(false); SubagentProjection.RequireWritable(metadata);
        var owner = await commands.OwnerAsync(id, scope, metadata, owned).ConfigureAwait(false); context.Check(scope); NativeThreadReads.Guard(owner)!.Invoke();
        // Keep the original current-owner fallback without resuming a session.
        if (action == TurnAction.CapacityRetry && owner.ActiveTurnId is null && DesktopStatusProjection.Text(owner.Settings["resumeState"]) == "resumed")
            await LatestAsync(id, scope, owned).ConfigureAwait(false);
        await RequireTarget(owned).ConfigureAwait(false);
        return (Func<Action, Task>)(async check =>
        {
            bool dispatched = false;
            try
            {
                await actions.Run(async dispatchCt =>
                {
                    DesktopPendingObservation pending;
                    try { check(); await context.RequireAsync(scope, dispatchCt).ConfigureAwait(false); pending = await RequireTarget(dispatchCt).ConfigureAwait(false); check(); }
                    catch (Exception error) { throw PreDispatchRetry.From(error); }
                    invalidate?.Invoke(id, epoch); context.Check(scope); NativeThreadReads.Guard(owner)!.Invoke();
                    dispatched = true;
                    var request = action == TurnAction.CapacityRetry
                        ? new JsonObject { ["threadId"] = id, ["input"] = new JsonArray(), ["turnTrigger"] = "capacity_retry_manual" }
                        : ContinuationRequest(id, turnId);
                    try { await commands.StartAsync(owner, new JsonObject
                    {
                        ["turnStart"] = new JsonObject { ["request"] = request, ["context"] = new JsonObject { ["inheritThreadSettings"] = true } }
                    }, () => { try { check(); context.Check(scope); return pending.IsCurrent; } catch (ApiFault error) { throw PreDispatchRetry.From(error); } }, dispatchCt).ConfigureAwait(false); }
                    catch (ApiFault error) when (error.Code == "source_changed") { throw PreDispatchRetry.From(error); }
                    invalidate?.Invoke(id, epoch); return true;
                }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception error) when (!dispatched && error is not PreDispatchRetry) { throw PreDispatchRetry.From(error); }
        });
        async Task<DesktopPendingObservation> RequireTarget(CancellationToken token)
        {
            if (readQuota is not null)
            {
                await RequireUsageLimitQuotaAsync(scope, null, readQuota, token).ConfigureAwait(false);
                await RequireUsageLimitWorkSettledAsync(id, scope, token).ConfigureAwait(false);
            }
            var pending = await commands.FreshPendingAsync(id, token).ConfigureAwait(false); context.Check(scope);
            var idleOwner = pending.Owner == owner.Owner && pending.Requests.Count == 0 && !pending.TurnActive;
            if (action == TurnAction.UsageLimitContinuation)
            {
                var target = await RequireUsageLimitTargetAsync(id, turnId, scope, token).ConfigureAwait(false);
                var stopped = pending.Phase == "idle" || pending.Phase == "unknown" && NativeThreadReads.QuietRuntime(target, "systemError");
                if (!idleOwner || DesktopStatusProjection.Text(owner.Settings["resumeState"]) != "resumed" || !stopped)
                    throw UsageLimitWriterBusy();
            }
            else
            {
                var latest = await LatestAsync(id, scope, token).ConfigureAwait(false);
                var failure = ActivityProjection.Failure(latest);
                var matches = action == TurnAction.InterruptedContinuation
                    ? pending.Phase == "idle" && ActivityProjection.InterruptedTurnId(latest) == turnId
                    : pending.Phase is not ("running" or "unknown") && failure?.TurnId == turnId && failure.Kind == "capacity";
                if (!idleOwner || !matches)
                {
                    if (action == TurnAction.InterruptedContinuation) throw ContinuationStale();
                    throw new ApiFault(409, "turn_retry_stale", "This is no longer the current retryable failure. Refresh the chat.");
                }
            }
            if (!pending.IsCurrent) throw new ApiFault(409, "turn_retry_observation_changed", "The Desktop chat changed during retry preparation. Try again.", true);
            NativeThreadReads.Guard(owner)!.Invoke(); context.Check(scope); return pending;
        }
    }, ct);

    private static JsonObject ContinuationRequest(string id, string previousTurnId) => new()
    {
        ["threadId"] = id,
        ["input"] = new JsonArray(),
        // Native application context accompanies empty input without adding a user
        // message. Previously recorded context stays in the conversation.
        ["additionalContext"] = new JsonObject
        {
            ["codex-mobile/continue/" + previousTurnId] = new JsonObject { ["kind"] = "application", ["value"] = ContinuationContext }
        }
    };

    private async Task<JsonElement> LatestAsync(string id, NativeReadScope scope, CancellationToken ct, bool exact = false)
    {
        var result = await context.ReadAsync(scope, "thread/turns/list", new { threadId = id, limit = 1, sortDirection = "desc", itemsView = "summary" }, ct).ConfigureAwait(false);
        if (Bytes(result) > 1048576) throw new ApiFault(502, "source_budget_exceeded", "The latest turn exceeded its source budget.");
        var rows = NativeThreadReads.Rows(result, "source_invalid", "Codex supplied unavailable turn metadata.");
        if (exact && rows.Length > 1) throw new ApiFault(502, "source_invalid", "Codex did not confirm the exact latest turn.", true);
        return rows.FirstOrDefault();
    }

    private static ApiFault ContinuationStale() => new(409, "turn_continuation_stale", "The stopped turn is no longer the latest idle turn. Refresh the chat.");
    private static ApiFault CapacityStale() => new(409, "turn_retry_stale", "This is no longer the current retryable failure. Refresh the chat.");
    public ValueTask DisposeAsync() => actions.DisposeAsync();
}
