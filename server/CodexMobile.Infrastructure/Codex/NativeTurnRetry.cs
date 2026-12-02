using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex;

public sealed class NativeTurnRetry(NativeSourceContext context, INativeCommandOwner ownerSource, Action<string, string>? invalidate = null) : ITurnRetrySource, IAsyncDisposable
{
    private readonly NativeActionLifetime actions = new();
    public Task<Func<Action, Task>> PrepareTurnRetryAsync(string id, string turnId, string epoch, CancellationToken ct) => actions.Run(async owned =>
    {
        TurnRetry.Validate(id, turnId); var scope = context.Capture(epoch);
        var metadata = await NativeThreadReads.Metadata(context, scope, id, owned).ConfigureAwait(false); SubagentProjection.RequireWritable(metadata);
        var owner = await ownerSource.OwnerAsync(id, scope, metadata, owned).ConfigureAwait(false); context.Check(scope); NativeThreadReads.Guard(owner)!.Invoke();
        // Keep the original current-owner fallback without resuming a session.
        if (owner.ActiveTurnId is null && DesktopStatusProjection.Text(owner.Settings["resumeState"]) == "resumed")
            await Latest(owned).ConfigureAwait(false);
        await RequireFailure(owned).ConfigureAwait(false);
        return (Func<Action, Task>)(async check =>
        {
            bool dispatched = false;
            try
            {
                await actions.Run(async dispatchCt =>
                {
                    DesktopPendingObservation pending;
                    try { check(); await context.RequireAsync(scope, dispatchCt).ConfigureAwait(false); pending = await RequireFailure(dispatchCt).ConfigureAwait(false); check(); }
                    catch (Exception error) { throw PreDispatchRetry.From(error); }
                    invalidate?.Invoke(id, epoch); context.Check(scope); NativeThreadReads.Guard(owner)!.Invoke();
                    dispatched = true;
                    try { await ownerSource.StartAsync(owner, new JsonObject
                    {
                        ["turnStart"] = new JsonObject { ["request"] = new JsonObject { ["threadId"] = id, ["input"] = new JsonArray(), ["turnTrigger"] = "capacity_retry_manual" }, ["context"] = new JsonObject { ["inheritThreadSettings"] = true } }
                    }, () => { try { check(); context.Check(scope); return pending.IsCurrent; } catch (ApiFault error) { throw PreDispatchRetry.From(error); } }, dispatchCt).ConfigureAwait(false); }
                    catch (ApiFault error) when (error.Code == "source_changed") { throw PreDispatchRetry.From(error); }
                    invalidate?.Invoke(id, epoch); return true;
                }, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception error) when (!dispatched && error is not PreDispatchRetry) { throw PreDispatchRetry.From(error); }
        });
        async Task<JsonElement> Latest(CancellationToken token)
        {
            var result = await context.ReadAsync(scope, "thread/turns/list", new { threadId = id, limit = 1, sortDirection = "desc", itemsView = "summary" }, token).ConfigureAwait(false);
            if (Bytes(result) > 1048576) throw new ApiFault(502, "source_budget_exceeded", "The latest turn exceeded its source budget.");
            return NativeThreadReads.Rows(result, "source_invalid", "Codex supplied unavailable turn metadata.").FirstOrDefault();
        }
        async Task<DesktopPendingObservation> RequireFailure(CancellationToken token)
        {
            var pending = await ownerSource.FreshPendingAsync(id, token).ConfigureAwait(false); context.Check(scope);
            var failure = ActivityProjection.Failure(await Latest(token).ConfigureAwait(false));
            if (pending.Owner != owner.Owner || pending.Requests.Count != 0 || pending.TurnActive || pending.Phase is "running" or "unknown" || failure?.TurnId != turnId || failure.Kind != "capacity")
                throw new ApiFault(409, "turn_retry_stale", "This is no longer the current retryable failure. Refresh the chat.");
            if (!pending.IsCurrent) throw new ApiFault(409, "turn_retry_observation_changed", "The Desktop chat changed during retry preparation. Try again.", true);
            NativeThreadReads.Guard(owner)!.Invoke(); context.Check(scope); return pending;
        }
    }, ct);
    public ValueTask DisposeAsync() => actions.DisposeAsync();
}
