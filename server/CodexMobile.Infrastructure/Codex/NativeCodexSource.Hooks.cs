using CodexMobile.Core.Codex;
using CodexMobile.Infrastructure.Codex.Observation;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeCodexSource : IDesktopHookAuthority
{
    public INativeReadOwner? HookDesktopOwners { get; init; }

    public async Task<DesktopHookTurn?> ReadHookTurnAsync(string threadId, string turnId, string epoch, CancellationToken ct)
    {
        if (HookDesktopOwners is null) return null;
        var scope = HookContext.Capture(epoch);
        var metadata = await NativeThreadReads.Metadata(HookContext, scope, threadId, ct).ConfigureAwait(false);
        var cwd = Text(Field(metadata, "cwd"));
        if (cwd is null) return null;
        var phase = await HookDesktopOwners.ExternalPhaseAsync(threadId, scope, metadata, turnId, ct).ConfigureAwait(false);
        HookContext.Check(scope);
        return phase is null ? null : new(cwd, phase, new(scope.Epoch, scope.Version, () => HookContext.Check(scope)));
    }
}
