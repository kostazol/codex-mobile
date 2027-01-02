using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeTurnRetry
{
    private Task<Func<Action, Task>> PrepareSharedContinuationAsync(NativeSessionConnection sessions, string id, string turnId, string epoch, CancellationToken ct,
        UsageLimitQuotaReader? readQuota = null, bool manualUsageLimit = false, bool capacityRetry = false) => actions.Run(async owned =>
    {
        TurnRetry.Validate(id, turnId);
        var scope = context.Capture(epoch);
        await RequireCurrent(owned).ConfigureAwait(false);
        return (Func<Action, Task>)(async check =>
        {
            var dispatched = false;
            try
            {
                await actions.Run(async dispatchCt =>
                {
                    using var hold = sessions.HoldContinuation(id, scope);
                    check();
                    await context.RequireAsync(scope, dispatchCt).ConfigureAwait(false);
                    var loaded = await RequireCurrent(dispatchCt).ConfigureAwait(false);
                    if (!loaded)
                    {
                        check();
                        // Resume can acquire only this idle thread's writer. An
                        // ordinary Desktop writer collision keeps the watch waiting.
                        var authority = new CommandContext(epoch, "", () => { check(); return Task.CompletedTask; }, check);
                        try { await sessions.PrepareAsync(id, scope, authority, dispatchCt).ConfigureAwait(false); }
                        catch (ApiFault error) when (error.Code == "session_in_use") { throw UsageLimitWriterBusy(); }
                        if (!await RequireCurrent(dispatchCt).ConfigureAwait(false)) throw UsageLimitWriterBusy();
                    }
                    check();
                    invalidate?.Invoke(id, epoch);

                    // This path uses the already loaded writer, with its current settings and no new user input.
                    dispatched = true;
                    var result = await context.CommandAsync(scope, NativeCommand.StartTurn, ContinuationRequest(id, turnId),
                        check, dispatchCt, PreDispatchRetry.From).ConfigureAwait(false);
                    if (Text(Field(Field(result, "turn"), "id")) is null)
                        throw new ApiFault(504, "command_outcome_unknown", "The server did not confirm continuation. Refresh the chat.");
                    invalidate?.Invoke(id, epoch);
                    return true;
                }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception error) when (!dispatched && error is not PreDispatchRetry) { throw PreDispatchRetry.From(error); }
        });

        async Task<bool> RequireCurrent(CancellationToken token)
        {
            if (capacityRetry)
            {
                var currentThread = await NativeThreadReads.Metadata(context, scope, id, token).ConfigureAwait(false);
                SubagentProjection.RequireWritable(currentThread);
                if (ownerSource is not null && await ownerSource.OwnerAsync(id, scope, currentThread, token).ConfigureAwait(false) is not null)
                    throw CapacityStale();
                var runtime = await RequireUsageLimitRuntimeAsync(id, currentThread, scope, token).ConfigureAwait(false);
                var failure = ActivityProjection.Failure(await LatestAsync(id, scope, token, exact: true).ConfigureAwait(false));
                if (failure?.Kind != "capacity" || failure.TurnId != turnId) throw CapacityStale();
                await RequireUsageLimitWorkSettledAsync(id, scope, token).ConfigureAwait(false);
                failure = ActivityProjection.Failure(await LatestAsync(id, scope, token, exact: true).ConfigureAwait(false));
                if (failure?.Kind != "capacity" || failure.TurnId != turnId) throw CapacityStale();
                return runtime != "notLoaded";
            }
            if (readQuota is not null || manualUsageLimit)
            {
                var target = await RequireUsageLimitTargetAsync(id, turnId, scope, token).ConfigureAwait(false);
                var runtime = await RequireUsageLimitRuntimeAsync(id, target, scope, token).ConfigureAwait(false);
                var loaded = runtime != "notLoaded";
                if (readQuota is not null)
                    await RequireUsageLimitQuotaAsync(scope, loaded ? id : null, readQuota, token).ConfigureAwait(false);
                await RequireUsageLimitWorkSettledAsync(id, scope, token).ConfigureAwait(false);
                target = await RequireUsageLimitTargetAsync(id, turnId, scope, token).ConfigureAwait(false);
                if (!NativeThreadReads.QuietRuntime(target, runtime)) throw UsageLimitWriterBusy();
                if (runtime == "systemError") await RequireUsageLimitRuntimeAsync(id, target, scope, token).ConfigureAwait(false);
                return loaded;
            }
            var thread = await NativeThreadReads.Metadata(context, scope, id, token).ConfigureAwait(false);
            SubagentProjection.RequireWritable(thread);
            var ready = NativeThreadReads.QuietRuntime(thread, "idle");
            if ((!ready && !NativeThreadReads.QuietRuntime(thread, "notLoaded")) ||
                ActivityProjection.InterruptedTurnId(await LatestAsync(id, scope, token).ConfigureAwait(false)) != turnId)
                throw ContinuationStale();
            if (!ready) await RequireUsageLimitWorkSettledAsync(id, scope, token).ConfigureAwait(false);
            return ready;
        }
    }, ct);
}
