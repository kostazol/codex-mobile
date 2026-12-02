using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Codex;
using CodexMobile.Core.History;

namespace CodexMobile.Core.Commands;

public interface IChatArchiveSource
{
    Task EnsureArchiveReadyAsync(string id, CommandContext authority, CancellationToken ct);
    Task ArchiveThreadAsync(string id, CommandContext authority, CancellationToken ct);
    Task<bool?> IsArchivedAsync(string id, string epoch, CancellationToken ct);
}

/// <summary>A source-bound archive intent; uncertain acknowledgements permit readback, never another dispatch.</summary>
public sealed class ChatArchive(ICodexSource source, CommandJournal commands)
{
    public async Task<ArchiveThreadResult> ArchiveAsync(string id, ArchiveThreadRequest request, CommandContext authority, CancellationToken ct)
    {
        HistoryQuery.Validate(id, null); OperationIdentifier.Validate(request.OperationId);
        if (!source.Capabilities.ArchiveThreads || source is not IChatArchiveSource archive)
            throw new ApiFault(501, "not_supported", "Update the PC backend to archive chats.");
        var intent = JsonSerializer.SerializeToElement(new { kind = "archive", epoch = authority.Epoch, thread = id, operationId = request.OperationId }, ApiJson.Wire);
        var result = await commands.TryArchiveReceiptAsync(authority.Scope, request.OperationId, intent, authority.Admit, ct).ConfigureAwait(false);
        if (result is null)
        {
            // Readiness refusals create no reservation. A later explicit check
            // can use the same operation after an idle Bridge handoff completes.
            await authority.Admit().ConfigureAwait(false);
            await archive.EnsureArchiveReadyAsync(id, authority, ct).ConfigureAwait(false);
            await authority.Admit().ConfigureAwait(false);
            result = await commands.ExecuteAsync(authority.Scope, request.OperationId, intent, CommandAction.Settings, async () =>
            {
                await authority.Admit().ConfigureAwait(false);
                await archive.ArchiveThreadAsync(id, authority, CancellationToken.None).ConfigureAwait(false);
                return new(CommandAction.Settings);
            }, authority.Admit, ct).ConfigureAwait(false);
        }
        if (result.Status != CommandState.Accepted)
        {
            var archived = await archive.IsArchivedAsync(id, authority.Epoch, ct).ConfigureAwait(false);
            await authority.Admit().ConfigureAwait(false);
            if (archived == true)
                result = await commands.ConfirmArchiveAsync(authority.Scope, request.OperationId, intent, authority.Admit, ct).ConfigureAwait(false);
        }
        return new(request.OperationId, result.Status, id, result.Status == CommandState.Accepted ? true : null);
    }
}
