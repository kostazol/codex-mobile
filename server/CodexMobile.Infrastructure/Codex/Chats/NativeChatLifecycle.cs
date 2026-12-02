using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.Observation;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Chats;

/// <summary>Explicit chat lifecycle commands through the native session server, without Desktop navigation.</summary>
public sealed partial class NativeChatLifecycle(NativeSourceContext source, IThreadObservations observations, NativeCatalog catalog, NativeSessionConnection sessions, TimeProvider clock, IChatProjectMemberships? memberships = null) : IChatLifecycleSource, IAsyncDisposable
{
    private readonly NativeActionLifetime actions = new();
    private CommandContext Guarded(CommandContext authority) => authority with
    {
        Admit = async () => { actions.RequireOpen(); await authority.Admit().ConfigureAwait(false); actions.RequireOpen(); },
        Check = () => { actions.RequireOpen(); authority.Check(); }
    };
    private async Task Admit(NativeReadScope scope, CommandContext authority, CancellationToken ct)
    { await source.RequireAsync(scope, ct).ConfigureAwait(false); await authority.Admit().ConfigureAwait(false); authority.Check(); }
    private Action Verify(NativeReadScope scope, CommandContext authority, CancellationToken ct) => () => { actions.RequireOpen(); ct.ThrowIfCancellationRequested(); source.Check(scope); authority.RequireDispatch(); };
    public void InvalidateChats(string epoch)
    {
        try { catalog.Invalidate(epoch); }
        catch (ApiFault error) when (error.Code == "source_changed") { /* An obsolete read cache cannot change an acknowledged effect. */ }
    }
    public Task<string> ThreadNameAsync(string id, string epoch, CancellationToken ct) => actions.Run(async owned =>
    {
        var scope = source.Capture(epoch); var thread = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false); return Text(Field(thread, "name")) ?? "";
    }, ct);
    public Task RenameThreadAsync(string id, RenameThreadRequest request, CommandContext authority, CancellationToken ct) => actions.Run(async owned =>
    {
        authority = Guarded(authority); var scope = source.Capture(authority.Epoch); await Admit(scope, authority, owned).ConfigureAwait(false);
        var thread = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false);
        if (UsageProjection.Truthy(Field(thread, "archived")) || UsageProjection.Truthy(Field(thread, "ephemeral"))) throw new ApiFault(409, "rename_unavailable", "This chat cannot be renamed.");
        await Admit(scope, authority, owned).ConfigureAwait(false); var acknowledged = false;
        try
        {
            await source.CommandAsync(scope, NativeCommand.RenameThread, new { threadId = id, name = request.Name }, Verify(scope, authority, owned), owned).ConfigureAwait(false); acknowledged = true;
            var renamed = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false); await source.RequireAsync(scope, owned).ConfigureAwait(false);
            if (Text(Field(renamed, "name")) != request.Name) throw new InvalidDataException("Name readback differs.");
        }
        catch (ApiFault error) when (!acknowledged && (error.Status < 500 || error.Code == "server_closing")) { throw; }
        catch { throw new ApiFault(504, "command_outcome_unknown", "The chat name could not be confirmed. Refresh the chat list."); }
        InvalidateChats(scope.Epoch); return true;
    }, ct);
    public async ValueTask DisposeAsync()
    {
        await actions.DisposeAsync().ConfigureAwait(false);
        if (memberships is not null) await memberships.DisposeAsync().ConfigureAwait(false);
    }
}
