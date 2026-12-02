using CodexMobile.Contracts;
using CodexMobile.Core;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Observation;

public sealed partial class SharedNativeQuestions
{
    internal string? CurrentPushEventId(string threadId, PendingQuestion prompt, NativeReadScope scope)
    {
        try
        {
            context.Check(scope);
            foreach (var request in rpc.PendingUserInputs(scope.Generation, threadId))
            {
                if (request.TurnId != prompt.TurnId) continue;
                var projection = Project(request, scope);
                if (projection.Prompt?.Id != prompt.Id || projection.Key is not { } key) continue;

                context.Check(scope);
                // Push deduplication uses the native item and question identity, which survives a client reconnect.
                return Hash(new { kind = "native-user-input", scope.Epoch, request.ThreadId, request.TurnId, request.ItemId, key });
            }
            return null;
        }
        catch (ApiFault)
        {
            return null;
        }
    }
}
