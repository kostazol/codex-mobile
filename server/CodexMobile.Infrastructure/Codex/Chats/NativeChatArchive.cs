using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Queues;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Chats;

/// <summary>Native archive with affirmative catalog evidence and no writer takeover.</summary>
public sealed class NativeChatArchive(NativeSourceContext source, NativeSessionConnection sessions,
    DesktopIpcClient desktop, IDesktopPendingQueue pending, Action<string>? invalidate = null, bool ownsDesktop = false,
    IThreadObservations? observations = null, INativeOwnerAccess? desktopOwners = null,
    IDesktopArchiveTools? desktopArchive = null, IDesktopThreadActivityTool? desktopActivity = null,
    Func<bool>? useSharedDesktop = null, Action<string, string>? forgetMembership = null) : IChatArchiveSource, IAsyncDisposable
{
    private readonly NativeActionLifetime actions = new();
    private sealed record Readiness(bool Archived, DesktopConnectionState Connection,
        DesktopOwnerObservation? Owner = null, DesktopPendingObservation? Pending = null, string? TurnId = null,
        bool ExternalDesktop = false)
    {
        public bool UsesDesktop => Owner is not null || ExternalDesktop;
    }
    private static ApiFault Unavailable() => new(503, "archive_state_unavailable", "The complete chat state could not be verified. Refresh before archiving.", true);
    private static ApiFault Busy() => new(409, "archive_busy", "The chat has active work, input or queued messages. Wait for it to settle before archiving.", true);
    private static ApiFault ReleasePending() => new(409, "archive_release_pending", "The chat is idle; its existing native writer is being released. Retry after the normal unload delay.", true);
    private static ApiFault Unknown() => new(504, "command_outcome_unknown", "Archive could not be confirmed. Refresh the chat list before trying again.");
    private async Task Admit(NativeReadScope scope, CommandContext authority, CancellationToken ct)
    { actions.RequireOpen(); await source.RequireAsync(scope, ct).ConfigureAwait(false); await authority.Admit().ConfigureAwait(false); actions.RequireOpen(); source.Check(scope); authority.Check(); }

    private async Task<(DesktopConnectionState Connection, string? Owner)> DiscoverOwner(string id, NativeReadScope scope, CancellationToken ct)
    {
        try { await desktop.StartAsync(ct).ConfigureAwait(false); }
        catch (ApiFault error) when (error.Code == "desktop_unavailable" && desktopActivity is not null && desktopArchive is not null)
        {
            source.Check(scope);
            var unavailable = desktop.CaptureState();
            if (unavailable.Available) throw ApiFault.SourceChanged();
            // A failed connection can only lead to affirmative app-tools admission.
            return (unavailable, null);
        }
        var connection = desktop.CaptureState();
        if (!connection.Available) throw Unavailable();
        var response = await desktop.RequestAsync(DesktopOperation.DiscoverOwner, new { hostId = "local", conversationId = id }, null, ct, connection.Generation).ConfigureAwait(false);
        source.Check(scope); RequireDesktop(connection);
        if (DesktopStatusProjection.Text(response["resultType"]) == "success"
            && DesktopStatusProjection.Text(response["handledByClientId"]) is { Length: > 0 and <= 2048 } owner)
            return (connection, owner);
        if (DesktopStatusProjection.Text(response["type"]) != "response"
            || DesktopStatusProjection.Text(response["resultType"]) != "error"
            || DesktopStatusProjection.Text(response["error"]) != "no-client-found"
            || response["handledByClientId"] is not null || response["result"] is not null || response["method"] is not null)
            throw Unavailable();
        return (connection, null);
    }
    private void RequireDesktop(DesktopConnectionState expected)
    { if (desktop.CaptureState() != expected) throw ApiFault.SourceChanged(); }

    private void RequireSharedDesktop()
    { if (useSharedDesktop?.Invoke() != true) throw ApiFault.SourceChanged(); }

    private async Task<Readiness> ReadDesktopOwner(string id, NativeReadScope scope,
        DesktopConnectionState connection, string expectedOwner, string? turnId, CancellationToken ct)
    {
        if (desktopOwners is null || desktopArchive is null)
            throw new ApiFault(409, "archive_unavailable", "The PC server cannot archive through this Desktop connection.", true);
        var thread = await Metadata(id, scope, ct).ConfigureAwait(false);
        var owner = await desktopOwners.OwnerAsync(id, scope, thread, ct).ConfigureAwait(false);
        var inputs = await desktopOwners.FreshPendingAsync(id, ct).ConfigureAwait(false);
        source.Check(scope); RequireDesktop(connection);
        if (owner.ThreadId != id || owner.Owner != expectedOwner || owner.Generation != connection.Generation
            || inputs.Owner != expectedOwner || !owner.IsCurrent || !inputs.IsCurrent)
            throw ApiFault.SourceChanged();
        if (inputs.Phase == "unknown") throw Unavailable();
        if (owner.ActiveTurnId is not null || inputs.TurnActive || inputs.Phase != "idle" || inputs.Requests.Count != 0)
            throw Busy();
        return new(false, connection, owner, inputs, turnId);
    }

    private void RequireCurrentOwner(Readiness ready)
    {
        RequireDesktop(ready.Connection);
        if (ready.Owner is not { IsCurrent: true } owner || ready.Pending is not { IsCurrent: true } inputs
            || inputs.Owner != owner.Owner || inputs.TurnActive || inputs.Phase != "idle"
            || inputs.Requests.Count != 0 || owner.ActiveTurnId is not null)
            throw ApiFault.SourceChanged();
    }
    private void ForgetArchived(string id, NativeReadScope scope)
    {
        // This follows affirmative archived-and-not-visible catalog proof.
        // Failed cache invalidation cannot undo an acknowledged archive.
        try { observations?.Unwatch(id, scope.Version); invalidate?.Invoke(scope.Epoch); } catch { }
        try { forgetMembership?.Invoke(scope.Epoch, id); } catch { }
    }

    private async Task<JsonElement> Metadata(string id, NativeReadScope scope, CancellationToken ct)
    {
        var thread = await NativeThreadReads.Metadata(source, scope, id, ct).ConfigureAwait(false);
        if (Field(thread, "ephemeral").ValueKind != JsonValueKind.False
            || Text(Field(thread, "cwd")) is not { } cwd || !Path.IsPathFullyQualified(cwd)) throw Unavailable();
        return thread;
    }
    private static string Runtime(JsonElement thread)
    {
        var status = Field(thread, "status"); var flags = Field(status, "activeFlags");
        if (flags.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            && (flags.ValueKind != JsonValueKind.Array || flags.GetArrayLength() != 0)) throw Busy();
        return Text(Field(status, "type")) switch { "idle" => "idle", "notLoaded" => "notLoaded", "active" or "waiting" => throw Busy(), _ => throw Unavailable() };
    }

    private async Task<bool> Listed(string id, string cwd, string? provider, bool archived, NativeReadScope scope, CancellationToken ct)
    {
        // Native thread/list can omit a provider's rows when no selector is supplied.
        // The provider comes from this exact thread's native metadata, not the phone.
        object parameters = provider is { Length: > 0 } ? new
        {
            archived, cwd, limit = 100, includedThreadIds = new[] { id }, modelProviders = new[] { provider },
            currentAccountOnly = scope.LimitCatalogToCurrentAccount, useStateDbOnly = true
        } : new
        {
            archived, cwd, limit = 100, includedThreadIds = new[] { id },
            currentAccountOnly = scope.LimitCatalogToCurrentAccount, useStateDbOnly = true
        };
        var result = await source.ReadAsync(scope, "thread/list", parameters, ct).ConfigureAwait(false);
        var data = Field(result, "data");
        if (Bytes(result) > 4 * 1024 * 1024 || data.ValueKind != JsonValueKind.Array ||
            data.GetArrayLength() > 1 || Field(result, "nextCursor").ValueKind != JsonValueKind.Null)
            throw Unavailable();
        if (data.GetArrayLength() == 0) return false;
        if (Text(Field(data[0], "id")) != id || Text(Field(data[0], "cwd")) != cwd) throw Unavailable();
        return true;
    }
    private async Task<bool?> ArchiveState(string id, NativeReadScope scope, CancellationToken ct)
    {
        var thread = await Metadata(id, scope, ct).ConfigureAwait(false); var cwd = Text(Field(thread, "cwd"))!;
        var provider = Text(Field(thread, "modelProvider"));
        if (provider is { Length: > 128 }) throw Unavailable();
        var archived = await Listed(id, cwd, provider, true, scope, ct).ConfigureAwait(false);
        var visible = await Listed(id, cwd, provider, false, scope, ct).ConfigureAwait(false);
        return archived != visible ? archived : null;
    }

    private async Task<Readiness> Ready(string id, NativeReadScope scope, CommandContext authority, bool shared, CancellationToken ct)
    {
        if (!Identifier(id)) throw ApiFault.InvalidRequest();
        if (shared) RequireSharedDesktop();
        await Admit(scope, authority, ct).ConfigureAwait(false);
        var state = await ArchiveState(id, scope, ct).ConfigureAwait(false);
        if (state is null) throw Unavailable();
        if (state == true) return new(true, default);
        (DesktopConnectionState Connection, string? Owner) discovered = shared ? default : await DiscoverOwner(id, scope, ct).ConfigureAwait(false);
        Readiness? owner = discovered.Owner is { } expectedOwner
            ? await ReadDesktopOwner(id, scope, discovered.Connection, expectedOwner, null, ct).ConfigureAwait(false)
            : null;
        Runtime(await Metadata(id, scope, ct).ConfigureAwait(false));
        var turns = await source.ReadAsync(scope, "thread/turns/list", new { threadId = id, limit = 1, sortDirection = "desc", itemsView = "summary" }, ct).ConfigureAwait(false);
        var data = Field(turns, "data");
        if (Bytes(turns) > 4 * 1024 * 1024 || data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > 1) throw Unavailable();
        string? turnId = null;
        if (data.GetArrayLength() == 1)
        {
            if (Text(Field(data[0], "id")) is not { } turn || !Identifier(turn)) throw Unavailable();
            turnId = turn;
            if (Text(Field(data[0], "status")) is "inProgress") throw Busy();
            if (Text(Field(data[0], "status")) is not ("completed" or "failed" or "interrupted")) throw Unavailable();
        }
        else if (Field(turns, "nextCursor").ValueKind != JsonValueKind.Null) throw Unavailable();
        var queue = await source.ReadAsync(scope, "thread/queue/list", new { threadId = id, limit = 20 }, ct).ConfigureAwait(false);
        if (Field(queue, "nextCursor").ValueKind != JsonValueKind.Null) throw Unavailable();
        if (NativeQueueProjection.Source(queue).Length != 0) throw Busy();
        var local = await pending.ReadAsync(id, ct).ConfigureAwait(false); DesktopPendingQueue.Validate(local);
        if (local.GetArrayLength() != 0) throw Busy();
        var goal = GoalProjection.Project(id, await source.ReadAsync(scope, "thread/goal/get", new { threadId = id }, ct).ConfigureAwait(false));
        if (!goal.GoalKnown) throw Unavailable(); if (goal.Goal?.Status == "active") throw Busy();
        await Admit(scope, authority, ct).ConfigureAwait(false);
        if (shared) return await ReadyWithoutFollower(id, scope, authority, default, turnId, shared, ct).ConfigureAwait(false);
        RequireDesktop(discovered.Connection);
        var current = await DiscoverOwner(id, scope, ct).ConfigureAwait(false);
        if (!discovered.Connection.Available || !current.Connection.Available)
        {
            if (current.Connection != discovered.Connection) throw ApiFault.SourceChanged();
            return await ReadyWithoutFollower(id, scope, authority, current.Connection, turnId, shared, ct).ConfigureAwait(false);
        }
        if (owner is not null)
        {
            if (current.Owner != owner.Owner!.Owner || current.Connection != owner.Connection || turnId is null)
                throw ApiFault.SourceChanged();
            return await ReadDesktopOwner(id, scope, current.Connection, current.Owner, turnId, ct).ConfigureAwait(false);
        }
        if (current.Owner is not null)
            throw new ApiFault(409, "archive_unavailable", "Desktop acquired this chat while archive was being checked. Refresh before archiving.", true);
        if (Runtime(await Metadata(id, scope, ct).ConfigureAwait(false)) != "notLoaded")
        {
            await sessions.RequestReleaseAsync(id, scope, ct).ConfigureAwait(false);
            throw ReleasePending();
        }
        return new(false, current.Connection);
    }

    private async Task<Readiness> ReadyWithoutFollower(string id, NativeReadScope scope, CommandContext authority,
        DesktopConnectionState connection, string? turnId, bool shared, CancellationToken ct)
    {
        if (shared) RequireSharedDesktop();
        var runtime = Runtime(await Metadata(id, scope, ct).ConfigureAwait(false));
        if (!shared && runtime == "idle" && await sessions.RequestReleaseAsync(id, scope, ct).ConfigureAwait(false)) throw ReleasePending();
        if (turnId is null || !shared && runtime != "notLoaded" || desktopActivity is null || desktopArchive is null) throw Unavailable();
        var phase = await desktopActivity.ArchivePhaseAsync(id, turnId, ct).ConfigureAwait(false);
        source.Check(scope); authority.Check();
        if (shared) RequireSharedDesktop(); else RequireDesktop(connection);
        if (phase is "running" or "waiting") throw Busy();
        // App Server archive can shut down a loaded thread. The idle Desktop owner
        // handles a loaded archive, and inconsistent runtime views fail closed.
        if (shared)
        {
            if (phase != runtime) throw Unavailable();
            if (Runtime(await Metadata(id, scope, ct).ConfigureAwait(false)) != runtime) throw ApiFault.SourceChanged();
            RequireSharedDesktop(); authority.Check();
        }
        if (phase == "idle") return new(false, connection, TurnId: turnId, ExternalDesktop: true);
        if (phase == "notLoaded") return new(false, connection, TurnId: turnId);
        throw Unavailable();
    }

    public Task EnsureArchiveReadyAsync(string id, CommandContext authority, CancellationToken ct) => actions.Run(async owned =>
    {
        var scope = source.Capture(authority.Epoch); using var exclusive = sessions.HoldArchive(id, scope);
        await Ready(id, scope, authority, useSharedDesktop?.Invoke() == true, owned).ConfigureAwait(false); return true;
    }, ct);

    public Task ArchiveThreadAsync(string id, CommandContext authority, CancellationToken ct) => actions.Run(async owned =>
    {
        var scope = source.Capture(authority.Epoch); using var exclusive = sessions.HoldArchive(id, scope);
        var shared = useSharedDesktop?.Invoke() == true;
        var ready = await Ready(id, scope, authority, shared, owned).ConfigureAwait(false);
        if (ready.Archived) { ForgetArchived(id, scope); return true; }
        await Admit(scope, authority, owned).ConfigureAwait(false); var dispatched = false; var acknowledged = false;
        void Verify()
        {
            actions.RequireOpen(); source.Check(scope); authority.RequireDispatch();
            if (shared) RequireSharedDesktop(); else RequireDesktop(ready.Connection);
            if (ready.Owner is not null) RequireCurrentOwner(ready);
            dispatched = true;
        }
        try
        {
            if (ready.UsesDesktop)
            {
                await desktopArchive!.ArchiveAsync(id, ready.TurnId!, Guid.NewGuid().ToString(), async () =>
                {
                    var final = await Ready(id, scope, authority, shared, owned).ConfigureAwait(false);
                    if (final.Archived || final.ExternalDesktop != ready.ExternalDesktop || final.Owner?.Owner != ready.Owner?.Owner
                        || final.Connection != ready.Connection || final.TurnId != ready.TurnId)
                        throw ApiFault.SourceChanged();
                    ready = final;
                    await Admit(scope, authority, owned).ConfigureAwait(false);
                    Verify();
                }, owned).ConfigureAwait(false);
            }
            else
            {
                if (!ready.Connection.Available)
                {
                    var final = await Ready(id, scope, authority, shared, owned).ConfigureAwait(false);
                    if (final.Archived) { ForgetArchived(id, scope); return true; }
                    if (final.UsesDesktop || final.Connection != ready.Connection || final.TurnId != ready.TurnId)
                        throw ApiFault.SourceChanged();
                    await Admit(scope, authority, owned).ConfigureAwait(false);
                }
                await source.CommandAsync(scope, NativeCommand.ArchiveThread, new { threadId = id }, Verify, owned).ConfigureAwait(false);
            }
            acknowledged = true;
            if (await ArchiveState(id, scope, owned).ConfigureAwait(false) != true) throw Unknown();
            ForgetArchived(id, scope);
            return true;
        }
        catch (ApiFault) when (!dispatched) { throw; }
        catch (DesktopCompatibilityFault) { throw; }
        catch (ApiFault error) when (!acknowledged && error.Code == "archive_unavailable") { throw; }
        catch (ApiFault error) when (!acknowledged && error.Code is "session_in_use" or "command_rejected")
        { throw new ApiFault(409, "archive_unavailable", "The current native writer refused archive. Retry after its writer is released.", true, error); }
        catch { throw Unknown(); }
    }, ct);

    public Task<bool?> IsArchivedAsync(string id, string epoch, CancellationToken ct) =>
        ReadArchiveStateAsync(id, source.Capture(epoch), ct, invalidate: true);

    internal Task<bool?> ReadArchiveStateAsync(string id, NativeReadScope scope, CancellationToken ct, bool invalidate = false) => actions.Run(async owned =>
    {
        if (!Identifier(id)) throw ApiFault.InvalidRequest();
        try { var result = await ArchiveState(id, scope, owned).ConfigureAwait(false); if (invalidate && result == true) ForgetArchived(id, scope); return result; }
        catch (ApiFault error) when (error.Code == "source_changed" || error.Status == 401) { throw; }
        catch (OperationCanceledException) when (owned.IsCancellationRequested) { throw; }
        catch { return null; }
    }, ct);
    public async ValueTask DisposeAsync()
    { await actions.DisposeAsync().ConfigureAwait(false); if (ownsDesktop) await desktop.DisposeAsync().ConfigureAwait(false); }
}
