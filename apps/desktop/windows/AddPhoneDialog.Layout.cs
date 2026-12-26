namespace CodexMobile.Bridge;

internal sealed partial class AddPhoneDialog
{
    private readonly Panel page = new();
    private readonly PhoneBadge symbol = new();
    private readonly Label heading = BridgeUi.Label("", 15, bold: true);
    private readonly Label hint = BridgeUi.Label("", 10);
    private readonly Label addressLabel = BridgeUi.Label(T("Computer address", "Адрес компьютера"), 9.5f, bold: true);
    private readonly TextBox origin = new() { MaxLength = 2048, BorderStyle = BorderStyle.None, PlaceholderText = "https://mobile.example.com" };
    private readonly Panel addressBox = new();
    private readonly Button generate = BridgeUi.Button(T("Create QR code", "Создать QR-код"), primary: true);
    private readonly PictureBox qr = new() { BackColor = Color.White, SizeMode = PictureBoxSizeMode.CenterImage,
        AccessibleName = T("Pairing QR code", "QR-код подключения") };
    private readonly Label countdown = BridgeUi.Label("", 10, bold: true);
    private readonly Button alternative = BridgeUi.Button(T("Connect without a camera", "Подключить без камеры"));
    private readonly Button copyLink = BridgeUi.Button("", primary: true, glyph: "\uE8C8");
    private readonly Label manualLabel = BridgeUi.Label(T("Or choose Manually on your phone and enter the address above and this code.",
        "Или выберите «Вручную» на телефоне и введите адрес выше и этот код."), 9.5f, bold: true);
    private readonly TextBox code = new() { ReadOnly = true, UseSystemPasswordChar = true, BorderStyle = BorderStyle.None,
        Font = new Font("Consolas", 10) };
    private readonly BridgeUi.Switch showCode = new(T("Show code", "Показать код"));
    private readonly Button copyCode = BridgeUi.Button("");
    private readonly Label status = BridgeUi.Label("", 9.5f);
    private static string CopyLinkCaption => T("Copy pairing link", "Копировать ссылку");
    private static string CopyCodeCaption => T("Copy code", "Копировать код");

    private sealed class PhoneBadge : Control
    {
        internal PhoneBadge()
        {
            Font = new Font("Segoe MDL2 Assets", 18);
            TabStop = false;
            AccessibleRole = AccessibleRole.None;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            BridgeUi.Round(e.Graphics, ClientRectangle, BridgeUi.Px(this, 12), BridgeUi.Tint);
            TextRenderer.DrawText(e.Graphics, "\uE8EA", Font, ClientRectangle, BridgeUi.Accent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | BridgeUi.KeepPaintClip);
        }
    }

    private void BuildWindow()
    {
        BridgeUi.ReadTheme();
        Text = T("Add phone", "Добавить телефон");
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = MaximizeBox = MinimizeBox = false;
        ShowIcon = false;
        Font = new Font("Segoe UI", 10);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScroll = true;
        Controls.Add(page);
        page.Controls.AddRange([symbol, heading, hint, addressLabel, addressBox, generate, qr,
            copyLink, manualLabel, code, showCode, copyCode, status, countdown, alternative]);
        addressBox.Controls.Add(origin);
        origin.AccessibleName = addressLabel.Text;
        code.AccessibleName = manualLabel.Text;
        origin.GotFocus += (_, _) => addressBox.Invalidate();
        origin.LostFocus += (_, _) => addressBox.Invalidate();
        addressBox.Click += (_, _) => origin.Focus();
        addressBox.Paint += (_, e) => BridgeUi.Round(e.Graphics, addressBox.ClientRectangle, P(7),
            BridgeUi.Surface, origin.Focused ? BridgeUi.Accent : BridgeUi.Edge);
        origin.TabIndex = addressBox.TabIndex = 0;
        generate.TabIndex = copyLink.TabIndex = 1;
        code.TabIndex = 2;
        showCode.TabIndex = 3;
        copyCode.TabIndex = 4;
        alternative.TabIndex = 5;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        BackColor = BridgeUi.Surface;
        BridgeUi.Refresh(page);
        BridgeUi.SetChildBackgrounds(page, BridgeUi.Surface);
        foreach (var label in page.Controls.OfType<Label>()) label.AutoSize = false;
        countdown.ForeColor = BridgeUi.Success;
        hint.ForeColor = BridgeUi.Muted;
        origin.BackColor = code.BackColor = BridgeUi.Surface;
        origin.ForeColor = code.ForeColor = BridgeUi.Ink;
        BridgeUi.SetCaptionTheme(this);
        ShowPage();
        ActiveControl = generate.Enabled ? generate : origin;
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (!closed && Visible) BeginInvoke(() =>
        {
            if (!closed) ResizePage();
        });
    }

    private int P(int value) => BridgeUi.Px(this, value);

