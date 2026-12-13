using CodexMobile.Contracts;
using CodexMobile.Host;

namespace CodexMobile.Bridge;

internal sealed class PhoneManagement : UserControl
{
    private readonly BackendSupervisor supervisor;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Label heading = BridgeUi.Label(UiText.Text("Phones", "Телефоны"), 11.5f, bold: true);
    private readonly Label count = BridgeUi.Label("", 8.5f);
    private readonly Label emptyTitle = BridgeUi.Label("", 10.5f, bold: true);
    private readonly Label emptyIcon = new() { TextAlign = ContentAlignment.MiddleCenter, AccessibleRole = AccessibleRole.None };
    private readonly Label feedback = BridgeUi.Label("", 9.5f);
    private readonly Button add = BridgeUi.Button(AddCaption, primary: true);
    private readonly Button refresh = BridgeUi.IconButton("\uE72C", UiText.Text("Refresh phones", "Обновить список телефонов"));
    private readonly Panel viewport = new() { AutoScroll = true };
    private readonly Panel list = new() { Dock = DockStyle.Top, Height = 0 };
    private readonly ToolTip hints = new();
    private PhoneRow? selected;
    private static string AddCaption => UiText.Text("+  Add", "+  Добавить");
    private BridgeSnapshot snapshot = new(BridgePhase.Stopped);
    private int ownerPort;
    private int generation;
    private bool busy;
    private bool validList;
    private bool showingHint;
    private bool refreshPending;
    private bool stopping;

    public PhoneManagement(BackendSupervisor supervisor, Action addPhone)
    {
        this.supervisor = supervisor;
        ownerPort = supervisor.Settings.Port;
        SuspendLayout();
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        AccessibleName = heading.Text;
        heading.AutoSize = count.AutoSize = emptyTitle.AutoSize = feedback.AutoSize = false;
        heading.TextAlign = ContentAlignment.MiddleLeft;
        count.TextAlign = emptyTitle.TextAlign = ContentAlignment.MiddleCenter;
        emptyIcon.Font = new Font(refresh.Font.FontFamily, 18);
        feedback.UseMnemonic = false;
        add.AccessibleName = UiText.Text("Add phone", "Добавить телефон");
        hints.SetToolTip(add, add.AccessibleName);
        hints.SetToolTip(refresh, refresh.AccessibleName);
        viewport.AccessibleName = UiText.Text("Paired phones", "Привязанные телефоны");
        viewport.Controls.Add(list);
        list.Resize += (_, _) => ArrangeRows();
        Controls.AddRange([heading, count, refresh, add, viewport, emptyIcon, emptyTitle, feedback]);
        add.Click += (_, _) => addPhone();
        refresh.Click += async (_, _) => await RefreshAsync();
        VisibleChanged += async (_, _) => { if (Visible) await RefreshAsync(); };
        ApplyTheme();
        UpdateList([], UnavailableMessage(), available: false);
        ResumeLayout(true);
    }

    public void ApplyTheme()
    {
        BackColor = viewport.BackColor = list.BackColor = BridgeUi.Surface;
        BridgeUi.SetChildBackgrounds(this, BridgeUi.Surface);
        heading.ForeColor = emptyTitle.ForeColor = BridgeUi.Ink;
        emptyIcon.ForeColor = BridgeUi.Success;
        emptyIcon.BackColor = BridgeUi.Tint;
        count.BackColor = BridgeUi.Background;
        count.ForeColor = feedback.ForeColor = BridgeUi.Muted;
        foreach (PhoneRow row in list.Controls) row.ApplyTheme();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (Disposing || IsDisposed || Controls.Count == 0) return;
        int Px(int units) => BridgeUi.Px(this, units);
        var width = ClientSize.Width;
        var bar = Px(34);
        int title = heading.PreferredWidth, badge = Px(24);
        int gap = Px(5);
        int addWidth = Math.Min(Px(108), width - title - badge - bar - 3 * gap);
        var compact = addWidth < TextRenderer.MeasureText(AddCaption, add.Font).Width + Px(12);
        if (compact) addWidth = bar;
        add.Text = compact ? "+" : AddCaption;
        add.SetBounds(width - addWidth, 0, addWidth, bar);
        refresh.SetBounds(add.Left - gap - bar, 0, bar, bar);
        heading.SetBounds(0, 0, Math.Min(title, Math.Max(0, refresh.Left - badge - 2 * gap)), bar);
        count.SetBounds(heading.Right + gap, Px(6), badge, bar - 2 * Px(6));

        var top = bar + Px(9);
        int message = feedback.Text.Length == 0 ? 0 :
            feedback.GetPreferredSize(new Size(Math.Max(1, width), 0)).Height;
        if (list.Controls.Count == 0)
        {
            viewport.SetBounds(0, top, width, 0);
            int icon = Px(48);
            int y = top + Math.Max(0, (ClientSize.Height - top - icon - Px(40) - message) / 2);
            emptyIcon.SetBounds((width - icon) / 2, y, icon, icon);
            emptyTitle.SetBounds(0, emptyIcon.Bottom + gap, width, Px(25));
            int messageTop = emptyTitle.Text.Length == 0 ? top + Math.Max(0, ClientSize.Height - top - message) / 2 : emptyTitle.Bottom + gap;
            feedback.SetBounds(0, messageTop, width, message);
            return;
        }
        feedback.SetBounds(0, ClientSize.Height - message, width, message);
        viewport.SetBounds(0, top, width, Math.Max(0, feedback.Top - top - (message > 0 ? gap : 0)));
        ArrangeRows();
    }

