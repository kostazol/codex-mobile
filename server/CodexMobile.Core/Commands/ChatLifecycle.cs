using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core.Codex;
using CodexMobile.Core.History;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Commands;

public interface IChatLifecycleSource
{
    Task<ThreadSummary> CreateThreadAsync(CreateThreadRequest request, CommandContext authority, CancellationToken ct);
    Task RenameThreadAsync(string id, RenameThreadRequest request, CommandContext authority, CancellationToken ct);
    Task<string> ThreadNameAsync(string id, string epoch, CancellationToken ct);
    Task<ThreadSummary> BranchThreadAsync(string id, BranchRequest request, BranchCheckpoints checkpoints, ThreadSummary? known, CommandContext authority, CancellationToken ct);
    void InvalidateChats(string epoch);
}

/// <summary>Ordered legacy intents and durable create/rename/fork recovery, independent of the API host.</summary>
public sealed class ChatLifecycle(ICodexSource source, CommandJournal commands, BranchJournal branches)
{
    private static JsonElement Intent(JsonElement raw, JsonObject prefix)
    {
        foreach (var field in raw.EnumerateObject()) prefix[field.Name] = LegacyJson.Own(field.Value);
        using var document = JsonDocument.Parse(LegacyJson.Stringify(prefix)); return document.RootElement.Clone();
    }
    private IChatLifecycleSource Require(bool capability, string message) => capability && source is IChatLifecycleSource lifecycle ? lifecycle : throw new ApiFault(501, "not_supported", message);
    private static void Invalidate(IChatLifecycleSource adapter, string epoch)
    { try { adapter.InvalidateChats(epoch); } catch (ApiFault failure) when (failure.Code == "source_changed") { /* The confirmed effect and its receipt remain authoritative. */ } }
    public Task<CommandResult> CreateAsync(JsonElement raw, CommandContext authority, CancellationToken ct)
    {
        var request = raw.Deserialize<CreateThreadRequest>(ApiJson.Wire) ?? throw ApiFault.InvalidRequest(); OperationIdentifier.Validate(request.OperationId);
        if ((request.ProjectId is not null) == request.Projectless) throw ApiFault.InvalidRequest();
        if (request.ProjectId is not null) HistoryQuery.Validate(request.ProjectId, null); if (request.FromThreadId is not null) HistoryQuery.Validate(request.FromThreadId, null);
        var adapter = Require(source.Capabilities.CreateThreads, "Update the PC backend to create project chats."); var intent = Intent(raw, new() { ["kind"] = "create", ["epoch"] = authority.Epoch });
        return commands.ExecuteAsync(authority.Scope, request.OperationId, intent, CommandAction.Create, async () =>
        {
            await authority.Admit().ConfigureAwait(false); var thread = await adapter.CreateThreadAsync(request, authority, CancellationToken.None).ConfigureAwait(false);
            if (thread.ProjectId != request.ProjectId || request.Projectless && thread.Project is not null || !Identifier(thread.Id) || Encoding.UTF8.GetByteCount(LegacyJson.Stringify(JsonSerializer.SerializeToElement(thread, ApiJson.Wire))) > 8192) throw new ApiFault(504, "command_outcome_unknown", "The server did not confirm the created chat.");
            Invalidate(adapter, authority.Epoch); return new(CommandAction.Create, thread);
        }, authority.Admit, ct);
    }
    public async Task<CommandResult> RenameAsync(string id, JsonElement raw, CommandContext authority, CancellationToken ct)
    {
        HistoryQuery.Validate(id, null); var request = raw.Deserialize<RenameThreadRequest>(ApiJson.Wire) ?? throw ApiFault.InvalidRequest(); OperationIdentifier.Validate(request.OperationId);
        var adapter = Require(source.Capabilities.RenameThreads, "Update the PC backend to rename chats."); var intent = Intent(raw, new() { ["kind"] = "rename", ["epoch"] = authority.Epoch, ["thread"] = id });
        var result = await commands.ExecuteAsync(authority.Scope, request.OperationId, intent, CommandAction.Settings, async () =>
        {
            await authority.Admit().ConfigureAwait(false); await adapter.RenameThreadAsync(id, request, authority, CancellationToken.None).ConfigureAwait(false);
            // Adapter acknowledgement includes persisted-name verification.
            // Settle that effect before checking authority to expose its response.
            Invalidate(adapter, authority.Epoch); return new(CommandAction.Settings);
        }, authority.Admit, ct).ConfigureAwait(false);
        if (result.Status != CommandState.Accepted)
        {
            var name = await adapter.ThreadNameAsync(id, authority.Epoch, ct).ConfigureAwait(false); await authority.Admit().ConfigureAwait(false);
            if (name == request.Name) { result = await commands.ConfirmRenameAsync(authority.Scope, request.OperationId, intent, authority.Admit, ct).ConfigureAwait(false); Invalidate(adapter, authority.Epoch); }
        }
        await authority.Admit().ConfigureAwait(false); return result;
    }
    public Task<CommandResult> BranchAsync(string id, JsonElement raw, CommandContext authority, CancellationToken ct)
    {
        HistoryQuery.Validate(id, null); var owned = raw.Clone(); var request = owned.Deserialize<BranchRequest>(ApiJson.Wire) ?? throw ApiFault.InvalidRequest(); OperationIdentifier.Validate(request.OperationId); HistoryQuery.Validate(request.TurnId, null);
        if (request.MessageId.EnumerateRunes().Count() is < 1 or > 512) throw ApiFault.InvalidRequest();
        var adapter = Require(source.Capabilities.MessageBranching, "Update the PC backend to branch from messages.");
        return branches.ExecuteAsync(authority.Scope, authority.Epoch, id, owned, async (checkpoints, known) =>
        {
            await authority.Admit().ConfigureAwait(false);
            var thread = await adapter.BranchThreadAsync(id, request, checkpoints with { Dispatch = async () => { await authority.Admit().ConfigureAwait(false); await checkpoints.Dispatch().ConfigureAwait(false); } }, known, authority, CancellationToken.None).ConfigureAwait(false);
            await authority.Admit().ConfigureAwait(false); Invalidate(adapter, authority.Epoch); return thread;
        }, authority.Admit, ct);
    }
    private static bool Identifier(string value) => value.Length is > 0 and <= 128 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}
