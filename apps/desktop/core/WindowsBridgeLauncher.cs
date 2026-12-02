using System.Runtime.Versioning;

namespace CodexMobile.Host;

[SupportedOSPlatform("windows")]
public static class WindowsBridgeLauncher
{
    public static void Start(string settingsFile, HostSettings settings)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "CodexMobileBridge.exe");
        if (!File.Exists(executable)) throw new FileNotFoundException("Packaged Bridge is unavailable.");
        if (new WindowsBridgeStartup(executable, settingsFile, settings).TryRun()) return;
        StartDesktop(settingsFile);
    }

    public static void StartDesktop(string settingsFile, bool supervise = false)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "CodexMobileBridge.exe");
        if (!File.Exists(executable)) throw new FileNotFoundException("Packaged Bridge is unavailable.");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // The desktop Shell broker creates the host outside the caller's
                // kill-on-close job. Process.Start(UseShellExecute) does not do this.
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!)!;
                dynamic windows = shell.Windows();
                object location = 0, root = 0; int window = 0;
                dynamic desktop = windows.FindWindowSW(ref location, ref root, 8, ref window, 1);
                var absoluteSettings = Path.GetFullPath(settingsFile);
                if (absoluteSettings.Contains('"') || absoluteSettings.Any(char.IsControl)) throw new InvalidOperationException("Invalid Bridge settings path.");
                desktop.Document.Application.ShellExecute(executable,
                    (supervise ? "--background --supervise --settings \"" : "--background --controlled --settings \"") + absoluteSettings + "\"", Path.GetDirectoryName(executable), "open", 0);
            }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(10))) throw new IOException("Desktop Shell launch outcome is unconfirmed.");
        if (failure is not null) throw new IOException("Desktop Shell could not launch Bridge.", failure);
    }
}