    private void ShowPage(string? error = null, bool qrUnavailable = false)
    {
        var ready = invitation != null;
        heading.Text = manual ? T("Connect without a camera", "Подключение без камеры")
            : ready ? T("Scan the QR code", "Сканируйте QR-код") : T("Connect your phone", "Подключите телефон");
        hint.Text = manual
            ? T("Send the link to your phone and paste it into Codex Mobile.", "Передайте ссылку на свой телефон и вставьте её в Codex Mobile.")
            : ready
                ? T("In Codex Mobile on your phone, tap Scan QR code and confirm the address.", "В Codex Mobile на телефоне нажмите «Сканировать QR-код» и подтвердите адрес.")
                : T("Create a QR code, then scan it in Codex Mobile on your phone.", "Создайте QR-код и отсканируйте его в приложении Codex Mobile на телефоне.");
        generate.Visible = !ready;
        generate.Text = generating ? T("Checking address…", "Проверяем адрес…") : T("Create QR code", "Создать QR-код");
        generate.Enabled = !generating && !string.IsNullOrWhiteSpace(origin.Text);
        AcceptButton = ready ? null : generate;
        qr.Visible = ready && !manual;
        countdown.Visible = ready;
        alternative.Visible = ready && !qrUnavailable;
        alternative.Text = manual ? T("Show QR code", "Показать QR-код") : T("Connect without a camera", "Подключить без камеры");
        copyLink.Visible = manualLabel.Visible = code.Visible = showCode.Visible = copyCode.Visible = manual;
        copyLink.Text = CopyLinkCaption;
        copyCode.Text = CopyCodeCaption;
        status.ForeColor = error != null ? BridgeUi.Danger : ready ? BridgeUi.Amber : BridgeUi.Muted;
        status.Text = error ?? "";
        if (invitation?.LocalIngressOnly == true)
            status.Text += (status.Text.Length == 0 ? "" : Environment.NewLine) +
                T("Only local HTTPS was verified. Check access from your phone.", "HTTPS проверен только на компьютере. Проверьте доступ с телефона.");
        if (!ready && error == null)
            status.Text = string.IsNullOrWhiteSpace(origin.Text)
                ? T("Enter the HTTPS address set up for this computer. The phone must be able to reach it.", "Введите настроенный HTTPS-адрес этого компьютера. Он должен открываться с телефона.")
                : T("The code works once for 5 minutes. Keep it private.", "Одноразовый код на 5 минут. Не делитесь им.");
        ResizePage();
    }

    // Measure using the actual fonts after Windows has scaled this monitor.
    // Let the page scroll only if even its compact layout exceeds the work area.
    private void ResizePage()
    {
        var work = Screen.FromControl(this).WorkingArea;
        int available = Math.Max(1, work.Height - (Height - ClientSize.Height) - P(20));
        int width = Math.Max(P(320), Math.Min(P(448), work.Width - P(40)));
        var center = new Point(Left + Width / 2, Top + Height / 2);
        SuspendLayout();
        page.SuspendLayout();
        try
        {
            AutoScrollPosition = Point.Empty;
            int height = ArrangePage(width, available);
            if (height > available) height = ArrangePage(width - SystemInformation.VerticalScrollBarWidth, available);
            ClientSize = new Size(width, Math.Min(height, available));
            if (Visible)
                Location = new Point(Math.Clamp(center.X - Width / 2, work.Left, Math.Max(work.Left, work.Right - Width)),
                    Math.Clamp(center.Y - Height / 2, work.Top, Math.Max(work.Top, work.Bottom - Height)));
        }
        finally
        {
            page.ResumeLayout(true);
            ResumeLayout(true);
        }
        ClearQr();
        if (invitation == null || manual) return;
        try { if (DisplayQr(invitation.Link)) return; }
        catch (QRCoder.Exceptions.DataTooLongException) { /* Link and code still work. */ }
        manual = true;
        ShowPage(T("The QR code is too large. Use the link or code.", "QR-код слишком большой. Используйте ссылку или код."), qrUnavailable: true);
    }

    private int ArrangePage(int width, int available)
    {
        int pad = available < P(520) ? P(16) : P(24);
        int inside = width - 2 * pad, y = pad;
        int buttonHeight = Math.Max(P(38), generate.Font.Height + P(16));
        int TextHeight(Label label, int maxWidth) => label.GetPreferredSize(new Size(maxWidth, 0)).Height;
        void Row(Control control, int height, int gap)
        {
            control.SetBounds(pad, y, inside, height);
            y += height + P(gap);
        }

        int indent = P(60), titleWidth = inside - indent;
        symbol.SetBounds(pad, y, P(46), P(46));
        heading.SetBounds(pad + indent, y, titleWidth, TextHeight(heading, titleWidth));
        hint.SetBounds(heading.Left, heading.Bottom + P(3), titleWidth, TextHeight(hint, titleWidth));
        y = Math.Max(hint.Bottom, symbol.Bottom) + P(18);
        Row(addressLabel, TextHeight(addressLabel, inside), 6);
        Row(addressBox, origin.PreferredHeight + P(18), 14);
        origin.SetBounds(P(10), (addressBox.Height - origin.PreferredHeight) / 2, inside - P(20), origin.PreferredHeight);

        if (invitation == null)
            Row(generate, buttonHeight + P(4), 0);
        else if (manual)
        {
            Row(copyLink, buttonHeight, 18);
            Row(manualLabel, TextHeight(manualLabel, inside), 6);
            Row(code, code.PreferredHeight, 6);
            int half = (inside - P(16)) / 2;
            showCode.SetBounds(pad, y, half, buttonHeight);
            copyCode.SetBounds(width - pad - half, y, half, buttonHeight);
            y += buttonHeight + P(12);
        }
        else
        {
            int reserve = buttonHeight + pad + P(12) + (status.Text.Length == 0 ? 0 : P(12) + TextHeight(status, inside));
            int side = Math.Clamp(available - y - reserve, P(148), Math.Min(P(256), inside));
            qr.SetBounds((width - side) / 2, y, side, side);
            y += side + P(12);
        }

        if (invitation != null)
        {
            int action = TextRenderer.MeasureText(alternative.Text, alternative.Font).Width + P(28);
            countdown.SetBounds(pad, y, inside - action - P(10), buttonHeight);
            alternative.SetBounds(width - pad - action, y, action, buttonHeight);
            y += buttonHeight;
        }
        status.Visible = status.Text.Length > 0;
        if (status.Text.Length > 0)
        {
            y += P(12);
            Row(status, TextHeight(status, inside), 0);
        }
        page.Size = new Size(width, y + pad);
        return page.Height;
    }
}
