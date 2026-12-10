using CodexMobile.Host;

namespace CodexMobile.Bridge;

internal sealed class TrayContext : ApplicationContext
{
    private readonly NotifyIcon icon;
    private readonly StatusWindow window;
    private readonly BackendSupervisor supervisor;
    private readonly ToolStripMenuItem codexStart;
    private readonly System.Windows.Forms.Timer? desktopUpdateTimer;
    private Version? lastWarnedDesktopVersion;
    private string? lastWarnedAppServerVersion;
    private DesktopConnectionState desktopConnection;
    private bool exiting;

    public TrayContext(HostSettings settings, string settingsFile, BackendSupervisor supervisor, CodexLauncher launcher, LoginStartup startup, Icon appIcon, bool show)
    {
        this.supervisor = supervisor;
        window = new StatusWindow(settings, settingsFile, supervisor, launcher, startup, appIcon, ExitAsync);
        var menu = new ContextMenuStrip();
        menu.Items.Add(UiText.Text("Open Bridge", "Открыть Bridge"), null, (_, _) => Show());
        if (window.HasVersionPanel) menu.Items.Add(UiText.Text("Connection and updates", "Подключение и обновления"), null, (_, _) =>
        {
            window.ShowConnection();
            Show();
        });
        codexStart = new ToolStripMenuItem(UiText.Text("Start ChatGPT Desktop", "Запустить ChatGPT Desktop"), null, async (_, _) => await window.StartCodexAsync());
        menu.Items.Add(codexStart);
        ToolStripMenuItem? codexSwitch = null;
        if (window.HasSharedModeRestart)
        {
            codexSwitch = new ToolStripMenuItem(UiText.RestartInSharedMode, null, async (_, _) => await window.SwitchCodexAsync());
            menu.Items.Add(codexSwitch);
        }
        menu.Items.Add(UiText.RestartBridge, null, async (_, _) => await window.RestartAsync());
        menu.Items.Add(UiText.Text("Copy local address", "Скопировать локальный адрес"), null, (_, _) => window.CopyLocalAddress());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(UiText.Text("Quit", "Выйти"), null, async (_, _) => await ExitAsync());
        icon = new NotifyIcon { Icon = appIcon, Visible = true, Text = "Codex Mobile Bridge" + (settings.Preview ? " · Preview" : ""), ContextMenuStrip = menu };
        icon.DoubleClick += (_, _) => Show();
        icon.BalloonTipClicked += (_, _) =>
        {
            if (!exiting) { window.ShowConnection(); Show(); }
        };
        window.UntestedAppServerObserved += ObserveUntestedAppServer;
        if (window.HasSharedModeRestart)
        {
            var monitor = launcher.WatchForUnsharedUpdate();
            desktopUpdateTimer = new System.Windows.Forms.Timer { Interval = 10000 };
            desktopUpdateTimer.Tick += (_, _) => ObserveDesktopUpdate(monitor);
            desktopUpdateTimer.Start();
        }
        menu.Opening += (_, _) =>
        {
            codexStart.Enabled = window.CanStartCodex;
            if (codexSwitch is not null) codexSwitch.Enabled = window.CanSwitchCodex;
        };
        _ = window.Handle; // Hidden login launch still needs a UI dispatch target.
        supervisor.Changed += Update;
        window.StartVersionMonitoring();
        if (show) Show();
    }
    private void ObserveUntestedAppServer(string version)
    {
        if (exiting || lastWarnedAppServerVersion == version) return;
        lastWarnedAppServerVersion = version;
        icon.ShowBalloonTip(10000, "Codex Mobile Bridge", UiText.UntestedAppServer(version), ToolTipIcon.Warning);
    }
    private void ObserveDesktopUpdate(SharedDesktopUpdateMonitor monitor)
    {
        if (exiting) return;
        var state = monitor.ReadState();
        if (state == desktopConnection) return;
        desktopConnection = state;
        window.ShowDesktopConnection(state);
        if (!state.Updated || state.Version is not { } version || lastWarnedDesktopVersion == version) return;
        lastWarnedDesktopVersion = version;
        icon.ShowBalloonTip(10000, "Codex Mobile Bridge", UiText.SharedDesktopUpdate(version), ToolTipIcon.Warning);
    }
    private void Show() { window.Show(); window.WindowState = FormWindowState.Normal; window.Activate(); }
    public Task ShowAsync(CancellationToken ct) => window.InvokeAsync(() =>
    {
        if (exiting) throw new InvalidOperationException("Bridge is closing.");
        window.ShowConnection();
        Show();
    }, ct);
    public void RequestQuit()
    {
        if (exiting || window.IsDisposed) return;
        try { window.BeginInvoke((Action)(async () => await ExitAsync())); }
        catch (InvalidOperationException) when (exiting || window.IsDisposed) { }
    }
    private void Update(BridgeSnapshot value)
    {
        if (window.IsDisposed || exiting) return;
        window.BeginInvoke(() =>
        {
            if (exiting) return;
            var label = "Codex Mobile · " + UiText.Phase(value.Phase, window.HasSharedModeRestart);
            icon.Text = label[..Math.Min(63, label.Length)];
            window.UpdateSnapshot(value);
        });
    }
    private async Task ExitAsync()
    {
        if (exiting) return; exiting = true;
        window.SetStopping();
        try { await supervisor.StopAsync(); }
        finally { icon.Visible = false; window.AllowClose = true; window.Close(); ExitThread(); }
    }
    protected override void Dispose(bool disposing)
    { if (disposing) { supervisor.Changed -= Update; desktopUpdateTimer?.Dispose(); icon.Dispose(); window.Dispose(); } base.Dispose(disposing); }
}
