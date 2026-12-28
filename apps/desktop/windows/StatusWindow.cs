using System.Diagnostics;
using System.Runtime.InteropServices;
using CodexMobile.Host;

namespace CodexMobile.Bridge;

internal sealed partial class StatusWindow : Form
{
    private readonly string settingsFile;
    private readonly BackendSupervisor supervisor;
    private readonly CodexLauncher launcher;
    private readonly SharedDesktopStartup? desktopStartup;
    private readonly PhoneManagement phones;
    private readonly Button startCodex = BridgeUi.Button(UiText.Text("Start ChatGPT Desktop", "Запустить ChatGPT Desktop"), primary: true, glyph: "\uE768");
    private readonly Button switchCodex = BridgeUi.Button(UiText.RestartInSharedMode, glyph: "\uE72C");
    private readonly Button restart = BridgeUi.Button(UiText.RestartBridge, quiet: true, glyph: "\uE72C");
    private readonly NumericUpDown port = new() { Minimum = 1024, Maximum = 65535 };
    private readonly Button checkUpdates = BridgeUi.Button(CheckCaption, quiet: true, glyph: "\uE72C");
    private readonly Button installBridge = BridgeUi.Button(UiText.Text("Update Bridge", "Обновить Bridge"), primary: true);
    private readonly CheckBox downloadUpdates = new BridgeUi.Switch(UiText.Text("Download updates in the background", "Загружать обновления заранее"));
    private static string CheckCaption => UiText.Text("Check now", "Проверить");
    private bool releaseChecked;
    private bool checkFailed;
    private DesktopConnectionState desktop;
    private bool compatibilityAttention;
    private readonly System.Windows.Forms.Timer versionTimer = new() { Interval = 60000 };
    private readonly System.Windows.Forms.Timer releaseTimer = new() { Interval = 30 * 60 * 1000 };
    private readonly CancellationTokenSource lifetime = new();
    private readonly string? installedVersion;
    private readonly AppServerCompatibility? installedCompatibility;
    private readonly BridgeCompatibilityCatalog? compatibilityCatalog;
    private readonly bool showManagedVersions;
    private readonly bool hasUpdateChannel;
    private readonly BridgeUpdateCache? updateCache;
    private BridgeReleaseCandidate? candidate;
    private ManagedAppServerStatus appServer = ManagedAppServerStatus.Unknown;
    private Task<ManagedAppServerStatus>? appServerRead;
    private CancellationTokenSource? backgroundDownload;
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

    public event Action<string>? CompatibilityWarningObserved;

    public StatusWindow(HostSettings settings, string settingsFile, BackendSupervisor supervisor, CodexLauncher launcher, LoginStartup startup, Icon appIcon, Func<Task> exit,
        SharedDesktopStartup? desktopStartup = null)
    {
        this.supervisor = supervisor;
        this.launcher = launcher;
        this.settingsFile = settingsFile;
        var supportedInstall = CodexLauncher.IsInstalledBridge(settings, settingsFile);
        HasSharedModeRestart = CodexLauncher.CanRestartInSharedMode(settings, settingsFile);
        this.desktopStartup = desktopStartup ?? (HasSharedModeRestart ? SharedDesktopStartup.ForInstalledProfile(settingsFile) : null);
        installedVersion = supportedInstall ? ReadInstalledVersion() : null;
        showManagedVersions = supportedInstall && settings.NativeEnabled;
        installedCompatibility = showManagedVersions ? AppServerCompatibility.LoadInstalled() : null;
        if (showManagedVersions && HasSharedModeRestart && installedVersion is not null &&
            RuntimeInformation.ProcessArchitecture == Architecture.X64)
            compatibilityCatalog = BridgeCompatibilityCatalog.CreateDefault();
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
        installBridge.Click += async (_, _) => await InstallBridgeUpdateAsync();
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
        if (showManagedVersions)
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
        compatibilityCatalog?.Dispose();
        lifetime.Dispose();
    }

    public void ShowConnection() => SelectSection(HasVersionPanel ? Section.Updates : Section.Connection);

    public void ShowDesktopConnection(DesktopConnectionState state)
    {
        var changed = desktop != state;
        desktop = state;
        if (changed && compatibilityCatalog is not null)
        {
            UpdateVersionLabels(null);
            _ = RefreshAppServerAsync();
        }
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
        installBridge.Enabled = hasUpdateChannel && CanUseUpdateActions;
        RenderOverview();
    }

    private string DownloadStatus()
    {
        if (backgroundDownload is not null)
            return UiText.Text("Downloading Setup…", "Загружается установщик…");
        if (backgroundDownloadFailed && automaticDownload)
            return UiText.Text("Setup download paused. Bridge will retry.", "Загрузка установщика прервалась. Bridge попробует снова.");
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
        compatibilityAttention = untestedVersion is not null;
        warning.Text = untestedVersion is null ? "" : UiText.UntestedAppServer(untestedVersion);
    }

    private BridgeCompatibilityIdentity? CompatibilityIdentity() =>
        desktop is { Mode: DesktopMode.Shared, Version: { } desktopVersion } &&
        installedVersion is not null &&
        appServer is { RunningVersion: { } running, RunningSha256: { } sha256 }
            ? new(installedVersion, desktopVersion.ToString(), running, sha256)
            : null;

    private void ShowCatalogCompatibility(BridgeCompatibilityFinding? finding)
    {
        var verified = finding?.Status == BridgeCompatibilityStatus.Verified;
        compatibilityAttention = !verified;
        warning.Text = finding?.Status switch
        {
            BridgeCompatibilityStatus.Verified => UiText.CompatibilityVerified(finding.VerifiedOn),
            BridgeCompatibilityStatus.Incompatible => UiText.CompatibilityIncompatible(finding.FixedBridgeVersion),
            _ => UiText.CompatibilityUnknown
        };
        UpdateActions();
        if (finding?.Status == BridgeCompatibilityStatus.Incompatible)
            CompatibilityWarningObserved?.Invoke(warning.Text);
    }

