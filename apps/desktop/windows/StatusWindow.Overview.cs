using CodexMobile.Host;
using System.Runtime.InteropServices;
using static CodexMobile.Bridge.BridgeUi;
using static CodexMobile.Bridge.UiText;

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
    private readonly Label originCaption = Label(UiText.Text("Phone address", "Адрес для телефона"), 9.5f);
    private readonly Label phoneAddress = Label("", 9.5f, true);
    private readonly Button copyPhone = IconButton("\uE8C8", UiText.Text("Copy phone address", "Скопировать адрес для телефона"));
    private readonly Button copyLocal = IconButton("\uE8C8", UiText.Text("Copy local address", "Скопировать локальный адрес"));
    private readonly Button editPort = IconButton("\uE70F", UiText.Text("Change port", "Изменить порт"));
    private readonly Label connectionTitle = Label(UiText.Text("Connection", "Подключение"), 11.5f, true);
    private readonly Label localCaption = Label(UiText.Text("On this PC", "На этом ПК"), 9.5f);
    private readonly Label localAddress = Label("", 9.5f);
    private readonly Label portCaption = Label(UiText.Text("Local port", "Локальный порт"), 9.5f);
    private readonly Label portValue = Label("", 9.5f);
    private readonly Switch login = new(UiText.Text("Start Bridge at Windows sign-in", "Запускать Bridge при входе в Windows"));
    private static string DesktopLoginCaption => UiText.Text("Start ChatGPT Desktop in shared mode at sign-in",
        "Запускать ChatGPT Desktop при входе в общем режиме");
    private readonly Switch desktopLogin = new(DesktopLoginCaption) { AutoCheck = false };
    private readonly Label updatesTitle = Label("", 11.5f, true);
    private readonly Label bridgeCaption = Label("Bridge");
    private readonly Label serverCaption = Label("App Server");
    private readonly Label bridgeVersion = Label("", 9.5f);
    private readonly Label serverVersion = Label("", 9.5f);
    private readonly Label nextBridge = Label("", 9.5f, true);
    private readonly Button versions = IconButton("\uE946", UiText.Text("Version details", "Сведения о версиях"));
    private readonly Label warning = Label("", 9.5f);
    private readonly Label downloadStatus = Label("", 9.5f);
    private readonly Label closingHint = Label(UiText.Text("Closing this window keeps Bridge running", "При закрытии окна Bridge продолжит работу"), 9);
    private readonly Button quit = Button(UiText.Text("Quit", "Выйти"), quiet: true, glyph: "\uE7E8");
    private readonly Button hide = Button(UiText.Text("Hide to tray", "Скрыть в трей"), glyph: "\uE8B7");
    private readonly Button[] folds = [Button(""), Button(""), Button("")];
    private bool built, arranging, showStart, showBridge;
    private int P(int value) => BridgeUi.Px(this, value);

    private void BuildOverview(HostSettings settings, LoginStartup startup, Func<Task> exit)
    {
        DoubleBuffered = true;
        PreparePlacement(settings);
        hero.Controls.AddRange([symbol, desktopTitle, desktopMode, startCodex, switchCodex]);
        devices.Controls.Add(phones);
        network.Controls.AddRange([connectionTitle, restart, localIcon, localCaption, localAddress, copyLocal, portIcon, portCaption, portValue, editPort, login, desktopLogin]);
        releases.Controls.AddRange([updatesTitle, checkUpdates, bridgeIcon, bridgeCaption, bridgeVersion, nextBridge, serverIcon, serverCaption, versions,
            serverVersion, warning, installBridge, downloadStatus, downloadUpdates]);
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
        checkUpdates.AccessibleName = UiText.Text("Check for updates", "Проверить обновления");
        checkUpdates.TextChanged += (_, _) => PerformLayout();
        phoneAddress.AccessibleName = originCaption.Text;
        copyPhone.Click += (_, _) =>
        {
            try { Clipboard.SetText(phoneAddress.Text); }
            catch (ExternalException) { MessageBox.Show(this, UiText.Text("Copy failed.", "Не удалось скопировать адрес."), Text); }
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
            login.Text = UiText.Text("Startup unavailable in Preview", "Автозапуск недоступен в Preview");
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
                    MessageBox.Show(this, UiText.Text("Windows startup was not changed. Check the existing Bridge login entry.",
                        "Автозапуск не изменён. Проверьте ярлык Bridge в автозагрузке."), Text);
                }
            };
        }
        desktopLogin.Visible = desktopStartup is not null;
        desktopLogin.Click += (_, _) => ChangeDesktopStartup();
        hints.SetToolTip(desktopLogin, UiText.Text("Keep Bridge startup enabled for automatic shared launch.",
            "Для запуска Desktop в общем режиме также включите автозапуск Bridge."));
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
            SharedDesktopStartupState.BlockedByWindows => UiText.Text("Windows blocked shared Desktop startup",
                "Windows отключила автозапуск Desktop в общем режиме"),
            SharedDesktopStartupState.Unavailable => UiText.Text("Shared Desktop startup could not be verified",
                "Не удалось проверить автозапуск Desktop в общем режиме"),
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
            MessageBox.Show(this, UiText.Text("Could not change shared Desktop startup. Check the Windows Startup folder and run Setup if the launcher is missing.",
                "Не удалось изменить автозапуск Desktop. Проверьте папку автозагрузки Windows. Если лаунчера нет, запустите Setup."), Text);
        }
        var state = RefreshDesktopStartup();
        if (enable && state == SharedDesktopStartupState.BlockedByWindows)
            MessageBox.Show(this, UiText.Text("Turn on the shared Desktop entry in Windows Settings → Apps → Startup.",
                "Включите запись Desktop в общем режиме в Windows → Приложения → Автозагрузка."), Text);
    }

    private void SelectSection(Section value)
    {
        section = value;
        canvas.AutoScrollPosition = Point.Empty;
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
        closingHint.ForeColor = originCaption.ForeColor = downloadStatus.ForeColor = Muted;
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
        desktopTitle.Text = running ? UiText.Text("ChatGPT Desktop is running", "ChatGPT Desktop запущен") : "ChatGPT Desktop";
        var note = ConnectionActionNote();
        desktopMode.Text = note.Length > 0 ? note :
            !running ? UiText.Text("Not running", "Не запущен") :
            !HasSharedModeRestart ? UiText.Text("Running", "Запущен") :
            Shared ? UiText.Text("Shared mode is on", "Общий режим включён") :
            ordinary ? UiText.Text("Ordinary mode", "Обычный режим") :
            UiText.Text("Mode unverified", "Режим не подтверждён");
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
            startCodex.Text = UiText.Text("Start in shared mode", "Запустить в общем режиме");
        switchCodex.Text = Shared ? UiText.RestartDesktop : UiText.RestartInSharedMode;
        BridgeUi.Style(switchCodex, !Shared);
        if (Shared) switchCodex.ForeColor = Success;
        if (!stopping) status.Text = updating ? UiText.Text("Preparing update…", "Подготовка обновления…") :
            restarting ? UiText.Text("Restarting Bridge…", "Перезапуск Bridge…") :
            changingPort ? UiText.Text("Changing port…", "Смена порта…") : UiText.Phase(phase, HasSharedModeRestart);
        statusDot.ForeColor = stopping ? Muted : restarting || changingPort || updating ? Amber : phase switch
        {
            BridgePhase.Ready => Success,
            BridgePhase.Conflict or BridgePhase.Error => Danger,
            _ => Amber
        };
        status.ForeColor = phase is BridgePhase.Conflict or BridgePhase.Error ? Danger : Ink;
        portValue.Text = supervisor.Settings.Port.ToString();
        folds[0].Text = UiText.Text("Phones", "Телефоны") + "    ▾";
        folds[1].Text = connectionTitle.Text + "    ·    " + portValue.Text + "    ▾";
        RenderReleases();
        PerformLayout();
    }

    private static string Unknown => UiText.Text("Unknown", "Неизвестно");
    private void RenderReleases()
    {
        var release = candidate;
        showBridge = release is not null && CanInstallBridge(release);
        updatesTitle.Text = UiText.Text("Updates", "Обновления") + (showBridge ? "  ·  1" : "");
        folds[2].Text = updatesTitle.Text + (compatibilityAttention ? "   ⚠" : "") + "    ▾";
        warning.ForeColor = compatibilityAttention ? Amber : Success;
        bridgeVersion.Text = installedVersion ?? Unknown;
        serverVersion.Text = appServer.InstalledVersion ?? Unknown;
        nextBridge.Text = showBridge ? "→  " + release!.Version : "";
        serverIcon.Visible = serverCaption.Visible = serverVersion.Visible = versions.Visible = showManagedVersions;
        checkUpdates.Visible = downloadUpdates.Visible = hasUpdateChannel;
        installBridge.Visible = showBridge;
        var text = DownloadStatus();
        if (checkFailed) text = UiText.Text("Update check failed. Try again.", "Не удалось проверить обновления. Повторите проверку.");
        else if (!showBridge && releaseChecked && !checkingUpdates) text = UiText.Text("No verified updates available", "Нет доступных проверенных обновлений");
        downloadStatus.Text = hasUpdateChannel ? text : "";
        downloadStatus.ForeColor = checkFailed || backgroundDownloadFailed ? Amber : Muted;
    }

    private void ShowVersions()
    {
        using var dialog = Dialog(UiText.Text("Installed versions", "Сведения о версиях"), 430, 222);
        var details = new TextBox
        {
            Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Surface, ForeColor = Ink,
            Text = string.Join(Environment.NewLine, "Bridge   " + bridgeVersion.Text,
                "ChatGPT Desktop   " + (desktop.Version?.ToString() ?? Unknown),
                UiText.Text("App Server bundled baseline", "Базовая версия App Server в установщике") + "   " + (installedCompatibility?.Version ?? Unknown),
                UiText.Text("Installed App Server", "Установленная версия App Server") + "   " + serverVersion.Text,
                UiText.Text("Running App Server", "Запущенная версия App Server") + "   " + (appServer.RunningVersion ?? Unknown),
                "", warning.Text), ScrollBars = ScrollBars.Vertical
        };
        details.SetBounds(18, 18, 394, 145);
        var close = Button(UiText.Text("Close", "Закрыть"));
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
        var help = Label(UiText.Text("Default 8787. After a change update proxy, router or firewall forwarding rules.",
            "По умолчанию 8787. После смены порта обновите правила перенаправления прокси, роутера или брандмауэра."));
        help.AutoSize = false;
        help.SetBounds(18, 55, 366, 88);
        port.Value = supervisor.Settings.Port;
        port.AccessibleName = portCaption.Text;
        port.SetBounds(18, 20, 130, 30);
        var cancel = Button(UiText.Text("Cancel", "Отмена"));
        cancel.SetBounds(132, 155, 110, 35);
        cancel.DialogResult = DialogResult.Cancel;
        var apply = Button(UiText.Text("Apply port", "Применить порт"), primary: true);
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
