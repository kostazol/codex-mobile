using System.Text;
using System.Text.Json;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex;

internal sealed record NativePendingCommandApproval(
    long Generation, JsonElement RequestId, string ThreadId, string TurnId, string Prompt, string PayloadHash,
    string RejectionDecision)
    : NativePendingConsent(Generation, RequestId, ThreadId, TurnId, Prompt, PayloadHash)
{
    internal string RejectionChoice => RejectionDecision == "decline" ? "Decline" : "Cancel turn";

    internal static NativePendingCommandApproval? Read(long generation, JsonElement id, string threadId, string turnId, JsonElement input)
    {
        var kind = Field(input, "kind");
        var human = Text(kind) == "humanCommand";
        var choices = Field(input, "availableDecisions");
        if (input.GetRawText().Length > 16384 ||
            !Fields(input, "threadId", "turnId", "itemId", "cwd", "startedAtMs", "environmentId", "reason",
                "kind", "approvalId", "command", "commandActions", "availableDecisions", "additionalPermissions",
                "networkApprovalContext", "proposedExecpolicyAmendment", "proposedNetworkPolicyAmendments") ||
            Text(Field(input, "itemId")) is not { } itemId || !Identifier(itemId) ||
            !Missing(kind) && !human && Text(kind) != "command" ||
            !Missing(Field(input, "additionalPermissions")) ||
            choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() > 12)
            return null;

        var offered = choices.EnumerateArray().Select(Text).ToHashSet(StringComparer.Ordinal);
        if (!offered.Contains("accept") || !offered.Contains("decline") && !offered.Contains("cancel"))
            return null;
        var network = Field(input, "networkApprovalContext");
        if (human && (Text(Field(input, "approvalId")) is not { } approvalId || !Identifier(approvalId) ||
            !Missing(network) || !Missing(Field(input, "proposedExecpolicyAmendment")) ||
            !Missing(Field(input, "proposedNetworkPolicyAmendments")) || !offered.Contains("decline") ||
            offered.Any(choice => choice is not ("accept" or "decline" or "cancel"))))
            return null;

        var commandRequest = Missing(network);
        var scope = commandRequest ? ReadCommandScope(input) : ReadNetworkScope(network, input);
        if (scope is null) return null;
        var title = commandRequest ? "Codex requests approval to execute this command." : "Codex requests network access.";
        var prompt = $"{title}\n\n{scope}";
        var size = Encoding.UTF8.GetByteCount(prompt);
        if (size > 2048) return null;
        if (Text(Field(input, "reason")) is { Length: > 0 and <= 512 } explanation &&
            !string.IsNullOrWhiteSpace(explanation) && VisibleText(explanation))
        {
            var reason = $"\n\nReason\n{explanation}";
            if (size + Encoding.UTF8.GetByteCount(reason) <= 2048) prompt = $"{title}{reason}\n\n{scope}";
        }
        return new(generation, id.Clone(), threadId, turnId, prompt, Hash(input.GetRawText()),
            offered.Contains("decline") ? "decline" : "cancel");
    }

    private static string? ReadCommandScope(JsonElement input)
    {
        if (Text(Field(input, "command")) is not { Length: > 0 and <= 2048 } command ||
            string.IsNullOrWhiteSpace(command) || !VisibleText(command) ||
            Text(Field(input, "cwd")) is not { Length: > 0 and <= 1024 } cwd || !AbsolutePath(cwd))
            return null;
        return $"Working directory\n{cwd}\n\nCommand\n{command}";
    }

    private static string? ReadNetworkScope(JsonElement network, JsonElement input)
    {
        if (!Missing(Field(input, "command")) || !Missing(Field(input, "cwd")) || !Missing(Field(input, "commandActions")) ||
            !Fields(network, "host", "protocol") ||
            Text(Field(network, "host")) is not { Length: > 0 and <= 253 } host ||
            !VisibleText(host) || Uri.CheckHostName(host) == UriHostNameType.Unknown ||
            Text(Field(network, "protocol")) is not { } protocol || protocol is not ("http" or "https" or "socks5Tcp" or "socks5Udp"))
            return null;
        return $"Host\n{host}\n\nProtocol\n{protocol}";
    }
}

public sealed partial class NativeRpc
{
    private const string CommandApprovalMethod = "item/commandExecution/requestApproval";

    internal Task ReplyCommandApprovalAsync(NativePendingCommandApproval request, string choice,
        Action verify, CancellationToken cancellationToken) => ReplyPendingQuestionAsync(request,
            new { decision = choice == "Allow once" ? "accept" : request.RejectionDecision }, verify, cancellationToken);
}
