using CodexMobile.Contracts;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Queues;

namespace CodexMobile.Core.Codex;

public sealed class SourceBoundary(ICodexSource source, DeviceAuthorization authorization, LegacyMobileQueue? saved = null, CodexMobile.Core.Dictation.DictationCache? dictation = null, CodexMobile.Core.Push.PushBridge? push = null)
{
    private readonly SemaphoreSlim synchronize = new(1, 1);
    public Identity Identity => new(1, authorization.Identity.ServerId, authorization.Identity.AccountEpoch, source.Capabilities with { Push = push?.Configured ?? source.Capabilities.Push });
    public SourceHealth Health => source.Health;
    public SourceSnapshot? CaptureSnapshot(string epoch) => (source as ISourceSnapshotProvider)?.CaptureSnapshot(epoch);
    public async Task<string> EnsureAsync(CancellationToken cancellationToken)
    {
        await synchronize.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var epoch = await source.IdentityAsync(cancellationToken).ConfigureAwait(false);
            if (authorization.SourceEpoch != epoch) dictation?.Clear();
            if (push is not null && authorization.SourceEpoch != epoch) await push.ClearSourceAsync().ConfigureAwait(false);
            if (saved is not null && authorization.SourceEpoch != epoch) await saved.PauseAllAsync(cancellationToken).ConfigureAwait(false);
            await authorization.SetSourceEpochAsync(epoch, cancellationToken).ConfigureAwait(false);
            return epoch;
        }
        finally { synchronize.Release(); }
    }
    public async Task RequireAsync(string expectedEpoch, CancellationToken cancellationToken)
    { if (await EnsureAsync(cancellationToken).ConfigureAwait(false) != expectedEpoch) throw ApiFault.SourceChanged(); }
    // Command admission can run while a saved queue/store holds its own gate.
    // Never enter global account synchronization (which pauses that queue) here.
    public async Task RequireCommandAsync(string expectedEpoch, CancellationToken cancellationToken)
    { if (await source.IdentityAsync(cancellationToken).ConfigureAwait(false) != expectedEpoch) throw ApiFault.SourceChanged(); }
}
