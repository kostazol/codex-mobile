using System.Diagnostics;
using System.Runtime.InteropServices;
using CodexMobile.Host;

namespace CodexMobile.Bridge;

internal sealed partial class StatusWindow : Form
{
    private enum UpdateChoice { Bridge, AppServer, Both }

    private readonly string settingsFile;
    private readonly BackendSupervisor supervisor;
    private readonly CodexLauncher launcher;
    private readonly PhoneManagement phones;
    private readonly Button startCodex = BridgeUi.Button(UiText.Text("Start ChatGPT Desktop", "Запустить ChatGPT Desktop"), primary: true, glyph: "\uE768");
    private readonly Button switchCodex = BridgeUi.Button(UiText.RestartInSharedMode, glyph: "\uE72C");
    private readonly Button restart = BridgeUi.Button(UiText.RestartBridge, quiet: true, glyph: "\uE72C");
    private readonly NumericUpDown port = new() { Minimum = 1024, Maximum = 65535 };
    private readonly Button checkUpdates = BridgeUi.Button(CheckCaption, quiet: true, glyph: "\uE72C");
    private readonly Button installBridge = BridgeUi.Button("", primary: true);
    private readonly Button installAppServer = BridgeUi.Button("", primary: true);
    private readonly Button installBoth = BridgeUi.Button(UiText.Text("Update both", "Обновить оба"), primary: true, glyph: "\uE896");
    private readonly CheckBox downloadUpdates = new BridgeUi.Switch(UiText.Text("Download updates in the background", "Загружать обновления заранее"));
    private static string CheckCaption => UiText.Text("Check now", "Проверить");
    private bool releaseChecked;
    private bool checkFailed;
    private DesktopConnectionState desktop;
    private string? untested;
    private readonly System.Windows.Forms.Timer versionTimer = new() { Interval = 60000 };
    private readonly System.Windows.Forms.Timer releaseTimer = new() { Interval = 30 * 60 * 1000 };
    private readonly CancellationTokenSource lifetime = new();
    private readonly string? installedVersion;
    private readonly AppServerCompatibility? installedCompatibility;
    private readonly bool showManagedVersions;
    private readonly bool hasUpdateChannel;
    private readonly BridgeUpdateCache? updateCache;
    private BridgeReleaseCandidate? candidate;
    private ManagedAppServerStatus appServer = ManagedAppServerStatus.Unknown;
    private Task<ManagedAppServerStatus>? appServerRead;
    private CancellationTokenSource? backgroundDownload;
    private Task? backgroundPreparation;
    private string? preparedAppServerDirectory;
    private bool automaticDownload;
    private bool updateDownloaded;
    private bool backgroundDownloadFailed;
    private bool checkingUpdates;
    private bool updating;
    private bool changingPort;
    private bool restarting;
    private bool startingCodex;
    private bool stopping;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool AllowClose { get; set; }

    public event Action<string>? UntestedAppServerObserved;

