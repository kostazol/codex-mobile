using CodexMobile.Host;
using System.Runtime.InteropServices;
using static CodexMobile.Bridge.BridgeUi;

namespace CodexMobile.Bridge;

internal sealed partial class StatusWindow
{
    private enum Section { Phones, Connection, Updates }
    private Section section;
    private BridgePhase phase;
    private readonly ToolTip hints = new();
    private readonly Panel canvas = new() { AutoScroll = true };
    private readonly Panel body = new();
    private readonly Card hero = new(), devices = new(), network = new(), releases = new();
    private readonly Panel footer = new();
    private readonly Label desktopTitle = Label("ChatGPT Desktop", 10.5f, true);
    private readonly Label desktopMode = Label("", 16, true);
    private readonly Label symbol = Label("", 18);
    private readonly Label status = Label("", 9.5f);
    private readonly Label statusDot = Label("●", 9);
    private readonly Label localIcon = IconLabel("\uE7F4"), portIcon = IconLabel("\uE839");
    private readonly Label bridgeIcon = IconLabel("\uE7B8"), serverIcon = IconLabel("\uEDA2");
    private readonly Label originCaption = Label(UiText.Get("PhoneAddress"), 9.5f);
    private readonly Label phoneAddress = Label("", 9.5f, true);
    private readonly Button copyPhone = IconButton("\uE8C8", UiText.Get("CopyPhoneAddress"));
    private readonly Button copyLocal = IconButton("\uE8C8", UiText.Get("CopyLocalAddress"));
    private readonly Button editPort = IconButton("\uE70F", UiText.Get("ChangePort"));
    private readonly Label connectionTitle = Label(UiText.Get("Connection"), 11.5f, true);
    private readonly Label localCaption = Label(UiText.Get("OnThisPc"), 9.5f);
    private readonly Label localAddress = Label("", 9.5f);
    private readonly Label portCaption = Label(UiText.Get("LocalPort"), 9.5f);
    private readonly Label portValue = Label("", 9.5f);
    private readonly Switch login = new(UiText.Get("BridgeLogin"));
    private static string DesktopLoginCaption => UiText.Get("DesktopLogin");
    private readonly Switch desktopLogin = new(DesktopLoginCaption) { AutoCheck = false };
    private readonly Label updatesTitle = Label("", 11.5f, true);
    private readonly Label bridgeCaption = Label("Bridge");
    private readonly Label serverCaption = Label("App Server");
    private readonly Label bridgeVersion = Label("", 9.5f);
    private readonly Label serverVersion = Label("", 9.5f);
    private readonly Label nextBridge = Label("", 9.5f, true);
    private readonly Button versions = IconButton("\uE946", UiText.Get("VersionDetails"));
    private readonly Label warning = Label("", 9.5f);
    private readonly Label catalogStatus = Label("", 9.5f);
    private readonly Label releaseStatus = Label("", 9.5f);
    private readonly Label downloadStatus = Label("", 9.5f);
    private readonly Label preferenceStatus = Label("", 9.5f);
    private readonly Label closingHint = Label(UiText.Get("ClosingHint"), 9);
    private readonly Button quit = Button(UiText.Get("Quit"), quiet: true, glyph: "\uE7E8");
    private readonly Button hide = Button(UiText.Get("HideToTray"), glyph: "\uE8B7");
    private readonly Button[] folds = [Button(""), Button(""), Button("")];
    private bool built, arranging, showStart, showBridge;
    private int P(int value) => BridgeUi.Px(this, value);

