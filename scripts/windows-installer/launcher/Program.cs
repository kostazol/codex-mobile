using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

internal static partial class Program
{
    private const string WindowTitle = "Codex Desktop — общий App Server";
    private static string StatusPath => Path.Combine(InstallDirectory, "status.json");
    private static string PreflightStatusPath => Path.Combine(InstallDirectory, "preflight-status.json");

    [STAThread]
    private static async Task<int> Main(string[] args)
    {
        var installedPreflight = args is ["--preflight", _] ? args[1] : null;
        if (installedPreflight is not null && !IsInstalledLauncherConfiguration(installedPreflight)) return 2;
        var preflightOnly = args is ["--preflight"] || installedPreflight is not null;
        var logon = args is ["--logon"];
        var switchToShared = args is ["--switch-to-shared"];
        if (!preflightOnly && !logon && !switchToShared && args.Length != 0) return 2;
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? Environment.UserName;
        // The named object's lifetime is the lease and can span awaits.
        var exclusive = true;
        using var lease = preflightOnly ? null : new Mutex(false, $@"Local\CodexMobile.SharedDesktop.{sid}", out exclusive);
        if (!exclusive)
        {
            if (logon) return 0;
            Show(switchToShared ? "Codex уже открыт в общем режиме или идёт запуск либо обновление." :
                "Codex в общем режиме уже запускается или открыт.");
            return switchToShared ? 0 : 3;
        }

        var statusPath = installedPreflight is not null ? Path.Combine(Path.GetDirectoryName(InstalledLauncherConfiguration)!, "preflight-status.json") :
            preflightOnly ? PreflightStatusPath : StatusPath;
        var stage = "launcher-configuration";
        try
        {
            var qualification = Read<Qualification>(installedPreflight is not null ? InstalledLauncherConfiguration :
                Path.Combine(InstallDirectory, "launcher.json"));
            if (installedPreflight is not null)
                Require(PathEquals(qualification.DescriptorPath, Path.Combine(ManagedWindowsRoot, "launch.json")),
                    "Предварительная проверка требует настройки установленного PC Bridge.");
            if (switchToShared) RequireInstalledDesktopSwitch(qualification);
            stage = "desktop-package";
            var package = await FindDesktopAsync();
            var compatibilityWarning = package.Version == qualification.DesktopVersion ? null :
                $"Codex Desktop {package.Version} ещё не тестировали с общим App Server.";
            stage = "desktop-manifest";
            var activationAlias = DesktopApplicationAlias(package);
            stage = "desktop-alias-registration";
            RequireRegisteredAppExecLink(activationAlias);
            stage = "desktop-existing-process";
            var alreadyRunning = DesktopRunning(package.InstallLocation);
            if (logon && alreadyRunning)
            {
                TryWriteStatus(statusPath, new { phase = "desktop-already-active", stage, desktopVersion = package.Version, compatibilityWarning });
                return 0;
            }
            if (!preflightOnly && !switchToShared && alreadyRunning)
                throw new LauncherRefusal("Codex Desktop уже открыт. Завершите работу во всех чатах и нажмите «Перезапустить в общем режиме…» вверху окна Codex Mobile Bridge. Также можно закрыть Desktop через «Выход» и снова нажать этот ярлык.");
            DesktopOwner? ordinaryDesktop = null;
            if (switchToShared && alreadyRunning)
            {
                stage = "desktop-switch-authority";
                ordinaryDesktop = ObserveOrdinaryDesktop(package,
                    identity.User ?? throw new LauncherRefusal("Не удалось подтвердить текущего пользователя Windows."));
                RequireOrdinaryDesktop(ordinaryDesktop);
            }

            using var httpHandler = new SocketsHttpHandler { UseProxy = false };
            using var http = new HttpClient(httpHandler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(4) };
            using var wsHandler = new HttpMessageInvoker(httpHandler, disposeHandler: false);
            // Keep the exclusive per-session lease. Each confirmed restart gets a fresh gateway and launch receipt.
            while (true)
            {
                var (bridge, readyGateway) = await PrepareAsync(qualification, logon, http, wsHandler, value => stage = value);
                await using var gateway = readyGateway;
                var nativeVersion = bridge.NativePackage.Version.ToString();
                var testedNativeVersion = bridge.TestedNativeVersion?.ToString();
                var nativeCompatibilityWarning = bridge.NativeVersionUntested ?
                    $"Эта версия App Server ({nativeVersion}) ещё не тестировалась с PC Bridge. Проверенная версия — {testedNativeVersion}." : null;

                stage = "preflight-status";
                var preflight = new { phase = "preflight-passed", stage, desktopVersion = package.Version, compatibilityWarning,
                    nativeVersion, testedNativeVersion, nativeCompatibilityWarning, bridge.Pid, desktopAlreadyRunning = alreadyRunning };
                if (preflightOnly)
                {
                    WriteStatus(statusPath, preflight);
                    stage = "gateway-dispose";
                    return 0;
                }
                // A locked status file must not prevent a verified Desktop launch.
                TryWriteStatus(statusPath, preflight);

                if (ordinaryDesktop is not null)
                {
                    stage = "desktop-switch-confirmation";
                    if (!ConfirmDesktopSwitch())
                    {
                        TryWriteStatus(statusPath, new { phase = "switch-cancelled", stage, desktopVersion = package.Version, compatibilityWarning,
                            nativeVersion, testedNativeVersion, nativeCompatibilityWarning, desktopPid = ordinaryDesktop.Id });
                        return 0;
                    }
                    stage = "desktop-switch-preflight";
                    await VerifyBridgeAsync(http, bridge);
                    await PreflightAsync(gateway, bridge, wsHandler);
                    Require(await FindDesktopAsync() == package, "Установленный Codex Desktop изменился. Повтори проверку перед переключением.");
                    RequireRegisteredAppExecLink(activationAlias);
                    RequireUnchangedBridge(qualification, bridge);
                    var latest = ObserveOrdinaryDesktop(package, identity.User!);
                    Require(latest == ordinaryDesktop, "Владелец Codex Desktop изменился. Повтори запуск в общем режиме.");
                    stage = "desktop-switch-exit";
                    try { DesktopRestartManager.Shutdown(latest.Id, latest.StartedAtUtc, latest.SessionId); }
                    catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                    {
                        throw new LauncherRefusal($"Windows не подтвердила штатный выход Codex Desktop (PID {latest.Id}). Если доступен пункт «Выход», заверши приложение через него и повтори запуск в общем режиме.", error);
                    }
                    await WaitForDesktopExitAsync(package);
                    stage = "desktop-switch-readback";
                    await VerifyBridgeAsync(http, bridge);
                    await PreflightAsync(gateway, bridge, wsHandler);
                    RequireUnchangedBridge(qualification, bridge);
                }

                stage = "desktop-existing-process";
                if (DesktopRunning(package.InstallLocation))
                {
                    if (!logon) throw new LauncherRefusal("Codex Desktop уже открылся. Для общего режима сначала закрой его через Выход.");
                    TryWriteStatus(statusPath, new { phase = "desktop-already-active", stage, desktopVersion = package.Version, compatibilityWarning,
                        nativeVersion, testedNativeVersion, nativeCompatibilityWarning });
                    stage = "gateway-dispose";
                    return 0;
                }
                var previousConnections = gateway.AcceptedConnections;
                stage = "desktop-create-process-alias";
                RequireRegisteredAppExecLink(activationAlias);
                gateway.UseProxyExecutableResolver(bridge.NativePackage.CreateProxyExecutableResolver(bridge.Home,
                    bridge.TestedNativeVersion, qualification.NativeSha256));
                var start = new ProcessStartInfo(activationAlias) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(activationAlias)! };
                foreach (var key in start.Environment.Keys.Where(key => key.StartsWith("CODEX_", StringComparison.OrdinalIgnoreCase)).ToArray())
                    start.Environment.Remove(key);
                start.Environment["CODEX_APP_SERVER_WS_URL"] = gateway.Url.AbsoluteUri;
                var recordOwner = IsInstalledLauncher(qualification);
                using var launchProcess = Process.GetCurrentProcess();
                if (recordOwner)
                    TryWriteStatus(DesktopOwnerPath, new { launcherPid = launchProcess.Id, launcherStartedAtUtc = launchProcess.StartTime.ToUniversalTime(), sessionId = launchProcess.SessionId });
                using var process = Process.Start(start) ?? throw new LauncherRefusal("Windows не запустила Codex Desktop.");
                if (recordOwner) RecordSharedDesktopOwner(process, launchProcess.SessionId);
                stage = "desktop-connect";
                var windowExit = process.WaitForExitAsync();
                var connected = false;
                using var readiness = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                try
                {
                    while (!windowExit.IsCompleted && (gateway.AcceptedConnections <= previousConnections || gateway.ActiveConnections == 0))
                        await Task.Delay(150, readiness.Token);
                    Require(!windowExit.IsCompleted, "Codex Desktop завершился до подключения к общему App Server.");
                    connected = true;
                    TryWriteStatus(statusPath, new { phase = "connected", stage, desktopVersion = package.Version, compatibilityWarning,
                        nativeVersion, testedNativeVersion, nativeCompatibilityWarning, bridge.Pid, desktopPid = process.Id,
                        supportsSharedRestart = recordOwner });
                }
                catch (OperationCanceledException)
                {
                    TryWriteStatus(statusPath, new { phase = "connection-not-confirmed", stage, desktopVersion = package.Version, compatibilityWarning,
                        nativeVersion, testedNativeVersion, nativeCompatibilityWarning, bridge.Pid, desktopPid = process.Id });
                    Show("Подключение Desktop к общему App Server не подтвердилось. Можно закрыть Desktop через Выход и открыть его обычным ярлыком.");
                }
                stage = "desktop-wait-exit";
                var restartShared = recordOwner && connected && identity.User is { } user &&
                    await WaitForSharedRestartAsync(process, windowExit, user, package, qualification, gateway, http, wsHandler);
                await windowExit;
                TryWriteStatus(statusPath, new { phase = "desktop-exited", stage, desktopVersion = package.Version, compatibilityWarning,
                    nativeVersion, testedNativeVersion, nativeCompatibilityWarning, bridge.Pid, desktopPid = process.Id });
                stage = "gateway-dispose";
                if (!restartShared) return 0;
                logon = false;
                alreadyRunning = false;
                ordinaryDesktop = null;
            }
        }
        catch (Exception error)
        {
            var refusal = error as LauncherRefusal;
            var notice = refusal?.Message ?? "Не удалось запустить Codex через общий App Server. Можно открыть его обычным ярлыком.";
            var cause = refusal?.InnerException ?? error;
            var exceptionType = cause.GetType().Name;
            var hResult = $"0x{cause.HResult:X8}";
            int? nativeErrorCode = cause is Win32Exception windowsError ? windowsError.NativeErrorCode : null;
            if (stage != "desktop-switch-authority")
                TryWriteStatus(statusPath, new { phase = "refused", stage, exceptionType, hResult, nativeErrorCode, error = notice });
            if (!preflightOnly && !logon)
            {
                var windowsCode = nativeErrorCode is null ? "" : $", Win32 {nativeErrorCode}";
                Show($"{notice}\n\nЭтап {stage}. {exceptionType}, HRESULT {hResult}{windowsCode}.");
            }
            return 1;
        }
    }

    private static async Task<(BridgeProfile Bridge, Gateway Gateway)> PrepareAsync(
        Qualification qualification, bool waitForLogon, HttpClient http, HttpMessageInvoker connection, Action<string> reportStage)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return await OpenVerifiedGatewayAsync(qualification, http, connection, reportStage);
            }
            catch (Exception error) when (waitForLogon && watch.Elapsed < TimeSpan.FromSeconds(100)
                && error is IOException or HttpRequestException or InvalidOperationException or ArgumentException)
            {
                await Task.Delay(TimeSpan.FromSeconds(4));
            }
        }
    }

    private static void Show(string message) => MessageBoxW(IntPtr.Zero, message, WindowTitle, 0x30);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr window, string text, string caption, uint type);
}