    public StatusWindow(HostSettings settings, string settingsFile, BackendSupervisor supervisor, CodexLauncher launcher, LoginStartup startup, Icon appIcon, Func<Task> exit)
    {
        this.supervisor = supervisor;
        this.launcher = launcher;
        this.settingsFile = settingsFile;
        var supportedInstall = CodexLauncher.IsInstalledBridge(settings, settingsFile);
        HasSharedModeRestart = CodexLauncher.CanRestartInSharedMode(settings, settingsFile);
        installedVersion = supportedInstall ? ReadInstalledVersion() : null;
        showManagedVersions = supportedInstall && settings.NativeEnabled;
        installedCompatibility = showManagedVersions ? AppServerCompatibility.LoadInstalled() : null;
        hasUpdateChannel = installedVersion is not null && BridgeReleaseClient.HasInstalledChannel;
        if (hasUpdateChannel)
        {
            updateCache = BridgeUpdateCache.CreateDefault();
            automaticDownload = BridgeUpdatePreferences.Load(settingsFile);
        }
        Text = "Codex Mobile Bridge" + (settings.Preview ? " — Preview" : "");
        Icon = appIcon;
        SuspendLayout();
        Font = new Font("Segoe UI", 10);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        phones = new PhoneManagement(supervisor, ShowAddPhone);
        port.Value = settings.Port;
        switchCodex.Visible = HasSharedModeRestart;
        switchCodex.Click += async (_, _) => await SwitchCodexAsync();
        startCodex.Click += async (_, _) => await StartCodexAsync();
        restart.Click += async (_, _) => await RestartAsync();
        downloadUpdates.Checked = automaticDownload;
        downloadUpdates.CheckedChanged += (_, _) => ChangeAutomaticDownload();
        checkUpdates.Click += async (_, _) => await CheckForUpdatesAsync();
        installBridge.Click += async (_, _) => await InstallUpdateAsync(UpdateChoice.Bridge);
        installAppServer.Click += async (_, _) => await InstallUpdateAsync(UpdateChoice.AppServer);
        installBoth.Click += async (_, _) => await InstallUpdateAsync(UpdateChoice.Both);
        BuildOverview(settings, startup, exit);
        UpdatePhoneAddress();
        UpdateVersionLabels(null);
        UpdateSnapshot(supervisor.Snapshot);
        ResumeLayout(true);
        VisibleChanged += async (_, _) =>
        {
            if (!Visible) { SavePlacement(); return; }
            UpdatePhoneAddress();
            if (stopping) return;
            await RefreshAppServerAsync();
        };
        versionTimer.Tick += async (_, _) => await RefreshAppServerAsync();
        releaseTimer.Tick += async (_, _) => await CheckForUpdatesAsync(reportResult: false);
        Disposed += ReleaseVersionResources;
        FormClosing += (_, e) =>
        {
            SavePlacement();
            if (!AllowClose && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        };
    }

    public void StartVersionMonitoring()
    {
        if (installedCompatibility is not null)
        {
            versionTimer.Start();
            BeginInvoke((Action)(async () => await RefreshAppServerAsync()));
        }
        if (hasUpdateChannel)
        {
            releaseTimer.Start();
            BeginInvoke((Action)(async () => await CheckForUpdatesAsync(reportResult: false)));
        }
    }

    private void ReleaseVersionResources(object? sender, EventArgs args)
    {
        Disposed -= ReleaseVersionResources;
        versionTimer.Dispose();
        releaseTimer.Dispose();
        hints.Dispose();
        port.Dispose();
        CancelBackgroundDownload();
        lifetime.Cancel();
        lifetime.Dispose();
    }

    public void ShowConnection() => SelectSection(HasVersionPanel ? Section.Updates : Section.Connection);

    public void ShowDesktopConnection(DesktopConnectionState state)
    {
        desktop = state;
        UpdateActions();
    }

    public bool HasVersionPanel => showManagedVersions || hasUpdateChannel;

    public bool HasSharedModeRestart { get; }
    private bool CanUseConnectionActions => !stopping && !startingCodex && !updating && !restarting && !changingPort;
    private bool CanUseUpdateActions => CanUseConnectionActions && !checkingUpdates;
    private string ConnectionActionNote()
    {
        if (stopping) return UiText.Text("Bridge is stopping.", "Bridge останавливается.");
        if (startingCodex) return UiText.Text("Bridge is opening Desktop.", "Bridge запускает Desktop.");
        return string.Empty;
    }
    public bool CanStartCodex => CanUseConnectionActions && !desktop.Running && !launcher.IsRunning();
    public bool CanSwitchCodex => HasSharedModeRestart && CanUseConnectionActions && (desktop.Running || launcher.IsRunning());
    public bool Shared => desktop.Mode == DesktopMode.Shared;

    private void ShowAddPhone()
    {
        if (stopping || supervisor.Snapshot.Phase != BridgePhase.Ready) return;
        using var pairing = new AddPhoneDialog(supervisor.Settings, settingsFile);
        pairing.ShowDialog(this);
        if (IsDisposed) return;
        UpdatePhoneAddress();
        _ = phones.RefreshAsync();
    }

    private void UpdatePhoneAddress()
    {
        var client = new BridgePairingClient(supervisor.Settings, settingsFile, Path.Combine(AppContext.BaseDirectory, "CodexMobileBridge.exe"));
        var origin = client.ReadConfiguredOrigin();
        copyPhone.Enabled = origin is not null;
        phoneAddress.Text = origin ?? UiText.Text("Set during pairing", "Указывается при привязке");
        hints.SetToolTip(phoneAddress, phoneAddress.Text);
    }

    public void CopyLocalAddress()
    {
        try { Clipboard.SetText(supervisor.Settings.Address); }
        catch (ExternalException) { MessageBox.Show(this, UiText.Text("Windows could not copy. Try again.", "Windows не удалось скопировать. Попробуйте ещё раз."), Text); }
    }

    public void UpdateSnapshot(BridgeSnapshot value)
    {
        if (stopping) return;
        status.Text = UiText.Phase(value.Phase, HasSharedModeRestart);
        phase = value.Phase;
        localAddress.Text = supervisor.Settings.Address;
        phones.Observe(value);
        UpdateActions();
    }

    public void SetStopping()
    {
        stopping = true;
        versionTimer.Stop();
        releaseTimer.Stop();
        CancelBackgroundDownload();
        lifetime.Cancel();
        status.Text = UiText.Text("Stopping bridge…", "Остановка подключения…");
        phones.SetStopping();
        UpdateActions();
    }

    public async Task RestartAsync()
    {
        if (!CanUseConnectionActions) return;
        restarting = true;
        UpdateActions();
        try { await supervisor.RestartAsync(); }
        finally { restarting = false; if (!IsDisposed) UpdateActions(); }
    }

    public Task StartCodexAsync() => LaunchCodexAsync(switchToShared: false);

    public Task SwitchCodexAsync() => LaunchCodexAsync(switchToShared: true);

    private async Task LaunchCodexAsync(bool switchToShared)
    {
        if (switchToShared ? !CanSwitchCodex : !CanStartCodex) return;
        var restartShared = switchToShared && desktop.Mode == DesktopMode.Shared;
        startingCodex = true;
        UpdateActions();
        try
        {
            if (restartShared) await launcher.RestartSharedAsync(supervisor.Settings, settingsFile);
            else if (switchToShared) await launcher.RestartInSharedModeAsync(supervisor.Settings, settingsFile);
            else await launcher.StartFromBridgeAsync(supervisor.Settings, settingsFile);
        }
        catch (SharedDesktopLauncherUnavailableException) when (restartShared)
        {
            MessageBox.Show(this, UiText.Text("Could not verify the shared Desktop launcher. Check Desktop and the installed Bridge version.",
                "Не удалось подтвердить общий сеанс Desktop. Проверьте его состояние и установленную версию Bridge."), Text);
        }
        catch (SharedDesktopLauncherUnavailableException)
        {
            MessageBox.Show(this, UiText.Text("The shared Desktop launcher could not start. Run Setup to repair the Bridge installation.",
                "Не удалось запустить Desktop через общий App Server. Восстановите установку Bridge через Setup."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch { MessageBox.Show(this, UiText.Text("Windows could not launch the registered ChatGPT Desktop app.", "Windows не удалось запустить установленный ChatGPT Desktop."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }
        finally { startingCodex = false; if (!IsDisposed) UpdateActions(); }
    }

    private async Task ChangePortAsync()
    {
        if (!CanUseConnectionActions) return;
        changingPort = true;
        UpdateActions();
        try { await supervisor.ChangePortAsync(decimal.ToInt32(port.Value), settingsFile); }
        catch (BridgeConflictException)
        {
            MessageBox.Show(this, UiText.Text("This port is busy. Choose another port.", "Этот порт занят. Выберите другой порт."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch
        {
            if (!stopping) MessageBox.Show(this, UiText.Text("The port could not be saved and started. The previous port is selected. Check the Bridge status.", "Не удалось сохранить и запустить порт. Выбран прежний порт. Проверьте состояние Bridge."), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            changingPort = false;
            if (!IsDisposed)
            {
                port.Value = supervisor.Settings.Port;
                UpdateSnapshot(supervisor.Snapshot);
            }
        }
    }

    private void UpdateActions()
    {
        if (IsDisposed) return;
        startCodex.Enabled = CanStartCodex;
        switchCodex.Enabled = CanSwitchCodex;
        restart.Enabled = editPort.Enabled = port.Enabled = CanUseConnectionActions;
        checkUpdates.Enabled = hasUpdateChannel && CanUseUpdateActions;
        downloadUpdates.Enabled = !stopping;
        installBridge.Enabled = installAppServer.Enabled = installBoth.Enabled = hasUpdateChannel && CanUseUpdateActions;
        RenderOverview();
    }

    private string DownloadStatus()
    {
        if (backgroundDownload is not null)
            return updateDownloaded
                ? UiText.Text("Downloading App Server…", "Загружается App Server…")
                : UiText.Text("Downloading Setup…", "Загружается установщик…");
        if (preparedAppServerDirectory is not null)
            return UiText.Text("Setup and App Server are downloaded.", "Установщик и App Server загружены.");
        if (backgroundDownloadFailed && automaticDownload)
            return updateDownloaded
                ? UiText.Text("Setup is downloaded. Bridge will retry the App Server download.", "Установщик загружен. Bridge повторит загрузку App Server.")
                : UiText.Text("Setup download paused. Bridge will retry.", "Загрузка установщика прервалась. Bridge попробует снова.");
        return updateDownloaded ? UiText.Text("Setup is downloaded.", "Установщик загружен.") : "";
    }

    private static string? ReadInstalledVersion()
    {
        try
        {
            var marker = new FileInfo(Path.Combine(AppContext.BaseDirectory, "bridge-release.version"));
            if (!marker.Exists || marker.Length is < 1 or > 64 || marker.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            var version = File.ReadAllText(marker.FullName).Trim();
            return BridgeReleaseClient.TryCompareVersions(version, version, out _) ? version : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private void UpdateVersionLabels(string? untestedVersion)
    {
        untested = untestedVersion;
        warning.Text = untestedVersion is null ? "" : UiText.UntestedAppServer(untestedVersion);
    }

    private async Task RefreshAppServerAsync()
    {
        if (!showManagedVersions || stopping || IsDisposed) return;
        var read = appServerRead ??= ManagedAppServerStatus.ReadAsync(supervisor.Settings, lifetime.Token);
        try
        {
            var observed = await read;
            if (stopping || IsDisposed) return;
            appServer = observed;
            var untestedVersion = installedCompatibility is { } tested ? observed.UntestedVersion(tested.Version) : null;
            UpdateVersionLabels(untestedVersion);
            UpdateActions();
            PrepareUpdate();
            if (untestedVersion is not null) UntestedAppServerObserved?.Invoke(untestedVersion);
        }
        catch (OperationCanceledException) when (stopping || IsDisposed) { }
        finally { if (ReferenceEquals(appServerRead, read)) appServerRead = null; }
    }

    private bool CanInstall(BridgeReleaseCandidate release, UpdateChoice choice)
    {
        var availability = appServer.AvailableUpdates(release, installedVersion, installedCompatibility);
        return choice switch
        {
            UpdateChoice.Bridge => availability.Bridge,
            UpdateChoice.AppServer => availability.AppServer,
            UpdateChoice.Both => availability.Both,
            _ => false
        };
    }

    private async Task CheckForUpdatesAsync(bool reportResult = true)
    {
        if (!checkUpdates.Enabled) return;
        checkingUpdates = true;
        UpdateActions();
        var checkedRelease = false;
        try
        {
            using var client = BridgeReleaseClient.CreateDefault();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
            checkUpdates.Text = UiText.Text("Checking GitHub…", "Проверяем GitHub…");
            var release = await client.FindLatestAsync(deadline.Token);
            if (IsDisposed || stopping || updating) return;
            await RefreshAppServerAsync();
            if (IsDisposed || stopping || updating) return;
            if (candidate != release)
            {
                CancelBackgroundDownload();
                updateDownloaded = false;
                preparedAppServerDirectory = null;
            }
            candidate = release;
            backgroundDownloadFailed = false;
            releaseChecked = checkedRelease = true;
            checkFailed = false;
            if (reportResult && Visible && (release is null || !Enum.GetValues<UpdateChoice>().Any(choice => CanInstall(release, choice))))
            {
                MessageBox.Show(this, UiText.Text("No verified newer update is available for this installation.", "Для этой установки нет подтверждённого более свежего обновления."), Text);
            }
        }
        catch (Exception error) when (IsUpdateFailure(error))
        {
            checkFailed = true;
            if (reportResult && !IsDisposed && Visible && CanUseConnectionActions) ReportUpdateFailure(error);
        }
        finally
        {
            checkingUpdates = false;
            RestoreUpdateActions();
            if (checkedRelease) PrepareUpdate();
        }
    }

    private void ChangeAutomaticDownload()
    {
        var enabled = downloadUpdates.Checked;
        if (automaticDownload == enabled) return;
        try { BridgeUpdatePreferences.Save(settingsFile, enabled); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            downloadUpdates.Checked = automaticDownload;
            MessageBox.Show(this, UiText.Text("Bridge could not save the download preference.", "Bridge не удалось сохранить настройку загрузки."), Text);
            return;
        }

        automaticDownload = enabled;
        backgroundDownloadFailed = false;
        if (enabled) PrepareUpdate();
        else CancelBackgroundDownload();
        UpdateActions();
    }

    private void PrepareUpdate()
    {
        if (!automaticDownload || stopping || IsDisposed || checkingUpdates || updating ||
            backgroundDownload is not null || backgroundDownloadFailed ||
            candidate is not { } release || updateCache is null ||
            !Enum.GetValues<UpdateChoice>().Any(choice => CanInstall(release, choice))) return;
        if (updateDownloaded && (preparedAppServerDirectory is not null || !HasAppServerUpdate(release))) return;
        backgroundPreparation = DownloadUpdateInBackgroundAsync(release, updateCache);
    }

    private bool HasAppServerUpdate(BridgeReleaseCandidate release) =>
        CanInstall(release, UpdateChoice.AppServer) || CanInstall(release, UpdateChoice.Both);

    private async Task DownloadUpdateInBackgroundAsync(BridgeReleaseCandidate release, BridgeUpdateCache cache)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        backgroundDownload = request;
        UpdateActions();
        try
        {
            var executable = await cache.GetOrDownloadAsync(release, request.Token);
            if (!ReferenceEquals(backgroundDownload, request)) return;
            updateDownloaded = true;
            if (release.AppServer is { } pin && HasAppServerUpdate(release))
            {
                UpdateActions();
                var prepared = await PrepareAppServerAsync(executable, pin, request.Token);
                if (ReferenceEquals(backgroundDownload, request)) preparedAppServerDirectory = prepared;
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (IsUpdateFailure(error))
        {
            if (ReferenceEquals(backgroundDownload, request)) backgroundDownloadFailed = true;
        }
        finally
        {
            if (ReferenceEquals(backgroundDownload, request))
            {
                backgroundDownload = null;
                backgroundPreparation = null;
                if (!IsDisposed && !stopping) UpdateActions();
            }
        }
    }

    private void CancelBackgroundDownload()
    {
        var request = backgroundDownload;
        backgroundDownload = null;
        backgroundPreparation = null;
        request?.Cancel();
    }

    private async Task InstallUpdateAsync(UpdateChoice choice)
    {
        if (!CanUseUpdateActions || candidate is not { } release || updateCache is null || !CanInstall(release, choice)) return;
        updating = true;
        UpdateActions();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(20));
        try
        {
            if (choice != UpdateChoice.Bridge) await RefreshAppServerAsync();
            if (IsDisposed || stopping) return;
            if (!CanInstall(release, choice))
            {
                MessageBox.Show(this, UiText.Text("App Server version changed or could not be verified. Check for updates again.", "Версия App Server изменилась или не подтверждена. Проверьте обновления ещё раз."), Text);
                return;
            }

            var pending = choice != UpdateChoice.Bridge && backgroundDownload is not null ? backgroundPreparation : null;
            checkUpdates.Text = UiText.Text("Downloading…", "Скачиваем…");
            if (pending is not null) await pending.WaitAsync(deadline.Token);

            var executable = await updateCache.GetOrDownloadAsync(release, deadline.Token);
            if (IsDisposed || stopping) return;
            var previousPreparationFailed = updateDownloaded && backgroundDownloadFailed;
            updateDownloaded = true;
            var prepared = choice == UpdateChoice.Bridge ? null : preparedAppServerDirectory ?? CachedAppServerHint(executable);
            if (choice != UpdateChoice.Bridge && automaticDownload && prepared is null && !previousPreparationFailed)
            {
                checkUpdates.Text = UiText.Text("Preparing App Server…", "Подготавливаем App Server…");
                try
                {
                    prepared = preparedAppServerDirectory = await PrepareAppServerAsync(executable, release.AppServer!, deadline.Token);
                    backgroundDownloadFailed = false;
                }
                catch (Exception error) when (!deadline.IsCancellationRequested && IsUpdateFailure(error))
                {
                    backgroundDownloadFailed = true;
                }
                executable = await updateCache.GetOrDownloadAsync(release, deadline.Token);
            }
            if (IsDisposed || stopping) return;

            var setup = new ProcessStartInfo(executable)
            {
                WorkingDirectory = Path.GetDirectoryName(executable)!,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            setup.ArgumentList.Add("-ShowUpdateUi");
            if (choice != UpdateChoice.AppServer) setup.ArgumentList.Add("-Update");
            if (choice != UpdateChoice.Bridge)
            {
                setup.ArgumentList.Add("-UpdateAppServer");
                AddAppServerPin(setup, release.AppServer!);
                if (prepared is not null)
                {
                    setup.ArgumentList.Add("-PreparedAppServerDirectory");
                    setup.ArgumentList.Add(prepared);
                }
            }
            using var installer = Process.Start(setup) ?? throw new InvalidOperationException("Setup did not start.");
            checkUpdates.Text = UiText.Text("Setup is open…", "Открыт установщик…");
            await installer.WaitForExitAsync(lifetime.Token);
            if (IsDisposed || stopping) return;
            await RefreshAppServerAsync();
        }
        catch (Exception error) when (IsUpdateFailure(error)) { ReportUpdateFailure(error); }
        finally { updating = false; RestoreUpdateActions(); }
    }

    private static async Task<string> PrepareAppServerAsync(string executable, AppServerCompatibility pin, CancellationToken ct)
    {
        var storage = Path.GetDirectoryName(executable)!;
        var prepared = AppServerPreparationDirectory(executable);
        var cancellationName = @"Local\CodexMobile.AppServerPrepare." + Guid.NewGuid().ToString("N");
        using var cancellation = new EventWaitHandle(false, EventResetMode.ManualReset, cancellationName);
        var setup = new ProcessStartInfo(executable) { WorkingDirectory = storage, UseShellExecute = false, CreateNoWindow = true };
        setup.ArgumentList.Add("-PrepareAppServer");
        setup.ArgumentList.Add("-PreparedAppServerDirectory");
        setup.ArgumentList.Add(prepared);
        setup.ArgumentList.Add("-PreparationCancelEvent");
        setup.ArgumentList.Add(cancellationName);
        setup.ArgumentList.Add("-NonInteractive");
        AddAppServerPin(setup, pin);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(15));
        using var signal = deadline.Token.Register(() => cancellation.Set());
        deadline.Token.ThrowIfCancellationRequested();
        using var process = Process.Start(setup) ?? throw new InvalidOperationException("Setup did not start.");
        try { await process.WaitForExitAsync(deadline.Token); }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            using var acknowledgement = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try { await process.WaitForExitAsync(acknowledgement.Token); }
            catch (OperationCanceledException) when (acknowledgement.IsCancellationRequested) { }
            ct.ThrowIfCancellationRequested();
            throw new BridgeReleaseException(BridgeReleaseError.Unavailable);
        }
        ct.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new BridgeReleaseException(BridgeReleaseError.Unavailable);
        return prepared;
    }

    private static string AppServerPreparationDirectory(string executable) => Path.Combine(Path.GetDirectoryName(executable)!, "AppServer");

    private static string? CachedAppServerHint(string executable)
    {
        var directory = AppServerPreparationDirectory(executable);
        // Setup verifies the recorded pin and inventory again before installing.
        return File.Exists(Path.Combine(directory, "prepared.json")) ? directory : null;
    }

    private static void AddAppServerPin(ProcessStartInfo setup, AppServerCompatibility pin)
    {
        setup.ArgumentList.Add("-ExpectedAppServerVersion");
        setup.ArgumentList.Add(pin.Version);
        setup.ArgumentList.Add("-ExpectedAppServerSha256");
        setup.ArgumentList.Add(pin.Sha256);
    }

    private static bool IsUpdateFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception;

    private void ReportUpdateFailure(Exception error)
    {
        if (IsDisposed || stopping) return;
        var message = error is BridgeReleaseException { Error: BridgeReleaseError.AuthenticationRequired }
            ? UiText.Text("Sign in to GitHub with Git Credential Manager or GitHub CLI and check access to the configured update repository.",
                "Войдите в GitHub через Git Credential Manager или GitHub CLI и проверьте доступ к настроенному репозиторию обновлений.")
            : UiText.Text("Bridge could not verify the release or open Setup. Try again from this Windows account.",
                "Не удалось проверить выпуск или открыть установщик Bridge. Повторите из этой учётной записи Windows.");
        MessageBox.Show(this, message, Text);
    }

    private void RestoreUpdateActions()
    {
        if (!IsDisposed)
        {
            checkUpdates.Text = CheckCaption;
            UpdateActions();
        }
    }

}
