using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Observation;
using CodexMobile.Infrastructure.Codex.Observation;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;
using static CodexMobile.Infrastructure.Codex.Composer.NativeMessageInput;

namespace CodexMobile.Infrastructure.Codex.Composer;

/// <summary>Shared read-only owner/active-turn decision for message and queue commands.</summary>
internal static class NativeOwnerRouting
{
    internal static async Task<(DesktopOwnerObservation? Owner, IDisposable? Hold)> HoldForMutationAsync(
        NativeSourceContext source, IThreadObservations observations, INativeMessageOwner? owners,
        NativeSessionConnection sessions, string id, NativeReadScope scope, JsonElement thread, CommandContext authority, CancellationToken ct)
    {
        var (owner, hold, _) = await HoldAsync(source, observations, owners, sessions, id, scope, thread, authority, false, ct).ConfigureAwait(false);
        return (owner, hold);
    }

    internal static async Task<(DesktopOwnerObservation? Owner, IDisposable? Hold, bool SharedDesktopQueue)> HoldAsync(
        NativeSourceContext source, IThreadObservations observations, INativeMessageOwner? owners,
        NativeSessionConnection sessions, string id, NativeReadScope scope, JsonElement thread, CommandContext authority,
        bool allowSharedDesktopQueue, CancellationToken ct)
    {
        try { return await HoldFallbackAsync(source, observations, owners, sessions, id, scope, thread, allowSharedDesktopQueue, ct).ConfigureAwait(false); }
        catch (ApiFault failure) when (failure.Code == "desktop_incompatible" && failure.RequiredAction == "adapt_pc_server")
        {
            // Only initial owner acquisition is wrapped. A later failure after
            // settings, queue or turn admission must retain outcome uncertainty.
            source.Check(scope); authority.Check();
            throw new ApiFault(422, failure.Code, failure.Message + " No command was sent. Your draft has been kept.", false, failure)
            { RequiredAction = failure.RequiredAction };
        }
    }

    internal static async Task<(DesktopOwnerObservation? Owner, IDisposable? Hold, bool SharedDesktopQueue)> HoldFallbackAsync(
        NativeSourceContext source, IThreadObservations observations, INativeMessageOwner? owners,
        NativeSessionConnection sessions, string id, NativeReadScope scope, JsonElement thread, bool allowSharedDesktopQueue, CancellationToken ct)
    {
        var owner = await ReadAsync(source, observations, owners, id, scope, thread, ct).ConfigureAwait(false);
        if (owner is not null) return HoldOwner(owner);

        if (owners is not null && await owners.ExternalPhaseAsync(id, scope, thread, null, ct).ConfigureAwait(false) is not null)
        {
            if (!allowSharedDesktopQueue) throw DesktopCompatibilityFault.ExternalOwner();
            return (null, sessions.HoldOwnerMutation(id, scope), true);
        }

        var hold = await sessions.HoldAsync(id, scope, ct).ConfigureAwait(false);
        if (hold is null || owners is null) return (null, hold, false);
        try
        {
            // Desktop may have resumed the chat while native release was settling.
            owner = await ReadAsync(source, observations, owners, id, scope, thread, ct).ConfigureAwait(false);
            if (owner is null)
            {
                var current = await NativeThreadReads.Metadata(source, scope, id, ct).ConfigureAwait(false);
                var separate = await owners.ExternalPhaseAsync(id, scope, current, null, ct).ConfigureAwait(false) is not null;
                if (separate && !allowSharedDesktopQueue)
                    throw DesktopCompatibilityFault.ExternalOwner();
                return (null, hold, separate);
            }
        }
        catch
        {
            hold.Dispose();
            throw;
        }
        hold.Dispose();
        return HoldOwner(owner);

        (DesktopOwnerObservation Owner, IDisposable Hold, bool SharedDesktopQueue) HoldOwner(DesktopOwnerObservation captured)
        {
            var admission = sessions.HoldOwnerMutation(id, scope);
            try
            {
                NativeThreadReads.Guard(captured)!.Invoke(); source.Check(scope);
                return (captured, admission, false);
            }
            catch { admission.Dispose(); throw; }
        }
    }

    internal static async Task<DesktopOwnerObservation?> ReadAsync(NativeSourceContext source, IThreadObservations observations,
        INativeMessageOwner? owners, string id, NativeReadScope scope, JsonElement thread, CancellationToken ct)
    {
        var owner = owners is null ? null : await owners.OwnerAsync(id, scope, thread, ct).ConfigureAwait(false);
        if (owner is null) return null; NativeThreadReads.Guard(owner)!(); source.Check(scope);
        if (!string.IsNullOrEmpty(owner.ActiveTurnId) || Text(owner.Settings, "resumeState") != "resumed") return owner;
        var latest = await source.ReadAsync(scope, "thread/turns/list", new { threadId = id, limit = 1, sortDirection = "desc", itemsView = "summary" }, ct).ConfigureAwait(false);
        var data = Field(latest, "data"); var turn = data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0 ? data[0] : default;
        var phase = observations.Observed().FirstOrDefault(value => value.Id == id)?.Phase;
        var status = Text(Field(turn, "status")); var turnId = Text(Field(turn, "id"));
        NativeThreadReads.Guard(owner)!();
        return turnId is not null && (status == "inProgress" || phase is "running" or "waiting" && status != "failed")
            ? new(owner.ThreadId, owner.Owner, owner.Settings, owner.Mode, turnId, owner.Generation, () => owner.IsCurrent, owner.StreamVersion, () => owner.IsQueueProtocolCurrent) : owner;
    }
}