    private async Task<bool?> RefreshAppServerAsync(bool manual = false)
    {
        if (!showManagedVersions || stopping || IsDisposed) return null;
        var read = appServerRead ??= ManagedAppServerStatus.ReadAsync(supervisor.Settings, lifetime.Token);
        try
        {
            var observed = await read;
            if (stopping || IsDisposed) return null;
            if (ReferenceEquals(appServerRead, read)) appServerRead = null;
            appServer = observed;
            if (compatibilityCatalog is { } catalog && desktop.Mode == DesktopMode.Shared)
            {
                var identity = CompatibilityIdentity();
                ShowCatalogCompatibility(identity is null ? null : catalog.GetCached(identity));
                if (identity is null) return false;
                if (manual)
                {
                    var result = await catalog.RefreshNowAsync(identity, lifetime.Token);
                    if (stopping || IsDisposed || CompatibilityIdentity() != identity) return false;
                    ShowCatalogCompatibility(result.Finding);
                    return result.Revalidated;
                }
                var finding = await catalog.LookupAsync(identity, lifetime.Token);
                if (!stopping && !IsDisposed && CompatibilityIdentity() == identity)
                    ShowCatalogCompatibility(finding);
                return null;
            }

            var untestedVersion = installedCompatibility is { } tested ? observed.UntestedVersion(tested.Version) : null;
            UpdateVersionLabels(untestedVersion);
            UpdateActions();
            if (untestedVersion is not null) CompatibilityWarningObserved?.Invoke(warning.Text);
            return null;
        }
        catch (OperationCanceledException) when (stopping || IsDisposed) { return null; }
        finally { if (ReferenceEquals(appServerRead, read)) appServerRead = null; }
    }

    private bool CanInstallBridge(BridgeReleaseCandidate release) => installedVersion is not null &&
        BridgeReleaseClient.TryCompareVersions(release.Version, installedVersion, out var comparison) && comparison > 0;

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
            var compatibilityRefreshed = await RefreshAppServerAsync(manual: reportResult);
            if (IsDisposed || stopping || updating) return;
            var release = await client.FindLatestAsync(deadline.Token);
            if (IsDisposed || stopping || updating) return;
            if (candidate != release)
            {
                CancelBackgroundDownload();
                updateDownloaded = false;
            }
            candidate = release;
            backgroundDownloadFailed = false;
            releaseChecked = checkedRelease = true;
            checkFailed = false;
            if (reportResult && Visible)
            {
                var noUpdate = release is null || !CanInstallBridge(release);
                if (noUpdate || compatibilityRefreshed == false)
                {
                    var message = noUpdate
                        ? UiText.Text("No verified newer update is available for this installation.", "Для этой установки нет подтверждённого более свежего обновления.")
                        : UiText.Text("A Bridge update is available.", "Доступно обновление Bridge.");
                    if (compatibilityRefreshed == false)
                        message += Environment.NewLine + Environment.NewLine + UiText.Text(
                            "Could not refresh the compatibility catalog. The last available status is displayed.",
                            "Не удалось обновить каталог совместимости. Показан последний доступный статус.");
                    else if (compatibilityRefreshed == true)
                        message += Environment.NewLine + Environment.NewLine + warning.Text;
                    MessageBox.Show(this, message, Text);
                }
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
            backgroundDownload is not null || backgroundDownloadFailed || updateDownloaded ||
            candidate is not { } release || updateCache is null ||
            !CanInstallBridge(release)) return;
        _ = DownloadUpdateInBackgroundAsync(release, updateCache);
    }

    private async Task DownloadUpdateInBackgroundAsync(BridgeReleaseCandidate release, BridgeUpdateCache cache)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        backgroundDownload = request;
        UpdateActions();
        try
        {
            await cache.GetOrDownloadAsync(release, request.Token);
            if (ReferenceEquals(backgroundDownload, request)) updateDownloaded = true;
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
                if (!IsDisposed && !stopping) UpdateActions();
            }
        }
    }

    private void CancelBackgroundDownload()
    {
        var request = backgroundDownload;
        backgroundDownload = null;
        request?.Cancel();
    }

    private async Task InstallBridgeUpdateAsync()
    {
        if (!CanUseUpdateActions || candidate is not { } release || updateCache is null || !CanInstallBridge(release)) return;
        updating = true;
        UpdateActions();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(20));
        try
        {
            checkUpdates.Text = UiText.Text("Downloading…", "Скачиваем…");
            var executable = await updateCache.GetOrDownloadAsync(release, deadline.Token);
            if (IsDisposed || stopping) return;
            updateDownloaded = true;
            backgroundDownloadFailed = false;

            var setup = new ProcessStartInfo(executable)
            {
                WorkingDirectory = Path.GetDirectoryName(executable)!,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            setup.ArgumentList.Add("-ShowUpdateUi");
            setup.ArgumentList.Add("-Update");
            using var installer = Process.Start(setup) ?? throw new InvalidOperationException("Setup did not start.");
            checkUpdates.Text = UiText.Text("Setup is open…", "Открыт установщик…");
            await installer.WaitForExitAsync(lifetime.Token);
            if (IsDisposed || stopping) return;
            await RefreshAppServerAsync();
        }
        catch (Exception error) when (IsUpdateFailure(error)) { ReportUpdateFailure(error); }
        finally { updating = false; RestoreUpdateActions(); }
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
