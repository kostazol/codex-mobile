using System.Diagnostics;
using System.Runtime.InteropServices;
using CodexMobile.Host;

namespace CodexMobile.Bridge;

internal sealed class StatusWindow : Form
{
    private enum UpdateChoice { Bridge, AppServer, Both }

    private readonly string settingsFile;
    private readonly BackendSupervisor supervisor;
    private readonly CodexLauncher launcher;
    private readonly PhoneManagement phones;
    private readonly Label status = new() { AutoSize = true, Dock = DockStyle.Fill };
    private readonly Panel badge = new() { Size = new Size(10, 10), Margin = new Padding(0, 6, 8, 0) };
    private readonly TextBox phoneAddress = new() { Dock = DockStyle.Fill, ReadOnly = true };
    private readonly TextBox localAddress = new() { ReadOnly = true, Width = 185 };
    private readonly Button startCodex = new() { AutoSize = true };
    private readonly Button switchCodex = new() { AutoSize = true };
    private readonly Label desktopMode = new() { AutoSize = true, Margin = new Padding(3, 5, 3, 8) };
    private readonly Label connectionActionNote = new() { AutoSize = true, Visible = false, Margin = new Padding(3, 2, 3, 8) };
    private readonly Button restart = new() { AutoSize = true };
    private readonly NumericUpDown port = new() { Minimum = 1024, Maximum = 65535, Width = 90 };
    private readonly Button applyPort = new() { AutoSize = true };
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly TabPage connectionTab = new(UiText.Text("Connection", "Подключение"));
    private readonly Button checkUpdates = new() { AutoSize = true };
    private readonly Button installBridge = new() { AutoSize = true };
    private readonly Button installAppServer = new() { AutoSize = true };
    private readonly Button installBoth = new() { AutoSize = true };
    private readonly Label appServerVersions = new() { AutoSize = true, Margin = new Padding(3, 5, 3, 3) };
    private readonly Label appServerWarning = new() { AutoSize = true, Margin = new Padding(3, 3, 3, 8), ForeColor = Color.DarkGoldenrod };
    private readonly System.Windows.Forms.Timer versionTimer = new() { Interval = 60000 };
    private readonly CancellationTokenSource lifetime = new();
    private readonly string? installedVersion;
    private readonly AppServerCompatibility? installedCompatibility;
    private readonly bool showManagedVersions;
    private readonly bool hasUpdateChannel;
    private BridgeReleaseCandidate? candidate;
    private ManagedAppServerStatus appServer = ManagedAppServerStatus.Unknown;
    private Task<ManagedAppServerStatus>? appServerRead;
    private bool automaticReleaseCheckStarted;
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
        Text = "Codex Mobile Bridge" + (settings.Preview ? " — Preview" : "");
        Icon = appIcon;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(770, 520);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 10), ColumnCount = 1, RowCount = 3 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(BuildHeader(), 0, 0);

        var phoneTab = new TabPage(UiText.Text("Phones", "Телефоны"));
        phones = new PhoneManagement(supervisor, ShowAddPhone);
        phoneTab.Controls.Add(phones);
        connectionTab.Controls.Add(BuildConnection(settings, startup));
        tabs.TabPages.AddRange([phoneTab, connectionTab]);
        layout.Controls.Add(tabs, 0, 1);

        var bottom = ButtonRow();
        bottom.FlowDirection = FlowDirection.RightToLeft;
        bottom.Margin = new Padding(0, 8, 0, 0);
        var hide = new Button { Text = UiText.Text("Hide to tray", "Скрыть в трей"), AutoSize = true };
        hide.Click += (_, _) => Hide();
        var quit = new Button { Text = UiText.Text("Quit", "Выйти"), AutoSize = true };
        quit.Click += async (_, _) => await exit();
        bottom.Controls.AddRange([hide, quit]);
        layout.Controls.Add(bottom, 0, 2);
        Controls.Add(layout);
        ActiveControl = tabs;

        UpdatePhoneAddress();
        ShowDesktopConnection(default);
        UpdateSnapshot(supervisor.Snapshot);
        UpdateVersionLabels(untestedVersion: null);
        VisibleChanged += async (_, _) =>
        {
            if (!Visible) return;
            UpdatePhoneAddress();
            if (stopping) return;
            await RefreshAppServerAsync();
            if (Visible && !IsDisposed && !automaticReleaseCheckStarted && checkUpdates.Enabled)
            {
                automaticReleaseCheckStarted = true;
                await CheckForUpdatesAsync(reportResult: false);
            }
        };
        versionTimer.Tick += async (_, _) => await RefreshAppServerAsync();
        Disposed += ReleaseVersionResources;
        FormClosing += (_, e) =>
        {
            if (!AllowClose && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        };
    }

    public void StartVersionMonitoring()
    {
        if (installedCompatibility is null) return;
        versionTimer.Start();
        BeginInvoke((Action)(async () => await RefreshAppServerAsync()));
    }

    private void ReleaseVersionResources(object? sender, EventArgs args)
    {
        Disposed -= ReleaseVersionResources;
        versionTimer.Dispose();
        lifetime.Cancel();
        lifetime.Dispose();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateMinimumSize();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateMinimumSize();
    }

    private void UpdateMinimumSize() => MinimumSize = SizeFromClientSize(LogicalToDeviceUnits(new Size(550, 395)));

    private Control BuildHeader()
    {
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 12) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53));
        var statusLine = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 16, 10, 0) };
        statusLine.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        statusLine.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        status.Font = new Font(Font.FontFamily, 11, FontStyle.Bold);
        statusLine.Controls.Add(badge, 0, 0);
        statusLine.Controls.Add(status, 1, 0);
        header.Controls.Add(statusLine, 0, 0);

        var addresses = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, Margin = Padding.Empty };
        addresses.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var caption = new Label { Text = UiText.Text("Address for the phone", "Адрес для телефона"), AutoSize = true };
        phoneAddress.AccessibleName = caption.Text;
        addresses.Controls.Add(caption, 0, 0);
        addresses.Controls.Add(phoneAddress, 0, 1);
        header.Controls.Add(addresses, 1, 0);
        return header;
    }

    private Control BuildConnection(HostSettings settings, LoginStartup startup)
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(16) };
        var options = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 1, Margin = Padding.Empty };
        options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        scroll.Controls.Add(options);

        var local = ButtonRow();
        var addressLabel = RowLabel("Local Bridge address", "Локальный адрес Bridge");
        localAddress.AccessibleName = addressLabel.Text;
        local.Controls.AddRange([addressLabel, localAddress]);
        var copy = new Button { Text = UiText.Text("Copy", "Скопировать"), AutoSize = true };
        copy.Click += (_, _) => CopyLocalAddress();
        local.Controls.Add(copy);
        options.Controls.Add(local);

        var portRow = ButtonRow();
        var portLabel = RowLabel("Local port", "Локальный порт");
        port.AccessibleName = portLabel.Text;
        port.Value = settings.Port;
        applyPort.Text = UiText.Text("Apply port", "Применить порт");
        applyPort.Click += async (_, _) => await ChangePortAsync();
        portRow.Controls.AddRange([portLabel, port, applyPort, RowLabel($"Default {HostSettings.DefaultPort}", $"По умолчанию {HostSettings.DefaultPort}")]);
        options.Controls.Add(portRow);

        var portHelp = new Label
        {
            AutoSize = true, Margin = new Padding(3, 4, 3, 14), Text = UiText.Text(
                "After changing the local port, update any proxy, router, or firewall rule that forwards to it.",
                "При смене локального порта обновите правила прокси, роутера или брандмауэра, которые перенаправляют на него трафик.")
        };
        scroll.SizeChanged += (_, _) => portHelp.MaximumSize = new Size(Math.Max(1, scroll.ClientSize.Width - scroll.Padding.Horizontal - 12), 0);
        scroll.SizeChanged += (_, _) => desktopMode.MaximumSize = connectionActionNote.MaximumSize = new Size(Math.Max(1, scroll.ClientSize.Width - scroll.Padding.Horizontal - 12), 0);
        options.Controls.Add(portHelp);

        if (settings.Preview)
        {
            options.Controls.Add(new Label { Text = UiText.Text("Windows startup is unavailable for this preview.", "Автозапуск Windows недоступен в этом предварительном режиме."), AutoSize = true });
        }
        else
        {
            var login = new CheckBox { Text = UiText.Text("Start when I sign in to Windows", "Запускать при входе в Windows"), AutoSize = true, Checked = startup.Enabled };
            login.CheckedChanged += (_, _) =>
            {
                try { startup.SetEnabled(login.Checked); }
                catch
                {
                    login.Enabled = false;
                    MessageBox.Show(this, UiText.Text("Windows startup was not changed. Check the existing bridge login entry.", "Автозапуск не изменён. Проверьте существующую запись подключения."), Text);
                }
            };
            options.Controls.Add(login);
        }

        var actions = ButtonRow();
        startCodex.Text = UiText.Text("Start ChatGPT Desktop", "Запустить ChatGPT Desktop");
        startCodex.Click += async (_, _) => await StartCodexAsync();
        switchCodex.Text = UiText.RestartInSharedMode;
        switchCodex.Visible = HasSharedModeRestart;
        switchCodex.Click += async (_, _) => await SwitchCodexAsync();
        restart.Text = UiText.RestartBridge;
        restart.Click += async (_, _) => await RestartAsync();
        actions.Margin = new Padding(0, 12, 0, 0);
        actions.Controls.AddRange([startCodex, switchCodex, restart]);
        options.Controls.Add(actions);
        if (HasSharedModeRestart) options.Controls.AddRange([desktopMode, connectionActionNote]);

        if (showManagedVersions || hasUpdateChannel)
        {
            var heading = RowLabel("Versions and updates", "Версии и обновления");
            heading.Font = new Font(Font, FontStyle.Bold);
            heading.Margin = new Padding(3, 15, 3, 0);
            options.Controls.Add(heading);
            options.Controls.Add(appServerVersions);
            options.Controls.Add(appServerWarning);
            scroll.SizeChanged += (_, _) => appServerWarning.MaximumSize = new Size(Math.Max(1, scroll.ClientSize.Width - scroll.Padding.Horizontal - 12), 0);

            if (hasUpdateChannel)
            {
                checkUpdates.Text = UiText.Text("Check for updates", "Проверить обновления");
                checkUpdates.Click += async (_, _) => await CheckForUpdatesAsync();
                installBridge.Click += async (_, _) => await InstallUpdateAsync(UpdateChoice.Bridge);
                installAppServer.Click += async (_, _) => await InstallUpdateAsync(UpdateChoice.AppServer);
                installBoth.Click += async (_, _) => await InstallUpdateAsync(UpdateChoice.Both);
                var releases = ButtonRow();
                releases.Controls.AddRange([checkUpdates, installBridge, installAppServer, installBoth]);
                options.Controls.Add(releases);
            }
        }
        return scroll;
    }

    public void ShowConnection() => tabs.SelectedTab = connectionTab;
    public void ShowDesktopConnection(DesktopConnectionState state)
    {
        desktopMode.Text = UiText.DesktopConnection(state);
        desktopMode.ForeColor = state.Mode == DesktopMode.Ordinary ? Color.DarkGoldenrod : SystemColors.ControlText;
        UpdateActions();
    }

    public bool HasVersionPanel => showManagedVersions || hasUpdateChannel;

    public bool HasSharedModeRestart { get; }
    private bool CanUseConnectionActions => !stopping && !startingCodex && !updating && !restarting && !changingPort;
    private bool CanUseUpdateActions => CanUseConnectionActions && !checkingUpdates;
    private string ConnectionActionNote()
    {
        if (stopping) return UiText.Text("Bridge is stopping.", "Bridge останавливается.");
        if (updating) return UiText.Text("Bridge is preparing or installing an update.", "Bridge готовит или устанавливает обновление.");
        if (restarting) return UiText.Text("Bridge is restarting.", "Bridge перезапускается.");
        if (changingPort) return UiText.Text("Bridge is changing the local port.", "Bridge меняет локальный порт.");
        if (startingCodex) return UiText.Text("Bridge is opening Desktop.", "Bridge запускает Desktop.");
        return string.Empty;
    }
    public bool CanStartCodex => CanUseConnectionActions && !launcher.IsRunning();
    public bool CanSwitchCodex => HasSharedModeRestart && CanUseConnectionActions;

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
        phoneAddress.Text = client.ReadConfiguredOrigin() ?? UiText.Text("Set during pairing", "Указывается при привязке");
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
        badge.BackColor = value.Phase == BridgePhase.Ready ? Color.SeaGreen : value.Phase is BridgePhase.Error or BridgePhase.Conflict ? Color.IndianRed : Color.Goldenrod;
        localAddress.Text = supervisor.Settings.Address;
        phones.Observe(value);
        UpdateActions();
    }

    public void SetStopping()
    {
        stopping = true;
        versionTimer.Stop();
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
        if (!CanUseConnectionActions || switchToShared && !HasSharedModeRestart) return;
        startingCodex = true;
        UpdateActions();
        try
        {
            if (switchToShared) await launcher.RestartInSharedModeAsync(supervisor.Settings, settingsFile);
            else await launcher.StartFromBridgeAsync(supervisor.Settings, settingsFile);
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
        startCodex.Enabled = CanStartCodex;
        switchCodex.Enabled = CanSwitchCodex;
        restart.Enabled = applyPort.Enabled = port.Enabled = CanUseConnectionActions;
        if (HasSharedModeRestart)
        {
            connectionActionNote.Text = ConnectionActionNote();
            connectionActionNote.Visible = !CanUseConnectionActions;
        }
        checkUpdates.Enabled = hasUpdateChannel && CanUseUpdateActions;

        var release = candidate;
        installBridge.Visible = release is not null && CanInstall(release, UpdateChoice.Bridge);
        installAppServer.Visible = release is not null && CanInstall(release, UpdateChoice.AppServer);
        installBoth.Visible = release is not null && CanInstall(release, UpdateChoice.Both);
        installBridge.Enabled = installAppServer.Enabled = installBoth.Enabled = checkUpdates.Enabled;
        if (release is not null)
        {
            installBridge.Text = UiText.Text($"Update Bridge to {release.Version}", $"Обновить Bridge до {release.Version}");
            installAppServer.Text = UiText.Text($"Update App Server to {release.AppServer?.Version}", $"Обновить App Server до {release.AppServer?.Version}");
            installBoth.Text = UiText.Text($"Update both to {release.Version} + {release.AppServer?.Version}", $"Обновить оба компонента до {release.Version} + {release.AppServer?.Version}");
        }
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
        var unknown = UiText.Text("unknown", "неизвестна");
        var bridge = installedVersion ?? unknown;
        var tested = installedCompatibility?.Version ?? unknown;
        var installed = appServer.InstalledVersion ?? unknown;
        var running = appServer.RunningVersion ?? unknown;
        appServerVersions.Text = showManagedVersions
            ? UiText.Text($"Bridge: {bridge}\nTested App Server: {tested}\nInstalled App Server: {installed}\nRunning App Server: {running}",
                $"Bridge: {bridge}\nПроверенная версия App Server: {tested}\nУстановленная версия App Server: {installed}\nЗапущенная версия App Server: {running}")
            : $"Bridge: {bridge}";
        appServerWarning.Text = untestedVersion is null ? "" : UiText.UntestedAppServer(untestedVersion);
        appServerWarning.Visible = untestedVersion is not null;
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
        candidate = null;
        checkingUpdates = true;
        UpdateActions();
        try
        {
            using var client = BridgeReleaseClient.CreateDefault();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
            checkUpdates.Text = UiText.Text("Checking GitHub…", "Проверяем GitHub…");
            var release = await client.FindLatestAsync(deadline.Token);
            if (IsDisposed || !CanUseConnectionActions) return;
            await RefreshAppServerAsync();
            if (IsDisposed || !CanUseConnectionActions) return;
            candidate = release;
            if (reportResult && Visible && (release is null || !Enum.GetValues<UpdateChoice>().Any(choice => CanInstall(release, choice))))
            {
                MessageBox.Show(this, UiText.Text("No verified newer update is available for this installation.", "Для этой установки нет подтверждённого более свежего обновления."), Text);
            }
        }
        catch (Exception error) when (IsUpdateFailure(error))
        {
            if (reportResult && !IsDisposed && Visible && CanUseConnectionActions) ReportUpdateFailure(error);
        }
        finally { checkingUpdates = false; RestoreUpdateActions(); }
    }

    private async Task InstallUpdateAsync(UpdateChoice choice)
    {
        if (!checkUpdates.Enabled || candidate is not { } release || !CanInstall(release, choice)) return;
        updating = true;
        UpdateActions();
        using var client = BridgeReleaseClient.CreateDefault();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            if (choice != UpdateChoice.Bridge) await RefreshAppServerAsync();
            if (IsDisposed || stopping) return;
            if (!CanInstall(release, choice))
            {
                MessageBox.Show(this, UiText.Text("App Server version changed or could not be verified. Check for updates again.", "Версия App Server изменилась или не подтверждена. Проверьте обновления ещё раз."), Text);
                return;
            }
            var native = release.AppServer?.Version;
            var confirmation = choice switch
            {
                UpdateChoice.AppServer => UiText.Text($"Install tested App Server {native}?", $"Установить проверенную версию App Server {native}?"),
                UpdateChoice.Both => UiText.Text($"Install Bridge {release.Version} and tested App Server {native}?", $"Установить Bridge {release.Version} и проверенную версию App Server {native}?"),
                _ => UiText.Text($"Install Bridge {release.Version} from GitHub?", $"Установить Bridge {release.Version} из GitHub?")
            };
            if (choice != UpdateChoice.Bridge) confirmation += "\n\n" + UiText.Text(
                "Finish active work and close Codex Desktop before continuing. Setup checks whether it can update safely.",
                "Завершите активную работу и закройте Codex Desktop. Установщик проверит, можно ли безопасно обновиться.");
            if (MessageBox.Show(this, confirmation, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            checkUpdates.Text = UiText.Text("Downloading…", "Скачиваем…");
            var storage = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CodexMobile", "Updates", Guid.NewGuid().ToString("N"));
            for (var directory = new DirectoryInfo(storage); directory is not null; directory = directory.Parent)
                if (directory.Exists && directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new BridgeReleaseException(BridgeReleaseError.DestinationUnavailable);
            Directory.CreateDirectory(storage);
            var executable = Path.Combine(storage, BridgeReleaseClient.SetupFileName);
            await client.DownloadAsync(release, executable, deadline.Token);
            if (IsDisposed || stopping) return;

            var setup = new ProcessStartInfo(executable) { WorkingDirectory = storage, UseShellExecute = true };
            if (choice != UpdateChoice.AppServer) setup.ArgumentList.Add("-Update");
            if (choice != UpdateChoice.Bridge)
            {
                var target = release.AppServer!;
                setup.ArgumentList.Add("-UpdateAppServer");
                setup.ArgumentList.Add("-NonInteractive");
                setup.ArgumentList.Add("-ExpectedAppServerVersion");
                setup.ArgumentList.Add(target.Version);
                setup.ArgumentList.Add("-ExpectedAppServerSha256");
                setup.ArgumentList.Add(target.Sha256);
            }
            using var installer = Process.Start(setup) ?? throw new InvalidOperationException("Setup did not start.");
            checkUpdates.Text = UiText.Text("Setup is open…", "Открыт установщик…");
            await installer.WaitForExitAsync(lifetime.Token);
            if (IsDisposed || stopping) return;
            await RefreshAppServerAsync();
            if (installer.ExitCode != 0 && !IsDisposed && !stopping) MessageBox.Show(this, UiText.Text(
                "Setup could not complete the update. Finish active work, close Codex Desktop, and try again.",
                "Не удалось завершить обновление. Завершите активную работу, закройте Codex Desktop и повторите попытку."), Text);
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
            checkUpdates.Text = UiText.Text("Check for updates", "Проверить обновления");
            UpdateActions();
        }
    }

    private static FlowLayoutPanel ButtonRow() => new() { Dock = DockStyle.Fill, AutoSize = true };
    private static Label RowLabel(string english, string russian) => new()
    {
        Text = UiText.Text(english, russian), AutoSize = true, Margin = new Padding(3, 7, 6, 0)
    };
}
