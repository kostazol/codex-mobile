using CodexMobile.Core.Codex;
using CodexMobile.Core.Push;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeCodexSource : IPushQuestionVerifier
{
    public async Task<PushQuestionRead> ReadFreshPushQuestionsAsync(string id, string epoch, CancellationToken ct)
    {
        var scope = context.Capture(epoch);
        var authority = new SourceSnapshot(scope.Epoch, scope.Version, () => context.Check(scope));
        // Detach earlier reads of this chat. Concurrent callers can only join a read started after this boundary.
        questions?.Invalidate(id);
        var page = await QuestionsAsync(id, epoch, ct).ConfigureAwait(false);
        authority.RequireCurrent();
        return new(page, authority)
        {
            CurrentNativeEventId = questions?.CaptureNativePushIdentity(id, scope)
        };
    }
}
