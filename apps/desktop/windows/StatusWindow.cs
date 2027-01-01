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
    private readonly Button startCodex = BridgeUi.Button(UiText.Get("StartDesktop"), primary: true, glyph: "\uE768");
    private readonly Button switchCodex = BridgeUi.Button(UiText.RestartInSharedMode, glyph: "\uE72C");
    private readonly Button restart = BridgeUi.Button(UiText.RestartBridge, quiet: true, glyph: "\uE72C");
    private readonly NumericUpDown port = new() { Minimum = 1024, Maximum = 65535 };
    private readonly Button checkUpdates = BridgeUi.Button(CheckCaption, quiet: true, glyph: "\uE72C");
    private readonly Button installBridge = BridgeUi.Button(UiText.Get("UpdateBridge"), primary: true);
    private readonly CheckBox downloadUpdates = new BridgeUi.Switch(UiText.Get("DownloadUpdates"));
    private static string CheckCaption => UiText.Get("CheckNow");
    private bool releaseChecked;
    private string? releaseFailure;
    private string? downloadFailure;
    private bool setupOpen;
    private BridgeCompatibilityIdentity? catalogIdentity;
    private readonly Func<CancellationToken, Task<BridgeReleaseCandidate?>> findRelease;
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
    private bool checkingUpdates;
    private bool updating;
    private bool changingPort;
    private bool restarting;
    private bool startingCodex;
    private bool stopping;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool AllowClose { get; set; }

    public StatusWindow(HostSettings settings, string settingsFile, BackendSupervisor supervisor, CodexLauncher launcher, LoginStartup startup, Icon appIcon, Func<Task> exit,
        SharedDesktopStartup? desktopStartup = null, Func<CancellationToken, Task<BridgeReleaseCandidate?>>? findRelease = null)
    {
        this.findRelease = findRelease ?? FindReleaseAsync;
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
            _ = RefreshUsageLimitPreferenceAsync();
            await RefreshAppServerAsync();
        };
        versionTimer.Tick += async (_, _) =>
        {
            if (section == Section.Connection && DateTimeOffset.UtcNow - usageLimitObservedAt >= TimeSpan.FromSeconds(15))
                _ = RefreshUsageLimitPreferenceAsync();
            await RefreshAppServerAsync();
        };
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
        if (stopping) return UiText.Get("BridgeStopping");
        if (startingCodex) return UiText.Get("OpeningDesktop");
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
        phoneAddress.Text = origin ?? UiText.Get("SetDuringPairing");
        hints.SetToolTip(phoneAddress, phoneAddress.Text);
    }

    public void CopyLocalAddress()
    {
        try { Clipboard.SetText(supervisor.Settings.Address); }
        catch (ExternalException) { MessageBox.Show(this, UiText.Get("WindowsCopyFailed"), Text); }
    }

    public void UpdateSnapshot(BridgeSnapshot value)
    {
        if (stopping) return;
        status.Text = UiText.Phase(value.Phase, HasSharedModeRestart);
        phase = value.Phase;
        localAddress.Text = supervisor.Settings.Address;
        phones.Observe(value);
        ObserveUsageLimitOwner();
        UpdateActions();
    }

    public void SetStopping()
    {
        stopping = true;
        versionTimer.Stop();
        releaseTimer.Stop();
        CancelBackgroundDownload();
        lifetime.Cancel();
        status.Text = UiText.Get("StoppingBridge");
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
            MessageBox.Show(this, UiText.Get("SharedLauncherUnverified"), Text);
        }
        catch (SharedDesktopLauncherUnavailableException)
        {
            MessageBox.Show(this, UiText.Get("SharedLauncherFailed"), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch { MessageBox.Show(this, UiText.Get("DesktopLaunchFailed"), Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }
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
            MessageBox.Show(this, UiText.Get("PortBusy"), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch
        {
            if (!stopping) MessageBox.Show(this, UiText.Get("PortSaveFailed"), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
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
        RenderUsageLimitPreference();
        if (usageLimitEnabled is null && usageLimitNotice is null) _ = RefreshUsageLimitPreferenceAsync();
        RenderOverview();
    }

    private string DownloadStatus()
    {
        if (setupOpen) return UiText.Get("SetupOpen");
        if (updating || backgroundDownload is not null) return UiText.Get("DownloadingSetup");
        return downloadFailure ?? (updateDownloaded ? UiText.Get("SetupDownloaded") : "");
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
        catalogIdentity = null;
        catalogStatus.Text = "";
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
        if (finding is not null && catalogStatus.Text.Length > 0)
            warning.Text = UiText.Format("CachedCompatibility", warning.Text);
        UpdateActions();
    }

    private void ShowCatalogResult(BridgeCompatibilityCheckResult result)
    {
        // A cache hit or a timer tick during backoff cannot clear the last failed request.
        if (result.Revalidated)
            catalogStatus.Text = "";
        else if (result.Error is { } error && (error != BridgeCatalogError.Backoff || catalogStatus.Text.Length == 0))
        {
            var reason = error switch
            {
                BridgeCatalogError.Timeout => UiText.Get("CatalogTimeout"),
                BridgeCatalogError.InvalidCatalog => UiText.Get("CatalogInvalid"),
                BridgeCatalogError.RateLimited => UiText.Get("CatalogRateLimited"),
                BridgeCatalogError.Backoff => UiText.Get("CatalogDeferred"),
                _ => UiText.Get("CompatibilityRefreshFailed")
            };
            catalogStatus.Text = result.RetryAt is { } retry
                ? reason + " " + UiText.Format("CatalogRetry", retry.ToLocalTime())
                : reason;
        }
        ShowCatalogCompatibility(result.Finding);
    }

    private async Task RefreshAppServerAsync(bool manual = false)
    {
        if (!showManagedVersions || stopping || IsDisposed) return;
        var read = appServerRead ??= ManagedAppServerStatus.ReadAsync(supervisor.Settings, lifetime.Token);
        try
        {
            var observed = await read;
            if (stopping || IsDisposed) return;
            if (ReferenceEquals(appServerRead, read)) appServerRead = null;
            appServer = observed;
            if (compatibilityCatalog is { } catalog && desktop.Mode == DesktopMode.Shared)
            {
                var identity = CompatibilityIdentity();
                if (identity is null)
                {
                    catalogIdentity = null;
                    catalogStatus.Text = UiText.Get("CatalogIdentityMissing");
                    ShowCatalogCompatibility(null);
                    return;
                }
                if (identity != catalogIdentity) catalogStatus.Text = "";
                catalogIdentity = identity;
                ShowCatalogCompatibility(catalog.GetCached(identity));
                var result = manual
                    ? await catalog.RefreshNowAsync(identity, lifetime.Token)
                    : await catalog.CheckAsync(identity, lifetime.Token);
                if (!stopping && !IsDisposed && CompatibilityIdentity() == identity)
                    ShowCatalogResult(result);
                return;
            }

            var untestedVersion = installedCompatibility is { } tested ? observed.UntestedVersion(tested.Version) : null;
            UpdateVersionLabels(untestedVersion);
            UpdateActions();
        }
        catch (OperationCanceledException) when (stopping || IsDisposed) { }
        finally { if (ReferenceEquals(appServerRead, read)) appServerRead = null; }
    }

    private bool CanInstallBridge(BridgeReleaseCandidate release) => installedVersion is not null &&
        BridgeReleaseClient.TryCompareVersions(release.Version, installedVersion, out var comparison) && comparison > 0;

    private async Task CheckForUpdatesAsync(bool reportResult = true)
    {
        if (!checkUpdates.Enabled) return;
        checkingUpdates = true;
        releaseChecked = false;
        releaseFailure = null;
        checkUpdates.Text = UiText.Get("CheckingGitHub");
        UpdateActions();
        try
        {
            await Task.WhenAll(RefreshAppServerAsync(manual: reportResult), CheckReleaseAsync());
        }
        finally
        {
            checkingUpdates = false;
            RestoreUpdateActions();
            if (releaseFailure is null) PrepareUpdate();
        }
    }

    private static async Task<BridgeReleaseCandidate?> FindReleaseAsync(CancellationToken ct)
    {
        using var client = BridgeReleaseClient.CreateDefault();
        return await client.FindLatestAsync(ct);
    }

    private async Task CheckReleaseAsync()
    {
        try
        {
            var release = await findRelease(lifetime.Token);
            if (IsDisposed || stopping || updating) return;
            if (candidate != release)
            {
                CancelBackgroundDownload();
                updateDownloaded = false;
                downloadFailure = null;
            }
            candidate = release;
            if (automaticDownload && !updateDownloaded) downloadFailure = null;
            releaseChecked = true;
            releaseFailure = null;
        }
        catch (Exception error) when (IsUpdateFailure(error))
        {
            if (IsDisposed || stopping) return;
            releaseFailure = UpdateError(error, download: false);
        }
        if (!IsDisposed && !stopping)
        {
            checkUpdates.Text = UiText.Get("CheckingCompatibility");
            UpdateActions();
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
            preferenceStatus.Text = UiText.Get("DownloadPreferenceFailed");
            UpdateActions();
            return;
        }

        preferenceStatus.Text = "";
        automaticDownload = enabled;
        if (!updateDownloaded) downloadFailure = null;
        if (enabled) PrepareUpdate();
        else CancelBackgroundDownload();
        UpdateActions();
    }

    private void PrepareUpdate()
    {
        if (!automaticDownload || stopping || IsDisposed || checkingUpdates || updating ||
            backgroundDownload is not null || downloadFailure is not null || updateDownloaded ||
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
            if (ReferenceEquals(backgroundDownload, request)) downloadFailure = UpdateError(error, download: true);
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
        downloadFailure = null;
        UpdateActions();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(20));
        var launching = false;
        try
        {
            var executable = await updateCache.GetOrDownloadAsync(release, deadline.Token);
            if (IsDisposed || stopping) return;
            updateDownloaded = true;
            downloadFailure = null;
            launching = true;

            var setup = new ProcessStartInfo(executable)
            {
                WorkingDirectory = Path.GetDirectoryName(executable)!,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            setup.ArgumentList.Add("-ShowUpdateUi");
            setup.ArgumentList.Add("-Update");
            using var installer = Process.Start(setup) ?? throw new InvalidOperationException("Setup did not start.");
            setupOpen = true;
            UpdateActions();
            await installer.WaitForExitAsync(lifetime.Token);
            if (IsDisposed || stopping) return;
            // Windows ERROR_CANCELLED is a normal dismissal before Setup applies anything.
            if (installer.ExitCode is not (0 or 1223)) downloadFailure = UiText.Get("SetupFailed");
        }
        catch (Exception error) when (IsUpdateFailure(error))
        {
            if (IsDisposed || stopping) return;
            downloadFailure = setupOpen ? UiText.Get("SetupFailed")
                : launching ? UiText.Get("SetupLaunchFailed") : UpdateError(error, download: true);
        }
        finally
        {
            setupOpen = updating = false;
            RestoreUpdateActions();
        }
        if (!IsDisposed && !stopping) await RefreshAppServerAsync();
    }

    private static bool IsUpdateFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException or
            HttpRequestException or System.ComponentModel.Win32Exception;

    private static string UpdateError(Exception error, bool download)
    {
        var reason = error switch
        {
            BridgeReleaseException release => release.Error,
            OperationCanceledException => BridgeReleaseError.Timeout,
            UnauthorizedAccessException or IOException when download => BridgeReleaseError.DestinationUnavailable,
            _ => BridgeReleaseError.Unavailable
        };
        return reason switch
        {
            BridgeReleaseError.AuthenticationRequired => UiText.Get("UpdateSignIn"),
            BridgeReleaseError.RateLimited => UiText.Get("UpdateRateLimited"),
            BridgeReleaseError.Timeout => download ? UiText.Get("SetupTimeout") : UiText.Get("ReleaseTimeout"),
            BridgeReleaseError.InvalidRelease => UiText.Get("ReleaseInvalid"),
            BridgeReleaseError.InvalidDownload => download ? UiText.Get("SetupInvalid") : UiText.Get("ReleaseInvalid"),
            BridgeReleaseError.DestinationUnavailable => UiText.Get("SetupSaveFailed"),
            _ => download ? UiText.Get("SetupUnavailable") : UiText.Get("UpdateCheckFailed")
        };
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