    private void BuildOverview(HostSettings settings, LoginStartup startup, Func<Task> exit)
    {
        DoubleBuffered = true;
        PreparePlacement(settings);
        hero.Controls.AddRange([symbol, desktopTitle, desktopMode, startCodex, switchCodex]);
        devices.Controls.Add(phones);
        network.Controls.AddRange([connectionTitle, restart, localIcon, localCaption, localAddress, copyLocal, portIcon, portCaption, portValue, editPort,
            login, desktopLogin, usageLimitContinuation, usageLimitPreferenceStatus]);
        releases.Controls.AddRange([updatesTitle, checkUpdates, bridgeIcon, bridgeCaption, bridgeVersion, nextBridge, serverIcon, serverCaption, versions,
            serverVersion, warning, catalogStatus, releaseStatus, installBridge, downloadStatus, preferenceStatus, downloadUpdates]);
        body.Controls.AddRange([hero, statusDot, status, originCaption, phoneAddress, copyPhone, folds[0], devices, folds[1], network, folds[2], releases]);
        canvas.Controls.Add(body);
        footer.Controls.AddRange([quit, closingHint, hide]);
        Controls.AddRange([canvas, footer]);
        foreach (var group in new Control[] { body, hero, network, releases, footer })
        {
            foreach (Control control in group.Controls)
            {
                if (control is Label label)
                {
                    label.AutoSize = false;
                    label.AutoEllipsis = true;
                }
                control.TabIndex = group.Controls.GetChildIndex(control);
            }
        }
        foreach (var item in new[] { localAddress, portValue, bridgeVersion, serverVersion, nextBridge })
            item.TextAlign = ContentAlignment.MiddleRight;
        foreach (var button in new[] { copyPhone, copyLocal, editPort, versions })
            hints.SetToolTip(button, button.AccessibleName);
        symbol.Font = new Font("Segoe MDL2 Assets", 20);
        symbol.TextAlign = ContentAlignment.MiddleCenter;
        checkUpdates.AccessibleName = UiText.Get("CheckForUpdates");
        checkUpdates.TextChanged += (_, _) => PerformLayout();
        phoneAddress.AccessibleName = originCaption.Text;
        copyPhone.Click += (_, _) =>
        {
            try { Clipboard.SetText(phoneAddress.Text); }
            catch (ExternalException) { MessageBox.Show(this, UiText.Get("CopyAddressFailed"), Text); }
        };
        copyLocal.Click += (_, _) => CopyLocalAddress();
        editPort.Click += async (_, _) => await EditPortAsync();
        versions.Click += (_, _) => ShowVersions();
        foreach (var id in Enum.GetValues<Section>())
            folds[(int)id].Click += (_, _) => SelectSection(id);
        quit.Click += async (_, _) => await exit();
        hide.Click += (_, _) => Hide();
        if (settings.Preview)
        {
            login.Enabled = false;
            login.Text = UiText.Get("StartupUnavailablePreview");
        }
        else
        {
            login.Checked = startup.Enabled;
            login.CheckedChanged += (_, _) =>
            {
                if (!login.Enabled) return;
                try { startup.SetEnabled(login.Checked); }
                catch
                {
                    login.Enabled = false;
                    login.Checked = !login.Checked;
                    MessageBox.Show(this, UiText.Get("StartupChangeFailed"), Text);
                }
            };
        }
        desktopLogin.Visible = desktopStartup is not null;
        desktopLogin.Click += (_, _) => ChangeDesktopStartup();
        hints.SetToolTip(desktopLogin, UiText.Get("DesktopStartupRequiresBridge"));
        usageLimitContinuation.Click += async (_, _) =>
        {
            if (usageLimitEnabled is { } enabled) await ReadOrChangeUsageLimitPreferenceAsync(!enabled);
        };
        RefreshDesktopStartup();
        built = true;
        ApplyTheme();
    }

    private SharedDesktopStartupState RefreshDesktopStartup()
    {
        if (desktopStartup is null) return SharedDesktopStartupState.Unavailable;
        var state = desktopStartup.Read();
        var caption = state switch
        {
            SharedDesktopStartupState.BlockedByWindows => UiText.Get("DesktopStartupBlocked"),
            SharedDesktopStartupState.Unavailable => UiText.Get("DesktopStartupUnverified"),
            _ => DesktopLoginCaption
        };
        bool captionChanged = desktopLogin.Text != caption;
        desktopLogin.Text = desktopLogin.AccessibleName = caption;
        desktopLogin.Checked = state == SharedDesktopStartupState.On;
        desktopLogin.Enabled = state is SharedDesktopStartupState.Off or SharedDesktopStartupState.On;
        if (captionChanged && built) PerformLayout();
        return state;
    }

    private void ChangeDesktopStartup()
    {
        if (desktopStartup is null || !desktopLogin.Enabled) return;
        bool enable = !desktopLogin.Checked;
        try { desktopStartup.SetEnabled(enable); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or COMException or System.Security.SecurityException)
        {
            MessageBox.Show(this, UiText.Get("DesktopStartupChangeFailed"), Text);
        }
        var state = RefreshDesktopStartup();
        if (enable && state == SharedDesktopStartupState.BlockedByWindows)
            MessageBox.Show(this, UiText.Get("DesktopStartupEnable"), Text);
    }