    private void ArrangeRows()
    {
        var top = 0;
        foreach (PhoneRow row in list.Controls)
        {
            row.Arrange(top, list.ClientSize.Width);
            top = row.Bottom + BridgeUi.Px(this, 5);
        }
        list.Height = top;
    }

    private bool CanRead => !stopping && snapshot.ProcessId is > 0 && (snapshot.Phase is BridgePhase.Ready or BridgePhase.WaitingForCodex);

    public void Observe(BridgeSnapshot value)
    {
        var wasReadable = CanRead;
        var phaseChanged = snapshot.Phase != value.Phase;
        var port = supervisor.Settings.Port;
        var changed = value.ProcessId != snapshot.ProcessId || port != ownerPort;
        snapshot = value;
        ownerPort = port;
        if (changed || wasReadable != CanRead)
        {
            generation++;
            UpdateList([], UnavailableMessage(), available: false);
            if (CanRead && Visible) _ = RefreshAsync();
        }
        else if (showingHint && phaseChanged) ShowFeedback("");
        UpdateActions();
    }

    public void SetStopping()
    {
        stopping = true;
        generation++;
        UpdateList([], UnavailableMessage(), available: false);
    }

    public Task RefreshAsync() => SynchronizeAsync(null);

    private async Task RevokeSelectedAsync(PhoneRow row)
    {
        if (stopping || busy || !validList || selected != row) return;
        var phone = row.Device;
        var observed = generation;
        var title = UiText.Text("Revoke access", "Отозвать доступ");
        var prompt = UiText.Text($"Revoke access for “{DisplayName(phone)}”?", $"Отозвать доступ к «{DisplayName(phone)}»?")
            + Environment.NewLine + Environment.NewLine + "ID " + phone.Id + Environment.NewLine
            + UiText.Text("To connect this phone again, create a new link or code.", "Для повторного подключения понадобится новая ссылка или код.");
        if (MessageBox.Show(this, prompt, title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes ||
            observed != generation || selected != row || !CanRead || !validList || busy) return;
        await SynchronizeAsync(phone);
    }

    private async Task SynchronizeAsync(DeviceInfo? revokePhone)
    {
        if (stopping || IsDisposed || !CanRead) return;
        if (busy) { refreshPending = true; return; }
        busy = true;
        var observed = generation;
        var token = lifetime.Token;
        var client = new BridgeDeviceClient(supervisor.Settings, Path.Combine(AppContext.BaseDirectory, "CodexMobileBridge.exe"));
        ShowFeedback(revokePhone is null ? UiText.Text("Loading phones…", "Загрузка списка телефонов…") : UiText.Text("Revoking access…", "Отзыв доступа…"), pending: true);
        UpdateActions();
        try
        {
            try
            {
                IReadOnlyList<DeviceInfo> current;
                string message;
                if (revokePhone is null)
                {
                    current = await client.ListAsync(token);
                    message = "";
                }
                else
                {
                    try
                    {
                        var result = await client.RevokeAsync(revokePhone.Id, token);
                        current = result.Devices;
                        message = result.RevocationConfirmed
                            ? UiText.Text("Phone access revoked.", "Доступ телефона отозван.")
                            : UiText.Text("The phone is already absent from the active list.", "Телефона уже нет в списке активных.");
                    }
                    catch (IOException)
                    {
                        // Reconcile a possibly completed revoke through a fresh list.
                        if (token.IsCancellationRequested || generation != observed) return;
                        current = await client.ListAsync(token);
                        message = UiText.Text("Revoke not confirmed. The list has been refreshed.", "Отзыв доступа не подтверждён. Список обновлён.");
                    }
                }
                if (token.IsCancellationRequested || generation != observed) return;
                UpdateList(current, message, available: true);
            }
            catch (IOException)
            {
                if (token.IsCancellationRequested || generation != observed) return;
                var message = revokePhone is null ? UnavailableMessage() : UiText.Text(
                    "Could not confirm the revoke. Refresh the list before trying again.", "Не удалось подтвердить отзыв. Обновите список перед повторной попыткой.");
                UpdateList([], message, available: false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            busy = false;
            if (!token.IsCancellationRequested)
            {
                UpdateActions();
                var reload = refreshPending;
                refreshPending = false;
                if (reload && Visible && CanRead) _ = RefreshAsync();
            }
        }
    }

    private void UpdateList(IReadOnlyList<DeviceInfo> current, string message, bool available)
    {
        var previous = selected?.Device.Id;
        var collapsed = selected is null && list.Controls.Count > 0;
        var focused = list.Controls.OfType<PhoneRow>().FirstOrDefault(row => row.ContainsFocus)?.Device.Id;
        validList = available;
        count.Text = available ? current.Count.ToString() : "";
        count.Visible = available;
        list.SuspendLayout();
        try
        {
            selected = null;
            while (list.Controls.Count > 0) list.Controls[0].Dispose();
            foreach (var phone in current)
            {
                var row = new PhoneRow(phone, DisplayName(phone), hints, TogglePhone, RevokeSelectedAsync);
                list.Controls.Add(row);
                if (phone.Id == previous) selected = row;
            }
            if (!collapsed) selected ??= list.Controls.OfType<PhoneRow>().FirstOrDefault();
            selected?.SetExpanded(true);
        }
        finally { list.ResumeLayout(true); }
        UpdateActions();
        ShowFeedback(message);
        var target = list.Controls.OfType<PhoneRow>().FirstOrDefault(row => row.Device.Id == focused) ?? selected;
        if (focused is not null) target?.FocusHeader();
        if (target is not null) viewport.ScrollControlIntoView(target);
    }

    private void TogglePhone(PhoneRow row)
    {
        selected?.SetExpanded(false);
        selected = selected == row ? null : row;
        selected?.SetExpanded(true);
        UpdateActions();
        ArrangeRows();
        viewport.ScrollControlIntoView(row);
    }

    private void UpdateActions()
    {
        add.Enabled = !stopping && snapshot.Phase == BridgePhase.Ready;
        refresh.Enabled = CanRead && !busy;
        selected?.AllowRevoke(CanRead && !busy && validList);
    }

    private void ShowFeedback(string value, bool pending = false)
    {
        var empty = list.Controls.Count == 0;
        showingHint = empty && validList && value.Length == 0;
        if (showingHint)
            value = snapshot.Phase == BridgePhase.Ready
                ? UiText.Text("Select Add to create a pairing link.", "Нажмите «Добавить», чтобы создать ссылку для телефона.")
                : UiText.Text("You can add a phone once Bridge is ready.", "Добавить телефон можно будет, когда Bridge будет готов.");
        var showTitle = empty && !stopping && !pending;
        emptyTitle.Visible = emptyIcon.Visible = showTitle;
        emptyTitle.Text = !showTitle ? "" : validList ? UiText.Text("No phones paired yet", "Пока нет телефонов")
            : UiText.Text("Phone list unavailable", "Список недоступен");
        emptyIcon.Text = validList ? "\uE8EA" : "\uE7BA";
        feedback.TextAlign = empty ? ContentAlignment.MiddleCenter : ContentAlignment.MiddleLeft;
        feedback.Text = value;
        feedback.Visible = value.Length > 0;
        PerformLayout();
    }

    private string UnavailableMessage() => stopping
        ? UiText.Text("Bridge is stopping.", "Bridge останавливается.")
        : UiText.Text("Check Bridge and refresh the list.", "Проверьте Bridge и обновите список.");

    private static string DisplayName(DeviceInfo phone)
    {
        var name = new string(phone.Name.Select(value => char.IsControl(value) ? ' ' : value).ToArray()).Trim();
        return name.Length == 0 ? UiText.Text("Unnamed phone", "Телефон без имени") : name;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            hints.Dispose();
            lifetime.Cancel();
            lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
