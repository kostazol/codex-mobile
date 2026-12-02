using CodexMobile.Core.Push;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeCodexSource : IPushSubscriptionSource
{
    public IPushSubscriptions OpenPushSubscriptions() => pushSubscriptions?.Invoke() ?? throw new InvalidOperationException("Native push observation is not composed.");
}