    private void SelectSection(Section value)
    {
        section = value;
        canvas.AutoScrollPosition = Point.Empty;
        if (value == Section.Connection) _ = RefreshUsageLimitPreferenceAsync();
        PerformLayout();
    }

    private void ApplyTheme()
    {
        ReadTheme();
        BridgeUi.Refresh(this);
        BackColor = canvas.BackColor = body.BackColor = Background;
        foreach (var card in new[] { devices, releases, network, hero })
        {
            card.Fill = Surface;
            card.Border = Edge;
            card.BackColor = Background;
        }
        footer.BackColor = Surface;
        SetChildBackgrounds(body, Background);
        SetChildBackgrounds(footer, Surface);
        SetChildBackgrounds(network, network.Fill);
        SetChildBackgrounds(releases, releases.Fill);
        SetCaptionTheme(this);
        closingHint.ForeColor = originCaption.ForeColor = downloadStatus.ForeColor = usageLimitPreferenceStatus.ForeColor = Muted;
        localIcon.ForeColor = portIcon.ForeColor = bridgeIcon.ForeColor = serverIcon.ForeColor = Muted;
        nextBridge.ForeColor = checkUpdates.ForeColor = editPort.ForeColor = versions.ForeColor = Accent;
        phones.ApplyTheme();
        RenderOverview();
        Invalidate(true);
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        if (built && !IsDisposed) ApplyTheme();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        RefreshDesktopStartup();
        _ = RefreshUsageLimitPreferenceAsync();
        var wasDark = Dark;
        ReadTheme();
        if (wasDark != Dark) ApplyTheme();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetCaptionTheme(this);
    }

    private void RenderOverview()
    {
        if (!built || IsDisposed) return;
        var running = desktop.Running || launcher.IsRunning();
        var ordinary = desktop.Mode == DesktopMode.Ordinary;
        var unknown = HasSharedModeRestart && running && !Shared && !ordinary;
        showStart = !HasSharedModeRestart || !running;
        desktopTitle.Text = running ? UiText.Get("DesktopRunning") : "ChatGPT Desktop";
        var note = ConnectionActionNote();
        desktopMode.Text = note.Length > 0 ? note :
            !running ? UiText.Get("DesktopNotRunning") :
            !HasSharedModeRestart ? UiText.Get("Running") :
            Shared ? UiText.Get("SharedModeOn") :
            ordinary ? UiText.Get("OrdinaryMode") :
            UiText.Get("ModeUnverified");
        symbol.Text = Shared ? "\uE73E" : ordinary || unknown ? "\uE7BA" : "\uE7F4";
        hero.Fill = Shared ? Tint : ordinary || unknown ? Warm : Surface;
        hero.Border = Shared ? Success : ordinary || unknown ? Amber : Edge;
        SetChildBackgrounds(hero, hero.Fill);
        symbol.ForeColor = desktopMode.ForeColor = Shared ? Success : ordinary || unknown ? Amber : Muted;
        hero.Invalidate();
        hints.SetToolTip(desktopMode, HasSharedModeRestart && running ? UiText.DesktopConnection(desktop) : desktopMode.Text);
        startCodex.Visible = showStart;
        switchCodex.Visible = !showStart;
        if (HasSharedModeRestart)
            startCodex.Text = UiText.Get("StartShared");
        switchCodex.Text = Shared ? UiText.RestartDesktop : UiText.RestartInSharedMode;
        BridgeUi.Style(switchCodex, !Shared);
        if (Shared) switchCodex.ForeColor = Success;
        if (!stopping) status.Text = updating ? UiText.Get("PreparingUpdate") :
            restarting ? UiText.Get("RestartingBridge") :
            changingPort ? UiText.Get("ChangingPort") : UiText.Phase(phase, HasSharedModeRestart);
        statusDot.ForeColor = stopping ? Muted : restarting || changingPort || updating ? Amber : phase switch
        {
            BridgePhase.Ready => Success,
            BridgePhase.Conflict or BridgePhase.Error => Danger,
            _ => Amber
        };
        status.ForeColor = phase is BridgePhase.Conflict or BridgePhase.Error ? Danger : Ink;
        portValue.Text = supervisor.Settings.Port.ToString();
        folds[0].Text = UiText.Get("Phones") + "    ▾";
        folds[1].Text = connectionTitle.Text + "    ·    " + portValue.Text + "    ▾";
        RenderReleases();
        PerformLayout();
    }

