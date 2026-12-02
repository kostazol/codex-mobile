using CodexMobile.Host;

namespace CodexMobile.Bridge;

internal sealed class TrayContext : ApplicationContext
{
    private readonly NotifyIcon icon;
    private readonly StatusWindow window;
    private readonly BackendSupervisor supervisor;
    private readonly ToolStripMenuItem codexStart;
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
        menu.Items.Add(UiText.Text("Restart bridge", "Перезапустить подключение"), null, async (_, _) => await window.RestartAsync());
        menu.Items.Add(UiText.Text("Copy local address", "Скопировать локальный адрес"), null, (_, _) => window.CopyLocalAddress());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(UiText.Text("Quit", "Выйти"), null, async (_, _) => await ExitAsync());
        icon = new NotifyIcon { Icon = appIcon, Visible = true, Text = "Codex Mobile Bridge" + (settings.Preview ? " · Preview" : ""), ContextMenuStrip = menu };
        icon.DoubleClick += (_, _) => Show();
        menu.Opening += (_, _) => codexStart.Enabled = window.CanStartCodex;
        _ = window.Handle; // Hidden login launch still needs a UI dispatch target.
        supervisor.Changed += Update;
        if (show) Show();
    }
    private void Show() { window.Show(); window.WindowState = FormWindowState.Normal; window.Activate(); }
    public void RequestQuit()
    {
        if (exiting || window.IsDisposed) return;
        try { window.BeginInvoke((Action)(async () => await ExitAsync())); }
        catch (InvalidOperationException) when (exiting || window.IsDisposed) { }
    }
    private void Update(BridgeSnapshot value)
    {
        if (window.IsDisposed || exiting) return;
        window.BeginInvoke(() => { if (!exiting) { icon.Text = ("Codex Mobile · " + UiText.Phase(value.Phase))[..Math.Min(63, ("Codex Mobile · " + UiText.Phase(value.Phase)).Length)]; window.UpdateSnapshot(value); } });
    }
    private async Task ExitAsync()
    {
        if (exiting) return; exiting = true;
        window.SetStopping();
        try { await supervisor.StopAsync(); }
        finally { icon.Visible = false; window.AllowClose = true; window.Close(); ExitThread(); }
    }
    protected override void Dispose(bool disposing)
    { if (disposing) { supervisor.Changed -= Update; icon.Dispose(); window.Dispose(); } base.Dispose(disposing); }
}
