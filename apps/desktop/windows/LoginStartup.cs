using CodexMobile.Host;

namespace CodexMobile.Bridge;

/// <summary>Only the current user's explicitly enabled Bridge Startup shortcut.</summary>
internal sealed class LoginStartup
{
    private readonly WindowsBridgeStartup startup;
    public LoginStartup(string settingsFile, HostSettings settings)
    {
        startup = new WindowsBridgeStartup(Environment.ProcessPath ?? throw new InvalidOperationException(), settingsFile, settings);
    }
    public bool Enabled => startup.Read().Enabled;
    public void SetEnabled(bool enabled) => startup.SetEnabled(enabled);
}
