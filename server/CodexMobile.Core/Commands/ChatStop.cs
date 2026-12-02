using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Codex;
using CodexMobile.Core.History;

namespace CodexMobile.Core.Commands;

public sealed class ChatStop(ICodexSource source, CommandJournal journal)
{
    public Task<CommandResult> ExecuteAsync(string id, string operationId, CommandContext authority, CancellationToken ct)
    {
        HistoryQuery.Validate(id, null); OperationIdentifier.Validate(operationId);
        if (!source.Capabilities.Commands || source is not IChatStopSource stop) throw new ApiFault(501, "not_supported", "Stopping is not supported by this backend.");
        var payload = JsonSerializer.SerializeToElement(new { thread = id, kind = "stop" }, ApiJson.Wire);
        return journal.ExecuteAsync(authority.Scope, operationId, payload, CommandAction.Stop, async () =>
        {
            await authority.Admit().ConfigureAwait(false); await stop.StopAsync(id, authority, CancellationToken.None).ConfigureAwait(false); return new(CommandAction.Stop);
        }, authority.Admit, ct);
    }
}
