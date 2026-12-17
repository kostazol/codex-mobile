using System.Text.Json;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeRpc
{
    private const string ComposerSampleMethod = "thread/sample";

    internal Task<JsonElement> SampleComposerPredictionAsync(string id, string turnId, string prompt, long generation, Action verify, CancellationToken ct)
    {
        if (mode != NativeRpcMode.Shared)
            throw new ApiFault(403, "rpc_forbidden", "Composer predictions are unavailable on this connection.");

        return InvokeAsync(ComposerSampleMethod, new
        {
            threadId = id,
            expectedTurnId = turnId,
            prompt,
            // The native sampler discards model tool calls before execution.
            disableMcp = true,
            allowInProgressTurn = false,
            effort = "low",
            stream = false
        }, false, ct, generation, verify);
    }
}
