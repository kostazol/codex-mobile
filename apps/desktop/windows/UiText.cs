using System.Globalization;
using System.Resources;
using CodexMobile.Host;

namespace CodexMobile.Bridge;

internal static class UiText
{
    private static readonly ResourceManager Resources = new("CodexMobile.Bridge.BridgeStrings", typeof(UiText).Assembly);

    internal static string Get(string key) =>
        Resources.GetString(key, CultureInfo.CurrentUICulture)
        ?? throw new MissingManifestResourceException($"Bridge resource '{key}' is missing.");

    internal static string Format(string key, object? value) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), value);

    public static string RestartInSharedMode => Get("RestartInSharedMode");
    public static string RestartBridge => Get("RestartBridge");
    public static string RestartDesktop => Get("RestartDesktop");
    public static string UntestedAppServer(string version) => Format("AppServerUntested", version);
    public static string CompatibilityUnknown => Get("CompatibilityUnknown");
    public static string CompatibilityVerified(DateOnly date) => Format("CompatibilityVerified", date);
    public static string CompatibilityIncompatible(string? fixedVersion) => fixedVersion is null
        ? Get("CompatibilityChangesNeeded")
        : Format("CompatibilityRequiresBridge", fixedVersion);
    public static string DesktopConnection(DesktopConnectionState state) => state.Mode switch
    {
        DesktopMode.Shared => Format("DesktopShared", state.Version),
        DesktopMode.Ordinary when state.Updated => SharedDesktopUpdate(state.Version!),
        DesktopMode.Ordinary => Format("DesktopOrdinary", state.Version),
        _ when state.Running => Get("DesktopRunningUnverified"),
        _ => Get("DesktopModeUnverified")
    };
    public static string SharedDesktopUpdate(Version version) => Format("DesktopReopened", version);
    public static string Phase(BridgePhase phase, bool sharedProfile) => phase switch
    {
        BridgePhase.Ready when sharedProfile => Get("PhaseSharedReady"),
        BridgePhase.Ready => Get("PhaseReady"),
        BridgePhase.Starting => Get("PhaseStarting"),
        BridgePhase.WaitingForCodex when sharedProfile => Get("PhaseWaitingForAppServer"),
        BridgePhase.WaitingForCodex => Get("PhaseWaitingForDesktop"),
        BridgePhase.Recovering => Get("PhaseRecovering"),
        BridgePhase.Conflict => Get("PhaseConflict"),
        BridgePhase.Error => Get("PhaseError"),
        _ => Get("PhaseStopped")
    };
}
