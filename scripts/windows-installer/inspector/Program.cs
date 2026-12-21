internal static partial class Program
{
    [STAThread]
    private static async Task<int> Main(string[] args)
    {
        if (args is ["--help"])
        {
            Console.WriteLine("Codex Mobile Setup Inspector");
            return 0;
        }
        if (args is ["--close-update-blockers", var configuration, var mode, var daemonState, var pinKind, var pin])
            return await CloseUpdateBlockersAsync(configuration, mode, daemonState, pinKind, pin);
        if (args is ["--verify-app-server-stopped", var stoppedConfiguration] &&
            IsInstalledLauncherConfiguration(stoppedConfiguration))
            return await CheckAppServerStoppedAsync();
        if (args is ["--check-bridge-retained", var retainedLauncher])
            return await CheckRetainedBridgeAsync(retainedLauncher);
        if (args is ["--check-update-idle", var installedLauncher])
            return await CheckUpdateIdleAsync(installedLauncher);
        if (args is ["--check-update-idle", var launcher, "--packaged-app-server-sha256", var sha256])
            return await CheckUpdateIdleAsync(launcher, packagedAppServerSha256: sha256);
        if (args is ["--check-app-server-update-idle", var nativeLauncher])
            return await CheckUpdateIdleAsync(nativeLauncher, nativeUpdate: true);
        if (args is ["--check-app-server-update-idle", var selectedLauncher, "--selected-app-server-sha256", var selectedSha256])
            return await CheckUpdateIdleAsync(selectedLauncher, nativeUpdate: true, selectedAppServerSha256: selectedSha256);
        if (args is ["--preflight", var preflightConfiguration])
            return await CheckInstalledPreflightAsync(preflightConfiguration);
        return 2;
    }

    private static async Task<int> CheckInstalledPreflightAsync(string configuration)
    {
        if (!IsInstalledLauncherConfiguration(configuration)) return 2;
        var statusPath = Path.Combine(Path.GetDirectoryName(InstalledLauncherConfiguration)!, "preflight-status.json");
        var stage = "launcher-configuration";
        try
        {
            var qualification = ReadInstalledUpdateQualification();
            stage = "desktop-package";
            var package = await FindDesktopAsync();
            var compatibilityWarning = package.Version == qualification.DesktopVersion ? null :
                $"Codex Desktop {package.Version} ещё не тестировали с общим App Server.";
            stage = "desktop-manifest";
            var alias = DesktopApplicationAlias(package);
            stage = "desktop-alias-registration";
            RequireRegisteredAppExecLink(alias);
            stage = "desktop-existing-process";
            var desktopAlreadyRunning = DesktopRunning(package.InstallLocation);

            using var handler = new SocketsHttpHandler { UseProxy = false };
            using var http = new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(4) };
            using var connection = new HttpMessageInvoker(handler, disposeHandler: false);
            var (bridge, readyGateway) = await OpenVerifiedGatewayAsync(qualification, http, connection, value => stage = value);
            await using var gateway = readyGateway;
            var nativeVersion = bridge.NativePackage.Version.ToString();
            var testedNativeVersion = bridge.TestedNativeVersion?.ToString();
            var nativeCompatibilityWarning = bridge.NativeVersionUntested ?
                $"Эта версия App Server ({nativeVersion}) ещё не тестировалась с PC Bridge. Проверенная версия — {testedNativeVersion}." : null;
            stage = "preflight-status";
            WriteStatus(statusPath, new { phase = "preflight-passed", stage, desktopVersion = package.Version, compatibilityWarning,
                nativeVersion, testedNativeVersion, nativeCompatibilityWarning, bridge.Pid, desktopAlreadyRunning });
            stage = "gateway-dispose";
            return 0;
        }
        catch (Exception error)
        {
            var refusal = error as LauncherRefusal;
            var cause = refusal?.InnerException ?? error;
            var notice = refusal?.Message ?? "Не удалось проверить подключение общего App Server.";
            int? nativeErrorCode = cause is System.ComponentModel.Win32Exception native ? native.NativeErrorCode : null;
            TryWriteStatus(statusPath, new { phase = "refused", stage, exceptionType = cause.GetType().Name,
                hResult = $"0x{cause.HResult:X8}", nativeErrorCode, error = notice });
            Console.Error.WriteLine(UpdateFailureMessage(error));
            return 1;
        }
    }
}
