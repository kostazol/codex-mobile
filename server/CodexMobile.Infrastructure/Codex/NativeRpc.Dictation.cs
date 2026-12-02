namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeRpc
{
    // Credentials never enter the public read-method allowlist or HTTP contracts.
    internal async Task<NativeAuthSnapshot> DictationAuthAsync(long generation, CancellationToken ct)
    {
        if (localCodexLb is not null)
            throw new CodexMobile.Core.ApiFault(503, "codex_dictation_unavailable", "ChatGPT dictation is unavailable with the configured codex-lb provider.");
        var account = ReadAsync("account/read", new { refreshToken = false }, ct, generation);
        var requirements = ReadAsync("configRequirements/read", new { }, ct, generation);
        var auth = InvokeAsync("getAuthStatus", new { includeToken = true, refreshToken = false }, false, ct, generation);
        await Task.WhenAll(account, requirements, auth).ConfigureAwait(false);
        var state = CaptureState(); if (!state.Available || state.Generation != generation) throw CodexMobile.Core.ApiFault.SourceChanged();
        return new(await account.ConfigureAwait(false), await requirements.ConfigureAwait(false), await auth.ConfigureAwait(false));
    }
}
