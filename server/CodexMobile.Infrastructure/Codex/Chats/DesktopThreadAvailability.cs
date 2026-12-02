using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Composer;

namespace CodexMobile.Infrastructure.Codex.Chats;

public interface IDesktopThreadAvailability
{
    Task<bool> AnnounceAsync(NativeReadScope scope, string threadId, Func<Task> admit, CancellationToken ct);
    Task<bool> ReconcileAsync(NativeReadScope scope, string threadId, CancellationToken ct);
}

internal sealed class DesktopAvailabilityNotDispatched(Exception inner)
    : Exception("Desktop availability publication failed before dispatch.", inner)
{ }

/// <summary>Publishes authoritative native availability to Desktop's existing sidebar observer.</summary>
public sealed class DesktopThreadAvailability(NativeSourceContext source, NativeSessionConnection sessions,
    IChatArchiveSource archive, DesktopIpcClient desktop) : IDesktopThreadAvailability
{
    private static ApiFault Unavailable() => new(503, "desktop_projects_unavailable", "The chat's current archive state could not be confirmed for Desktop synchronization.", true);

    public async Task<bool> AnnounceAsync(NativeReadScope scope, string threadId, Func<Task> admit, CancellationToken ct)
    {
        var wireAdmitted = false;
        try
        {
            using var hold = sessions.HoldOwnerMutation(threadId, scope);
            var archived = await archive.IsArchivedAsync(threadId, scope.Epoch, ct).ConfigureAwait(false);
            source.Check(scope);
            if (archived is null) throw Unavailable();
            if (archived == true) return false;
            await desktop.StartAsync(ct).ConfigureAwait(false);
            var connection = desktop.CaptureState();
            if (!connection.Available) throw Unavailable();
            await admit().ConfigureAwait(false);
            await desktop.PublishArchiveStateAsync(threadId, false, connection.Generation, ct, () =>
            {
                source.Check(scope);
                wireAdmitted = true;
            }).ConfigureAwait(false);

            return await ReconcileAsync(scope, threadId, ct).ConfigureAwait(false);
        }
        catch (Exception failure) when (!wireAdmitted)
        {
            throw new DesktopAvailabilityNotDispatched(failure);
        }
    }

    public async Task<bool> ReconcileAsync(NativeReadScope scope, string threadId, CancellationToken ct)
    {
        using var hold = sessions.HoldOwnerMutation(threadId, scope);
        var archived = await archive.IsArchivedAsync(threadId, scope.Epoch, ct).ConfigureAwait(false);
        source.Check(scope);
        if (archived is null) throw Unavailable();
        if (archived == false) return true;
        await desktop.StartAsync(ct).ConfigureAwait(false);
        var connection = desktop.CaptureState();
        if (!connection.Available) throw Unavailable();
        await desktop.PublishArchiveStateAsync(threadId, true, connection.Generation, ct,
            () => source.Check(scope)).ConfigureAwait(false);
        return false;
    }
}