    private static string Unknown => UiText.Get("Unknown");
    private void RenderReleases()
    {
        var release = candidate;
        showBridge = release is not null && CanInstallBridge(release);
        updatesTitle.Text = UiText.Get("Updates") + (showBridge ? "  ·  1" : "");
        var attention = compatibilityAttention || catalogStatus.Text.Length > 0 || releaseFailure is not null ||
            downloadFailure is not null || preferenceStatus.Text.Length > 0;
        folds[2].Text = updatesTitle.Text + (attention ? "   ⚠" : "") + "    ▾";
        warning.ForeColor = compatibilityAttention ? Amber : Success;
        catalogStatus.ForeColor = preferenceStatus.ForeColor = Amber;
        bridgeVersion.Text = installedVersion ?? Unknown;
        serverVersion.Text = appServer.InstalledVersion ?? Unknown;
        nextBridge.Text = showBridge ? "→  " + release!.Version : "";
        serverIcon.Visible = serverCaption.Visible = serverVersion.Visible = versions.Visible = showManagedVersions;
        checkUpdates.Visible = downloadUpdates.Visible = hasUpdateChannel;
        installBridge.Visible = showBridge;
        releaseStatus.Text = releaseFailure ??
            (releaseChecked && !showBridge ? UiText.Get("NoVerifiedUpdates") : "");
        releaseStatus.ForeColor = releaseFailure is null ? Muted : Amber;
        downloadStatus.Text = hasUpdateChannel ? DownloadStatus() : "";
        downloadStatus.ForeColor = downloadFailure is null ? Muted : Amber;
    }

    private void ShowVersions()
    {
        using var dialog = Dialog(UiText.Get("InstalledVersions"), 430, 222);
        var details = new TextBox
        {
            Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Surface, ForeColor = Ink,
            Text = string.Join(Environment.NewLine, "Bridge   " + bridgeVersion.Text,
                "ChatGPT Desktop   " + (desktop.Version?.ToString() ?? Unknown),
                UiText.Get("BundledAppServer") + "   " + (installedCompatibility?.Version ?? Unknown),
                UiText.Get("InstalledAppServer") + "   " + serverVersion.Text,
                UiText.Get("RunningAppServer") + "   " + (appServer.RunningVersion ?? Unknown),
                "", warning.Text), ScrollBars = ScrollBars.Vertical
        };
        details.SetBounds(18, 18, 394, 145);
        var close = Button(UiText.Get("Close"));
        close.SetBounds(292, 170, 120, 34);
        close.DialogResult = DialogResult.OK;
        dialog.Controls.AddRange([details, close]);
        dialog.CancelButton = close;
        dialog.ShowDialog(this);
    }

    private static Form Dialog(string title, int width, int height) => new()
    {
        Text = title, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent,
        FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = new Font("Segoe UI", 10),
        AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi, ClientSize = new Size(width, height),
        BackColor = Surface, ForeColor = Ink
    };

    private async Task EditPortAsync()
    {
        if (!CanUseConnectionActions) return;
        using var dialog = Dialog(portCaption.Text, 402, 212);
        var help = Label(UiText.Get("PortHelp"));
        help.AutoSize = false;
        help.SetBounds(18, 55, 366, 88);
        port.Value = supervisor.Settings.Port;
        port.AccessibleName = portCaption.Text;
        port.SetBounds(18, 20, 130, 30);
        var cancel = Button(UiText.Get("Cancel"));
        cancel.SetBounds(132, 155, 110, 35);
        cancel.DialogResult = DialogResult.Cancel;
        var apply = Button(UiText.Get("ApplyPort"), primary: true);
        apply.SetBounds(248, 155, 136, 35);
        apply.DialogResult = DialogResult.OK;
        dialog.Controls.AddRange([port, help, cancel, apply]);
        dialog.CancelButton = cancel;
        dialog.AcceptButton = apply;
        try
        {
            if (dialog.ShowDialog(this) == DialogResult.OK) await ChangePortAsync();
        }
        finally { dialog.Controls.Remove(port); }
    }
}
