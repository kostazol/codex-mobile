using System.Diagnostics;
using System.Security.Principal;

internal static partial class Program
{
    private static async Task<int> CloseUpdateBlockersAsync(string configuration, string mode, string daemonState, string pinKind, string pin)
    {
        var nativeUpdate = mode is "app-server" or "fresh-app-server";
        var freshInstall = mode == "fresh-app-server";
        var daemonStopped = daemonState == "stopped";
        if (!IsInstalledLauncherConfiguration(configuration) || mode is not ("bridge" or "app-server" or "fresh-app-server") ||
            daemonState is not ("running" or "stopped") ||
            (pinKind, pin) != ("none", "-") && (!ManagedAppServerPackage.ValidSha256(pin) ||
                !(pinKind == "selected" && mode == "app-server" || pinKind == "packaged" && mode == "bridge")) ||
            freshInstall && (!daemonStopped || pinKind != "none")) return 2;

        var launchers = Process.GetProcessesByName("SharedDesktopLauncher");
        try
        {
            var launcherDirectory = Path.GetDirectoryName(InstalledLauncherConfiguration)!;
            var launcherImage = Path.Combine(launcherDirectory, "SharedDesktopLauncher.exe");
            using var self = Process.GetCurrentProcess();
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User ?? throw new LauncherRefusal("Setup could not verify the current Windows user.");
            var installed = launchers.Where(process => IsInstalledUpdateLauncher(process, launcherImage, self.SessionId, user)).ToArray();
            if (!nativeUpdate && installed.Length == 0) return 0;
            Require(installed.Length <= 1, "Setup found multiple installed shared launcher instances.");
            var installedLauncher = installed.SingleOrDefault();
            if (freshInstall)
                Require(!File.Exists(InstalledLauncherConfiguration) && !File.Exists(Path.Combine(ManagedWindowsRoot, "launch.json")),
                    "Setup found an existing Bridge installation.");
            else
                _ = ReadInstalledUpdateQualification();

            var package = await FindDesktopAsync();
            bool IsSharedOwner(DesktopOwner owner) => IsSharedDesktop(owner, launcherDirectory, installedLauncher);
            DesktopOwner? ObserveUpdateDesktop() => ObserveDesktopOwner(package, user, nativeUpdate ? null : IsSharedOwner);
            var owner = ObserveUpdateDesktop();

            if (daemonStopped)
                await RequireAppServerStoppedAsync();
            else
                await RequireUpdateNativeIdleAsync(nativeUpdate, pinKind == "packaged" ? pin : null, pinKind == "selected" ? pin : null);

            var latest = ObserveUpdateDesktop();
            Require(latest is null || latest == owner, "ChatGPT Desktop changed while Setup checked for active work. Retry the update.");
            if (latest is not null)
            {
                const string exitFailure = "ChatGPT Desktop did not confirm exit during Setup.";
                using var desktop = Process.GetProcessById(latest.Id);
                _ = desktop.SafeHandle;
                Require(desktop.StartTime.ToUniversalTime() == latest.StartedAtUtc && desktop.SessionId == latest.SessionId,
                    "ChatGPT Desktop changed before Setup could request shutdown. Retry the update.");
                DesktopRestartManager.Shutdown(latest.Id, latest.StartedAtUtc, latest.SessionId);
                if (nativeUpdate) await WaitForDesktopExitAsync(package, exitFailure);
                else Require(await WaitForUpdateProcessExitAsync(desktop, 15), exitFailure);
            }

            if (installedLauncher is { } launcher && !await WaitForUpdateProcessExitAsync(launcher, 4))
            {
                var openDesktop = ObserveUpdateDesktop();
                Require(openDesktop is null || nativeUpdate && !IsSharedOwner(openDesktop),
                    "The installed shared launcher still serves an open ChatGPT Desktop session.");
                if (!launcher.HasExited)
                    DesktopRestartManager.Shutdown(launcher.Id, launcher.StartTime.ToUniversalTime(), self.SessionId);
                Require(await WaitForUpdateProcessExitAsync(launcher, 8), "The shared Desktop launcher did not confirm exit.");
            }

            if (nativeUpdate) Require(!DesktopRunning(package.InstallLocation), "ChatGPT Desktop opened during Setup.");
            else Require(ObserveUpdateDesktop() is null, "A shared ChatGPT Desktop session opened during Setup.");
            return 0;
        }
        catch (Exception error) when (IsUpdateProbeFailure(error))
        {
            Console.Error.WriteLine(UpdateFailureMessage(error));
            return 1;
        }
        finally { foreach (var launcher in launchers) launcher.Dispose(); }
    }

    private static bool IsInstalledUpdateLauncher(Process process, string image, int session, SecurityIdentifier user)
    {
        try
        {
            if (process.HasExited || process.SessionId != session) return false;
            var executable = process.MainModule?.FileName;
            Require(executable is not null, "Setup could not read the shared launcher process image.");
            if (!PathEquals(executable!, image)) return false;
            Require(OwnedBy(process, user), "Setup could not verify the installed shared launcher owner.");
            return true;
        }
        catch (InvalidOperationException) when (process.HasExited) { return false; }
    }

    private static async Task<bool> WaitForUpdateProcessExitAsync(Process process, int seconds)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try { await process.WaitForExitAsync(timeout.Token); return true; }
        catch (OperationCanceledException) { return process.HasExited; }
    }

    private static async Task<int> CheckAppServerStoppedAsync()
    {
        try
        {
            await RequireAppServerStoppedAsync();
            return 0;
        }
        catch (Exception error) when (IsUpdateProbeFailure(error))
        {
            Console.Error.WriteLine(UpdateFailureMessage(error));
            return 1;
        }
    }

    private static async Task RequireAppServerStoppedAsync()
    {
        var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        var daemonPath = Path.Combine(home, "app-server-daemon", "daemon.pid");
        var socketPath = Path.Combine(home, "app-server-control", "app-server-control.sock");
        Require(await ManagedAppServerOwner.IsStoppedAsync(daemonPath, socketPath),
            "The managed App Server is still running.");
    }
}
