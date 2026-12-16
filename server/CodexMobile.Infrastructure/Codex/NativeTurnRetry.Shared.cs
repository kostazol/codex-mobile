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
    private Task<Func<Action, Task>> PrepareSharedContinuationAsync(NativeSessionConnection sessions, string id, string turnId, string epoch, CancellationToken ct) => actions.Run(async owned =>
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
                    await RequireCurrent(dispatchCt).ConfigureAwait(false);
                    check();
                    invalidate?.Invoke(id, epoch);

                    // This path uses the already loaded writer, with its current settings and no new user input.
                    dispatched = true;
                    var result = await context.CommandAsync(scope, NativeCommand.StartTurn, new { threadId = id, input = Array.Empty<object>() },
                        check, dispatchCt, PreDispatchRetry.From).ConfigureAwait(false);
                    if (Text(Field(Field(result, "turn"), "id")) is null)
                        throw new ApiFault(504, "command_outcome_unknown", "The server did not confirm continuation. Refresh the chat.");
                    invalidate?.Invoke(id, epoch);
                    return true;
                }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception error) when (!dispatched && error is not PreDispatchRetry) { throw PreDispatchRetry.From(error); }
        });

        async Task RequireCurrent(CancellationToken token)
        {
            var thread = await NativeThreadReads.Metadata(context, scope, id, token).ConfigureAwait(false);
            SubagentProjection.RequireWritable(thread);
            if (!NativeThreadReads.QuietRuntime(thread, "idle") || ActivityProjection.InterruptedTurnId(await LatestAsync(id, scope, token).ConfigureAwait(false)) != turnId)
                throw ContinuationStale();
        }
    }, ct);
}
