using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Xml.Linq;

internal static partial class Program
{
    private const string PackageFamily = "OpenAI.Codex_2p2nqsd0c76g0";
    private const string WindowTitle = "Codex Desktop — общий App Server";
    private static readonly string InstallDirectory = AppContext.BaseDirectory;
    private static readonly string StatusPath = Path.Combine(InstallDirectory, "status.json");
    private static readonly string PreflightStatusPath = Path.Combine(InstallDirectory, "preflight-status.json");
    private static readonly string DesktopOwnerPath = Path.Combine(ManagedWindowsRoot, "desktop-owner.json");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed record Qualification(string DescriptorPath, string DesktopVersion, string NativeSha256, string? NativeVersion = null);
    private sealed record AppPackage(string PackageFamilyName, string Version, string InstallLocation);
    private sealed record BridgeProfile(int Pid, int Port, string Home, ManagedAppServerPackage NativePackage, string Socket,
        Version? TestedNativeVersion, bool NativeVersionUntested, DateTime? StartedAtUtc = null);
    private sealed class LauncherRefusal(string message, Exception? cause = null) : InvalidOperationException(message, cause);

    [STAThread]
    private static async Task<int> Main(string[] args)
    {
        if (args is ["--close-update-blockers", var configuration, var mode, var daemonState, var pinKind, var pin])
            return await CloseUpdateBlockersAsync(configuration, mode, daemonState, pinKind, pin);
        if (args is ["--verify-app-server-stopped", var stoppedConfiguration] &&
            IsInstalledLauncherConfiguration(stoppedConfiguration))
            return await CheckAppServerStoppedAsync();
        if (args is ["--check-update-idle", var installedLauncher])
            return await CheckUpdateIdleAsync(installedLauncher);
        if (args is ["--check-update-idle", var launcher, "--packaged-app-server-sha256", var sha256])
            return await CheckUpdateIdleAsync(launcher, packagedAppServerSha256: sha256);
        if (args is ["--check-app-server-update-idle", var nativeLauncher])
            return await CheckUpdateIdleAsync(nativeLauncher, nativeUpdate: true);
        if (args is ["--check-app-server-update-idle", var selectedLauncher, "--selected-app-server-sha256", var selectedSha256])
            return await CheckUpdateIdleAsync(selectedLauncher, nativeUpdate: true, selectedAppServerSha256: selectedSha256);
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
                var bridge = ReadBridge(qualification, reportStage);
                reportStage("bridge-health");
                await VerifyBridgeAsync(http, bridge);
                reportStage("gateway-listen");
                var gateway = Gateway.Start(bridge.NativePackage.Executable, bridge.Home, bridge.Socket);
                try
                {
                    reportStage("gateway-preflight");
                    await PreflightAsync(gateway, bridge, connection);
                    return (bridge, gateway);
                }
                catch (Exception error)
                {
                    await gateway.DisposeAsync();
                    throw new LauncherRefusal("App Server запущен, но проверка общего подключения не прошла. Открой Desktop обычным ярлыком.", error);
                }
            }
            catch (Exception error) when (waitForLogon && watch.Elapsed < TimeSpan.FromSeconds(100)
                && error is IOException or HttpRequestException or InvalidOperationException or ArgumentException)
            {
                await Task.Delay(TimeSpan.FromSeconds(4));
            }
        }
    }

    private static async Task<AppPackage> FindDesktopAsync()
    {
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var value in new[] { "-NoProfile", "-NonInteractive", "-Command",
            "$p=@(Get-AppxPackage -Name 'OpenAI.Codex' | Where-Object PackageFamilyName -eq 'OpenAI.Codex_2p2nqsd0c76g0'); if($p.Count -ne 1){exit 3}; [pscustomobject]@{PackageFamilyName=$p[0].PackageFamilyName;Version=$p[0].Version.ToString();InstallLocation=$p[0].InstallLocation}|ConvertTo-Json -Compress" })
            start.ArgumentList.Add(value);
        using var process = Process.Start(start) ?? throw new LauncherRefusal("Не удалось найти установленный Codex Desktop.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        Require(process.ExitCode == 0, "Зарегистрированный пакет Codex Desktop не найден.");
        var package = JsonSerializer.Deserialize<AppPackage>(await output, JsonOptions);
        Require(package?.PackageFamilyName == PackageFamily && Path.IsPathFullyQualified(package.InstallLocation), "Пакет Codex Desktop не распознан.");
        return package!;
    }

    private static string DesktopApplicationAlias(AppPackage package)
    {
        var root = Path.GetFullPath(package.InstallLocation);
        var manifest = XDocument.Load(Path.Combine(root, "AppxManifest.xml"));
        var application = manifest.Root?.Elements().FirstOrDefault(element => element.Name.LocalName == "Applications")?
            .Elements().SingleOrDefault(element => element.Name.LocalName == "Application" && (string?)element.Attribute("Id") == "App");
        var relative = (string?)application?.Attribute("Executable");
        Require(relative is not null && !Path.IsPathRooted(relative), "Исполняемый файл Codex Desktop не найден в манифесте.");
        var executable = Path.GetFullPath(Path.Combine(root, relative!));
        Require(executable.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(executable),
            "Исполняемый файл Codex Desktop не найден.");
        Require(PathEquals(executable, Path.Combine(root, "app", "ChatGPT.exe"))
            && (string?)application!.Attribute("EntryPoint") == "Windows.FullTrustApplication",
            "Описание установленного приложения Codex Desktop не совпадает с проверенным.");
        return RegisteredDesktopAlias(application!);
    }

    private static bool DesktopRunning(string installLocation)
    {
        var prefix = Path.Combine(Path.GetDirectoryName(installLocation)!, "OpenAI.Codex_");
        var session = Process.GetCurrentProcess().SessionId;
        foreach (var process in Process.GetProcessesByName("ChatGPT"))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId == session && (process.MainModule?.FileName is not { } path || path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                        return true;
                }
                catch (InvalidOperationException) when (process.HasExited) { }
                catch (System.ComponentModel.Win32Exception) when (process.SessionId == session) { return true; }
            }
        }
        return false;
    }

    private static BridgeProfile ReadBridge(Qualification qualification, Action<string> reportStage, bool requireBridgeOwner = true,
        bool requireTestedPackage = false)
    {
        reportStage("bridge-configuration");
        Require(Path.IsPathFullyQualified(qualification.DescriptorPath), "Не указан путь к настройкам установленного Bridge.");
        using var descriptor = Document(qualification.DescriptorPath);
        var installation = descriptor.RootElement;
        using var settings = Document(installation.GetProperty("settings").GetString()!);
        var config = settings.RootElement;
        var port = config.GetProperty("port").GetInt32();
        Require(!config.GetProperty("preview").GetBoolean() && config.GetProperty("nativeEnabled").GetBoolean()
            && config.GetProperty("startDaemon").GetBoolean() && config.GetProperty("nativeObservationMode").GetString() == "shared"
            && port is >= 1024 and <= 65535,
            "Установленный Bridge не настроен на управляемый App Server.");
        var home = config.GetProperty("codexHome").GetString()!;
        Require(PathEquals(home, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex")),
            "Профиль App Server не совпадает с профилем текущего пользователя.");
        reportStage("app-server-package");
        var native = config.GetProperty("codexExecutable").GetString()!;
        Require(PathEquals(native, Path.Combine(home, "packages", "app-server-daemon", "current", "bin", "codex.exe")),
            "Установленный Bridge указывает на другой экземпляр Codex CLI.");
        Version? testedNativeVersion;
        ManagedAppServerPackage nativePackage;
        bool nativeVersionUntested;
        try
        {
            testedNativeVersion = ReadTestedAppServerVersion(qualification);
            nativePackage = ManagedAppServerPackage.Read(home);
            nativeVersionUntested = nativePackage.IsUntested(testedNativeVersion, qualification.NativeSha256, requireTestedPackage);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception)
        {
            throw new LauncherRefusal("Не удалось подтвердить выбранный пакет App Server. Проверь установленный PC Bridge.", error);
        }
        reportStage("app-server-socket");
        var socket = Path.Combine(home, "app-server-control", "app-server-control.sock");
        Require(Directory.Exists(Path.GetDirectoryName(socket)) && Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(socket)!, Path.GetFileName(socket)).Any(),
            "Не найден сокет управляемого App Server. Убедись, что PC Bridge запущен.");
        if (!requireBridgeOwner) return new BridgeProfile(0, port, home, nativePackage, socket, testedNativeVersion, nativeVersionUntested);
        reportStage("bridge-owner");
        var state = config.GetProperty("stateDirectory").GetString()!;
        Require(PathEquals(state, installation.GetProperty("stateDirectory").GetString()!), "Не распознано хранилище установленного Bridge.");
        using var lease = Document(Path.Combine(state, "instance.lock"));
        Require(lease.RootElement.GetProperty("port").GetInt32() == port, "Не найден рабочий экземпляр PC Bridge.");
        var pid = lease.RootElement.GetProperty("pid").GetInt32();
        using var bridge = Process.GetProcessById(pid);
        var expectedServer = Path.Combine(config.GetProperty("runtimeDirectory").GetString()!, "CodexMobile.Server.exe");
        Require(bridge.MainModule?.FileName is { } image && PathEquals(image, expectedServer), "Не удалось подтвердить владельца порта PC Bridge.");
        return new BridgeProfile(pid, port, home, nativePackage, socket, testedNativeVersion, nativeVersionUntested, bridge.StartTime.ToUniversalTime());
    }

    private static async Task VerifyBridgeAsync(HttpClient http, BridgeProfile bridge)
    {
        try
        {
            var bytes = await http.GetByteArrayAsync($"http://127.0.0.1:{bridge.Port}/healthz");
            using var response = JsonDocument.Parse(bytes);
            Require(response.RootElement.GetProperty("ok").GetBoolean() && response.RootElement.GetProperty("apiVersion").GetInt32() == 1,
                "PC Bridge не подтвердил готовность.");
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
        {
            throw new LauncherRefusal("PC Bridge не отвечает на localhost. Проверь, что Bridge запущен, или открой Desktop обычным ярлыком.", error);
        }
    }

    private static async Task PreflightAsync(Gateway gateway, BridgeProfile bridge, HttpMessageInvoker connection)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var previousConnections = gateway.AcceptedConnections;
        using (var wrongPeer = new ClientWebSocket())
        {
            var wrongPath = new Uri(gateway.Url, "/" + new string('0', 64));
            wrongPeer.Options.CollectHttpResponseDetails = true;
            try { await wrongPeer.ConnectAsync(wrongPath, connection, timeout.Token); }
            catch (WebSocketException) when (wrongPeer.HttpStatusCode == HttpStatusCode.NotFound) { }
            Require(wrongPeer.HttpStatusCode == HttpStatusCode.NotFound && gateway.AcceptedConnections == previousConnections, "Wrong gateway capability was accepted.");
        }

        using var peer = new ClientWebSocket();
        await peer.ConnectAsync(gateway.Url, connection, timeout.Token);
        using var initialized = await RpcAsync(peer, 1, "initialize", new
        {
            clientInfo = new { name = "codex_mobile_shared_desktop", version = "1.0" },
            capabilities = new { experimentalApi = true }
        }, timeout.Token);
        Require(initialized.RootElement.TryGetProperty("codexHome", out var home) && PathEquals(home.GetString()!, bridge.Home),
            "Native App Server profile mismatch.");
        await peer.SendAsync("{\"method\":\"initialized\"}"u8.ToArray().AsMemory(), WebSocketMessageType.Text, true, timeout.Token);
        using var rows = await RpcAsync(peer, 2, "thread/list", new { limit = 1 }, timeout.Token);
        Require(rows.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array, "Native read failed.");
        peer.Abort();
    }

    private static async Task<JsonDocument> RpcAsync(ClientWebSocket peer, int id, string method, object parameters, CancellationToken cancellation)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { id, method, @params = parameters }, JsonOptions);
        await peer.SendAsync(payload.AsMemory(), WebSocketMessageType.Text, true, cancellation);
        var chunk = new byte[8192];
        while (true)
        {
            using var message = new MemoryStream();
            ValueWebSocketReceiveResult frame;
            do
            {
                frame = await peer.ReceiveAsync(chunk.AsMemory(), cancellation);
                Require(frame.MessageType == WebSocketMessageType.Text && message.Length + frame.Count <= 256 * 1024, "Native reply is invalid.");
                message.Write(chunk, 0, frame.Count);
            } while (!frame.EndOfMessage);
            using var document = JsonDocument.Parse(message.ToArray());
            if (!document.RootElement.TryGetProperty("id", out var responseId) || !responseId.TryGetInt32(out var response) || response != id) continue;
            return JsonDocument.Parse(document.RootElement.GetProperty("result").GetRawText());
        }
    }

    private static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions) ?? throw new LauncherRefusal("Файл настроек запуска не распознан.");
    private static JsonDocument Document(string path) => JsonDocument.Parse(File.ReadAllText(path));
    private static bool PathEquals(string left, string right) => Path.GetFullPath(left).Equals(Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
    private static void Require(bool condition, string message) { if (!condition) throw new LauncherRefusal(message); }

    private static void TryWriteStatus(string path, object status)
    {
        try { WriteStatus(path, status); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void WriteStatus(string path, object status)
    {
        var file = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(file, JsonSerializer.Serialize(new { time = DateTimeOffset.Now, status }, JsonOptions));
            File.Move(file, path, overwrite: true);
        }
        finally { File.Delete(file); }
    }

    private static void Show(string message) => MessageBoxW(IntPtr.Zero, message, WindowTitle, 0x30);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr window, string text, string caption, uint type);
}
