using CodexMobile.Contracts;
using CodexMobile.Host;

namespace CodexMobile.Bridge;

internal sealed class PhoneManagement : UserControl
{
    private readonly BackendSupervisor supervisor;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Label heading = new() { AutoSize = true, Margin = new Padding(0, 9, 12, 0) };
    private readonly Label feedback = new() { AutoSize = true, Dock = DockStyle.Fill, UseMnemonic = false };
    private readonly ListView phones = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
    private readonly TableLayoutPanel card = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = SystemColors.Control, Padding = new Padding(12) };
    private readonly Label deviceName = new() { AutoSize = true, Dock = DockStyle.Fill, UseMnemonic = false };
    private readonly TableLayoutPanel details = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Margin = Padding.Empty };
    private readonly TextBox deviceId = new() { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly Button add = new() { AutoSize = true };
    private readonly Button refresh = new() { AutoSize = true };
    private readonly Button revoke = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private BridgeSnapshot snapshot = new(BridgePhase.Stopped);
    private int ownerPort;
    private int generation;
    private bool busy;
    private bool validList;
    private bool refreshPending;
    private bool stopping;

    public PhoneManagement(BackendSupervisor supervisor, Action addPhone)
    {
        this.supervisor = supervisor;
        ownerPort = supervisor.Settings.Port;
        Dock = DockStyle.Fill;
        AccessibleName = UiText.Text("Phones", "Телефоны");
        Padding = new Padding(16);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var toolbar = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0, 0, 0, 10) };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.Font = new Font("Segoe UI", 12, FontStyle.Bold);
        add.Text = UiText.Text("Add phone", "Добавить телефон");
        add.FlatStyle = FlatStyle.Flat;
        add.BackColor = SystemColors.Highlight;
        add.ForeColor = SystemColors.HighlightText;
        add.UseVisualStyleBackColor = false;
        add.Padding = new Padding(6, 2, 6, 2);
        refresh.Text = UiText.Text("Refresh", "Обновить");
        refresh.Padding = new Padding(4, 2, 4, 2);
        var listActions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        listActions.Controls.AddRange([add, refresh]);
        toolbar.Controls.Add(heading, 0, 0);
        toolbar.Controls.Add(listActions, 1, 0);
        layout.Controls.Add(toolbar, 0, 0);

        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
        split.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        phones.AccessibleName = UiText.Text("Paired phones", "Привязанные телефоны");
        phones.Margin = new Padding(0, 0, 12, 0);
        phones.Columns.Add(UiText.Text("Phone", "Телефон"));
        phones.Columns.Add("ID");
        phones.SizeChanged += (_, _) => SizeColumns();
        phones.SelectedIndexChanged += (_, _) => UpdateSelection();
        split.Controls.Add(phones, 0, 0);

        card.AccessibleName = UiText.Text("Selected phone", "Выбранный телефон");
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var detailPane = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        deviceName.Font = new Font("Segoe UI", 12, FontStyle.Bold);
        deviceName.Margin = new Padding(0, 0, 0, 14);
        detailPane.Controls.Add(details);
        detailPane.SizeChanged += (_, _) =>
        {
            deviceName.MaximumSize = new Size(Math.Max(1, detailPane.ClientSize.Width - SystemInformation.VerticalScrollBarWidth), 0);
        };
        card.Controls.Add(detailPane, 0, 0);
        details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        details.Controls.Add(deviceName, 0, 0);
        var idCaption = DetailLabel("Device ID", "ID устройства");
        details.Controls.Add(idCaption, 0, 1);
        deviceId.AccessibleName = idCaption.Text;
        deviceId.Margin = new Padding(0, 2, 0, 12);
        details.Controls.Add(deviceId, 0, 2);
        deviceId.FontChanged += (_, _) => SizeDeviceId();
        SizeDeviceId();
        details.Controls.Add(DetailLabel("Access", "Доступ"), 0, 3);
        var access = DetailLabel("Allowed until revoked", "Разрешён до отзыва");
        access.Margin = new Padding(0, 2, 0, 0);
        details.Controls.Add(access, 0, 4);
        revoke.Text = UiText.Text("Revoke access", "Отозвать доступ");
        revoke.Margin = new Padding(0, 8, 0, 0);
        card.Controls.Add(revoke, 0, 1);
        split.Controls.Add(card, 1, 0);
        layout.Controls.Add(split, 0, 1);

        feedback.Margin = new Padding(0, 10, 0, 0);
        layout.Controls.Add(feedback, 0, 2);
        Controls.Add(layout);
        add.Click += (_, _) => addPhone();
        refresh.Click += async (_, _) => await RefreshAsync();
        revoke.Click += async (_, _) => await RevokeSelectedAsync();
        VisibleChanged += async (_, _) => { if (Visible) await RefreshAsync(); };
        UpdateList([], UnavailableMessage(), available: false);
    }

    private bool CanRead => !stopping && snapshot.ProcessId is > 0 && (snapshot.Phase is BridgePhase.Ready or BridgePhase.WaitingForCodex);
    private DeviceInfo? SelectedPhone => phones.SelectedItems.Count == 1 ? phones.SelectedItems[0].Tag as DeviceInfo : null;

    public void Observe(BridgeSnapshot value)
    {
        var wasReadable = CanRead;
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
        UpdateActions();
    }

    public void SetStopping()
    {
        stopping = true;
        generation++;
        UpdateList([], UnavailableMessage(), available: false);
    }

    public Task RefreshAsync() => SynchronizeAsync(null);

    private async Task RevokeSelectedAsync()
    {
        if (stopping || busy || !validList || SelectedPhone is not { } phone) return;
        var observed = generation;
        var title = UiText.Text("Revoke access", "Отозвать доступ");
        var prompt = UiText.Text($"Revoke access for “{DisplayName(phone)}”?", $"Отозвать доступ к «{DisplayName(phone)}»?")
            + Environment.NewLine + Environment.NewLine + "ID " + phone.Id + Environment.NewLine
            + UiText.Text("To connect this phone again, create a new link or code.", "Для повторного подключения понадобится новая ссылка или код.");
        if (MessageBox.Show(this, prompt, title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes ||
            observed != generation || !CanRead || !validList || busy) return;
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
        ShowFeedback(revokePhone is null ? UiText.Text("Loading phones…", "Загрузка списка телефонов…") : UiText.Text("Revoking access…", "Отзыв доступа…"));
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
                    message = DefaultMessage(current.Count);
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
        var previous = SelectedPhone?.Id;
        validList = available;
        heading.Text = UiText.Text("Phones", "Телефоны") + (available ? $" · {current.Count}" : "");
        phones.BeginUpdate();
        try
        {
            phones.Items.Clear();
            foreach (var phone in current)
            {
                var row = new ListViewItem(DisplayName(phone)) { Tag = phone };
                row.SubItems.Add("…" + phone.Id[^8..].ToUpperInvariant());
                phones.Items.Add(row);
            }
            var selected = phones.Items.Cast<ListViewItem>().FirstOrDefault(row => ((DeviceInfo)row.Tag!).Id == previous);
            if (selected is null && phones.Items.Count > 0) selected = phones.Items[0];
            if (selected is not null) selected.Selected = true;
        }
        finally { phones.EndUpdate(); }
        UpdateSelection();
        ShowFeedback(message);
    }

    private void UpdateSelection()
    {
        var selected = SelectedPhone;
        card.Visible = selected is not null;
        deviceName.Text = selected is null ? "" : DisplayName(selected);
        deviceId.Text = selected?.Id ?? "";
        UpdateActions();
    }

    private void UpdateActions()
    {
        add.Enabled = !stopping && snapshot.Phase == BridgePhase.Ready;
        refresh.Enabled = CanRead && !busy;
        revoke.Enabled = CanRead && !busy && validList && SelectedPhone is not null;
    }

    private void ShowFeedback(string value)
    {
        feedback.Text = value;
        feedback.Visible = value.Length > 0;
    }

    private void SizeColumns()
    {
        var total = Math.Max(2, phones.ClientSize.Width - SystemInformation.VerticalScrollBarWidth);
        phones.Columns[1].Width = Math.Min(total / 2, TextRenderer.MeasureText("…01234567  ", phones.Font).Width);
        phones.Columns[0].Width = total - phones.Columns[1].Width;
    }

    private void SizeDeviceId()
    {
        deviceId.Height = deviceId.PreferredHeight + deviceId.Font.Height;
    }

    private static string DefaultMessage(int count) => count == 0
        ? UiText.Text("No phones paired yet.", "Привязанных телефонов пока нет.") : "";

    private string UnavailableMessage() => stopping
        ? UiText.Text("Bridge is stopping.", "Bridge останавливается.")
        : UiText.Text("The phone list is unavailable. Check Bridge and refresh.", "Список телефонов недоступен. Проверьте Bridge и обновите список.");

    private static Label DetailLabel(string english, string russian) => new()
    {
        Text = UiText.Text(english, russian), AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty
    };

    private static string DisplayName(DeviceInfo phone)
    {
        var name = new string(phone.Name.Select(value => char.IsControl(value) ? ' ' : value).ToArray()).Trim();
        return name.Length == 0 ? UiText.Text("Unnamed phone", "Телефон без имени") : name;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            lifetime.Cancel();
            lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
