using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Observation;
using CodexMobile.Infrastructure.Codex.Subagents;
using CodexMobile.Infrastructure.Codex.Observation;
using static CodexMobile.Infrastructure.Codex.Composer.NativeMessageInput;

namespace CodexMobile.Infrastructure.Codex.Composer;

public interface INativeStopOwner : INativeMessageOwner
{
    Task InterruptAsync(DesktopOwnerObservation owner, JsonObject parameters, Action verify, CancellationToken ct);
}
public sealed partial class NativeMessages
{
    public Task<bool> QueueReadyAsync(string id, string epoch, CancellationToken ct) => actions.Run(async owned =>
    {
        QuestionQuery.Validate(id); var scope = source.Capture(epoch); await source.RequireAsync(scope, owned).ConfigureAwait(false);
        var thread = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false); SubagentProjection.RequireWritable(thread);
        var owner = await CurrentOwner(id, scope, thread, owned).ConfigureAwait(false);
        if (owner is null) return SessionThreadObservations.Phase(thread) == "idle";
        return await DesktopIdle(id, scope, owned).ConfigureAwait(false);
    }, ct);
    public Task<bool> StopAsync(string id, CommandContext authority, CancellationToken ct) => actions.Run(async owned =>
    {
        var original = authority; authority = authority with { Admit = async () => { actions.RequireOpen(); await original.Admit().ConfigureAwait(false); actions.RequireOpen(); }, Check = () => { actions.RequireOpen(); original.Check(); } };
        QuestionQuery.Validate(id); var scope = source.Capture(authority.Epoch); await Admit(scope, authority, owned).ConfigureAwait(false);
        var thread = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false); SubagentProjection.RequireWritable(thread);
        void Verify() { actions.RequireOpen(); owned.ThrowIfCancellationRequested(); source.Check(scope); authority.RequireDispatch(); }
        try
        {
            var nativeActive = preferLoadedSession && SessionThreadObservations.Phase(thread) is "running" or "waiting";
            var (owner, fallback) = nativeActive
                ? ((DesktopOwnerObservation?)null, await sessions.HoldAsync(id, scope, owned).ConfigureAwait(false))
                : await NativeOwnerRouting.HoldForMutationAsync(source, observations, owners, sessions, id, scope, thread, authority, owned).ConfigureAwait(false);
            using var hold = fallback;
            if (owner is not null)
            {
                if (string.IsNullOrEmpty(owner.ActiveTurnId)) throw new ApiFault(409, "no_active_turn", "There is no observed active turn to stop. Refresh the chat.");
                if (owners is not INativeStopOwner stopper) throw new ApiFault(501, "not_supported", "Stopping is not supported by this backend.");
                await Admit(scope, authority, owned).ConfigureAwait(false); NativeThreadReads.Guard(owner)!();
                await stopper.InterruptAsync(owner, new() { ["conversationId"] = id, ["mode"] = "user-stop", ["expectedTurnId"] = owner.ActiveTurnId }, Verify, owned).ConfigureAwait(false);
            }
            else
            {
                if (!nativeActive) await sessions.PrepareAsync(id, scope, authority, owned).ConfigureAwait(false);
                var session = await sessions.ReadAsync(id, scope, owned).ConfigureAwait(false);
                if (session.TurnId is null) throw new ApiFault(409, "no_active_turn", "There is no active turn to stop.");
                await Admit(scope, authority, owned).ConfigureAwait(false); await source.CommandAsync(scope, NativeCommand.InterruptTurn, new { threadId = id, turnId = session.TurnId }, Verify, owned).ConfigureAwait(false);
            }
            return true;
        }
        finally { invalidate?.Invoke(id, scope.Epoch); }
    }, ct);
}
