using System.Text;
using System.Text.Json;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex;

internal sealed record NativePendingCommandApproval(
    long Generation, JsonElement RequestId, string ThreadId, string TurnId, string Prompt, string PayloadHash)
    : NativePendingConsent(Generation, RequestId, ThreadId, TurnId, Prompt, PayloadHash)
{
    internal static NativePendingCommandApproval? Read(long generation, JsonElement id, string threadId, string turnId, JsonElement input)
    {
        var kind = Field(input, "kind");
        var choices = Field(input, "availableDecisions");
        if (input.GetRawText().Length > 16384 ||
            !Fields(input, "threadId", "turnId", "itemId", "cwd", "startedAtMs", "environmentId", "reason",
                "kind", "approvalId", "command", "commandActions", "availableDecisions", "additionalPermissions",
                "networkApprovalContext", "proposedExecpolicyAmendment", "proposedNetworkPolicyAmendments") ||
            Text(Field(input, "itemId")) is not { } itemId || !Identifier(itemId) ||
            !Missing(kind) && Text(kind) != "command" ||
            !Missing(Field(input, "additionalPermissions")) || !Missing(Field(input, "networkApprovalContext")) ||
            Text(Field(input, "command")) is not { Length: > 0 and <= 2048 } command ||
            string.IsNullOrWhiteSpace(command) || !VisibleText(command) ||
            Text(Field(input, "cwd")) is not { Length: > 0 and <= 1024 } cwd || !AbsolutePath(cwd) ||
            choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() > 12)
            return null;

        var offered = choices.EnumerateArray().Select(Text).ToHashSet(StringComparer.Ordinal);
        if (!offered.Contains("accept") || !offered.Contains("decline")) return null;
        var prompt = $"Codex requests approval to execute this command.\n\nWorking directory\n{cwd}\n\nCommand\n{command}";
        return Encoding.UTF8.GetByteCount(prompt) <= 2048
            ? new(generation, id.Clone(), threadId, turnId, prompt, Hash(input.GetRawText()))
            : null;
    }
}

public sealed partial class NativeRpc
{
    private const string CommandApprovalMethod = "item/commandExecution/requestApproval";

    internal Task ReplyCommandApprovalAsync(NativePendingCommandApproval request, bool accept,
        Action verify, CancellationToken cancellationToken) => ReplyPendingQuestionAsync(request,
            new { decision = accept ? "accept" : "decline" }, verify, cancellationToken);
}
