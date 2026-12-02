using CodexMobile.Core.Dictation;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeCodexSource : IDictationSource
{
    public async Task<string> TranscribeAsync(byte[] audio, string? language, string epoch, Func<CancellationToken, Task> verify, CancellationToken ct)
    {
        var scope = context.Capture(epoch);
        async Task Require(CancellationToken token)
        { await context.RequireAsync(scope, token).ConfigureAwait(false); await verify(token).ConfigureAwait(false); context.Check(scope); }
        await Require(ct).ConfigureAwait(false);
        return await (dictation ?? throw new CodexMobile.Core.ApiFault(503, "migration_incomplete", "Native transcription is not configured.")).TranscribeAsync(audio, language,
            token => context.DictationAuthAsync(scope, token), Require, ct).ConfigureAwait(false);
    }
}
