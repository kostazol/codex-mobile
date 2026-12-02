using System.Runtime.Versioning;

namespace CodexMobile.Host;

/// <summary>Sign-in registration only; AutoRecovery describes the configured launch mode, not a live supervisor.</summary>
public sealed record BridgeStartupStatus(bool Enabled, string Mode, bool AutoRecovery);

/// <summary>One exact, current-user Startup shortcut to the native Bridge supervisor.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsBridgeStartup
{
    private readonly HostSettings settings;
    private readonly string executable;
    private readonly string settingsFile;
    private readonly string shortcutFile;
    private string Arguments => "--background --supervise --settings \"" + settingsFile + "\"";

    public WindowsBridgeStartup(string executable, string settingsFile, HostSettings settings)
    {
        settings.Validate();
        this.settings = settings;
        this.executable = Path.GetFullPath(executable);
        this.settingsFile = Path.GetFullPath(settingsFile);
        if (this.executable.Concat(this.settingsFile).Any(value => char.IsControl(value) || value == '"'))
            throw new InvalidOperationException("Invalid startup command path.");
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        if (!Path.IsPathFullyQualified(folder)) throw new InvalidOperationException("Current-user Startup folder is unavailable.");
        var scope = BridgeControlWire.PipeName(settings.StateDirectory)["codex-mobile-bridge-v2-".Length..];
        shortcutFile = Path.Combine(folder, "CodexMobileBridge-" + scope + ".lnk");
    }

    public BridgeStartupStatus Read()
    {
        if (settings.Preview || !File.Exists(shortcutFile)) return new(false, "disabled", false);
        RequireOwned();
        return new(true, "startup-folder", true);
    }

    public void SetEnabled(bool enabled)
    {
        if (settings.Preview) throw new InvalidOperationException("Preview never modifies Windows startup.");
        if (File.Exists(shortcutFile))
        {
            RequireOwned();
            if (!enabled) File.Delete(shortcutFile);
            return;
        }
        if (!enabled) return;
        if (!File.Exists(executable)) throw new FileNotFoundException("Packaged Bridge is unavailable.");
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutFile)!);
        var temporary = Path.Combine(Path.GetDirectoryName(shortcutFile)!, ".CodexMobileBridge-" + Guid.NewGuid() + ".lnk");
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
            dynamic shortcut = shell.CreateShortcut(temporary);
            shortcut.TargetPath = executable;
            shortcut.Arguments = Arguments;
            shortcut.WorkingDirectory = Path.GetDirectoryName(executable);
            shortcut.Description = "Codex Mobile Bridge with automatic process recovery";
            shortcut.WindowStyle = 7;
            shortcut.Save();
            try { File.Move(temporary, shortcutFile); }
            catch (IOException) when (File.Exists(shortcutFile))
            {
                // A concurrent registration is accepted only for the exact same command.
            }
            RequireOwned();
        }
        finally { File.Delete(temporary); }
    }

    public bool TryRun()
    {
        if (!Read().Enabled) return false;
        WindowsBridgeLauncher.StartDesktop(settingsFile, supervise: true);
        return true;
    }

    private void RequireOwned()
    {
        if ((File.GetAttributes(shortcutFile) & FileAttributes.ReparsePoint) != 0 || new FileInfo(shortcutFile).Length > 32768)
            throw new InvalidOperationException("Invalid startup shortcut.");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
        dynamic shortcut = shell.CreateShortcut(shortcutFile);
        if (!string.Equals((string)shortcut.TargetPath, executable, StringComparison.OrdinalIgnoreCase)
            || (string)shortcut.Arguments != Arguments
            || !string.Equals((string)shortcut.WorkingDirectory, Path.GetDirectoryName(executable), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Another Bridge command owns this startup shortcut.");
    }
}
