using System.Runtime.InteropServices;
using CodexMobile.Host;
using QRCoder;

namespace CodexMobile.Bridge;

internal sealed class AddPhoneDialog : Form
{
    private readonly BridgePairingClient client;
    private readonly TextBox origin = new() { Dock = DockStyle.Fill, MaxLength = 2048 };
    private readonly TextBox code = new() { Dock = DockStyle.Fill, ReadOnly = true, UseSystemPasswordChar = true };
    private readonly Label status = new() { Dock = DockStyle.Fill };
    private readonly PictureBox qr = new() { Dock = DockStyle.Fill, BackColor = Color.White,
        SizeMode = PictureBoxSizeMode.CenterImage, Visible = false, AccessibleName = UiText.Text("Pairing QR code", "QR-код подключения") };
    private readonly Button generate = new() { AutoSize = true };
    private readonly Button copyLink = new() { AutoSize = true, Enabled = false };
    private readonly Button copyCode = new() { AutoSize = true, Enabled = false };
    private readonly Button copyAddress = new() { AutoSize = true };
    private readonly CheckBox showCode = new() { AutoSize = true, Enabled = false };
    private readonly CancellationTokenSource lifetime = new();
    private readonly System.Windows.Forms.Timer expiryTimer = new() { Interval = 1000 };
    private BridgePairingInvitation? invitation;
    private bool generating;
    private bool closed;

    public AddPhoneDialog(HostSettings settings, string settingsFile)
    {
        SuspendLayout();
        client = new(settings, settingsFile, Path.Combine(AppContext.BaseDirectory, "CodexMobileBridge.exe"));
        Text = UiText.Text("Add phone", "Добавить телефон");
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;
        Font = new Font("Segoe UI", 10);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(784, 400);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2, RowCount = 7 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 258));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));

        var instructions = LabelText("1. Check the address and create a QR code.  2. Open Codex Mobile on your phone, choose Scan QR code and confirm the address. You can also paste the link or enter the code manually.",
            "1. Проверьте адрес и создайте QR-код.  2. На телефоне откройте Codex Mobile, нажмите «Сканировать QR-код» и подтвердите адрес. Можно также вставить ссылку или ввести код вручную.");
        layout.Controls.Add(instructions, 0, 0);
        layout.SetColumnSpan(instructions, 2);
        var preview = new Panel { Dock = DockStyle.Fill };
        var empty = LabelText("Your QR code will appear here", "Здесь появится QR-код");
        empty.TextAlign = ContentAlignment.MiddleCenter;
        preview.Controls.AddRange([qr, empty]);
        layout.Controls.Add(preview, 1, 1);
        layout.SetRowSpan(preview, 5);
        layout.Controls.Add(LabelText("HTTPS address of this computer", "HTTPS-адрес этого компьютера"), 0, 1);
        copyAddress.Text = UiText.Text("Copy address", "Копировать адрес");
        layout.Controls.Add(Field(origin, copyAddress), 0, 2);
        layout.Controls.Add(LabelText("One-time code", "Одноразовый код"), 0, 3);
        showCode.Text = UiText.Text("Show code", "Показать код");
        copyCode.Text = UiText.Text("Copy code", "Копировать код");
        layout.Controls.Add(Field(code, showCode, copyCode), 0, 4);
        layout.Controls.Add(status, 0, 5);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        var close = new Button { Text = UiText.Text("Close", "Закрыть"), DialogResult = DialogResult.Cancel, AutoSize = true };
        copyLink.Text = UiText.Text("Copy pairing link", "Копировать ссылку");
        generate.Text = UiText.Text("Create QR code", "Создать QR-код");
        buttons.Controls.AddRange([close, copyLink, generate]);
        layout.Controls.Add(buttons, 0, 6);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
        CancelButton = close;
        AcceptButton = generate;

        origin.Text = client.ReadConfiguredOrigin() ?? "";
        status.Text = AddressHelp();
        copyAddress.Enabled = origin.TextLength != 0;
        origin.TextChanged += (_, _) =>
        {
            copyAddress.Enabled = origin.TextLength != 0;
            if (invitation is not null) ClearInvitation();
            status.Text = AddressHelp();
        };
        showCode.CheckedChanged += (_, _) => code.UseSystemPasswordChar = !showCode.Checked;
        generate.Click += async (_, _) => await GenerateAsync();
        copyLink.Click += (_, _) => CopyActive(useLink: true);
        copyCode.Click += (_, _) => CopyActive(useLink: false);
        copyAddress.Click += (_, _) => CopyOrigin();
        expiryTimer.Tick += (_, _) => Expire();
        ResumeLayout(performLayout: true);
    }

    private string AddressHelp() => origin.TextLength == 0
        ? UiText.Text("Use the public HTTPS address set up for this computer. If you have none, set up HTTPS access first. A local address such as localhost will not work on your phone.",
            "Укажите внешний HTTPS-адрес, настроенный для этого компьютера. Если адреса ещё нет, сначала настройте доступ по HTTPS. Адрес localhost на телефоне не подойдёт.")
        : UiText.Text("The invitation works once, for five minutes. Only show it to the person connecting the phone.",
            "Приглашение действует один раз в течение пяти минут. Показывайте его только тому, кто подключает телефон.");

    private void DisplayQr(string link)
    {
        // Render whole modules including the quiet zone. Never persist or upload the invitation.
        using var data = QRCodeGenerator.GenerateQrCode(link, QRCodeGenerator.ECCLevel.M);
        var count = data.ModuleMatrix.Count;
        var area = qr.Parent!.ClientSize;
        var size = Math.Min(area.Width, area.Height) / count;
        if (size < 2) return;
        var image = new Bitmap(size * count, size * count);
        using (var graphics = Graphics.FromImage(image))
        {
            graphics.Clear(Color.White);
            for (var y = 0; y < count; y++)
                for (var x = 0; x < count; x++)
                    if (data.ModuleMatrix[y][x]) graphics.FillRectangle(Brushes.Black, x * size, y * size, size, size);
        }
        qr.Image = image;
        qr.Visible = true;
    }

    private static Label LabelText(string english, string russian) => new() { Text = UiText.Text(english, russian), Dock = DockStyle.Fill };

    private static TableLayoutPanel Field(TextBox value, params Control[] actions)
    {
        var row = new TableLayoutPanel { ColumnCount = actions.Length + 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.Controls.Add(value, 0, 0);
        for (var index = 0; index < actions.Length; index++)
        {
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.Controls.Add(actions[index], index + 1, 0);
        }
        return row;
    }

    private async Task GenerateAsync()
    {
        if (generating) return;
        ClearInvitation();
        generating = true;
        origin.ReadOnly = true;
        generate.Enabled = false;
        status.Text = UiText.Text("Checking the address and issuing a one-time code…", "Проверяем адрес и создаём одноразовый код…");
        try
        {
            var issued = await client.IssueAsync(origin.Text, lifetime.Token);
            if (IsDisposed) return;
            origin.Text = issued.Origin;
            invitation = issued;
            code.Text = issued.Code;
            copyLink.Enabled = copyCode.Enabled = showCode.Enabled = true;
            expiryTimer.Start();
            status.Text = UiText.Text("Code expires at ", "Код действует до ") + issued.ExpiresAt.ToLocalTime().ToString("T") + ".";
            try { DisplayQr(issued.Link); }
            catch (QRCoder.Exceptions.DataTooLongException) { /* Manual and link pairing remain available. */ }
            if (qr.Image is null)
                status.Text += UiText.Text(" Copy the link instead.", " Скопируйте ссылку для подключения.");
            if (issued.LocalIngressOnly)
                status.Text += Environment.NewLine + UiText.Text("HTTPS was verified on this PC. External access could not be verified from here.",
                    "HTTPS проверен на этом ПК. Доступ извне не удалось проверить отсюда.");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (BridgePairingException error) { if (!IsDisposed) status.Text = PairingError(error.Error); }
        catch (Exception) { if (!IsDisposed) status.Text = PairingError(BridgePairingError.EnrollmentUnavailable); }
        finally
        {
            generating = false;
            if (!IsDisposed) { generate.Enabled = true; origin.ReadOnly = false; }
        }
    }

    private void Expire()
    {
        if (invitation is null || invitation.ExpiresAt > DateTimeOffset.UtcNow) return;
        ClearInvitation();
        status.Text = UiText.Text("The code expired. Create a new QR code.", "Срок действия кода истёк. Создайте новый QR-код.");
    }

    private void ClearInvitation()
    {
        expiryTimer.Stop();
        invitation = null;
        qr.Visible = false;
        qr.Image?.Dispose();
        qr.Image = null;
        code.Clear();
        showCode.Checked = false;
        copyLink.Enabled = copyCode.Enabled = showCode.Enabled = false;
    }

    private void CopyActive(bool useLink)
    {
        Expire();
        if (invitation is { } current) Copy(useLink ? current.Link : current.Code);
    }

    private void CopyOrigin()
    {
        try { Copy(BridgePairingClient.NormalizeOrigin(origin.Text)); }
        catch (BridgePairingException error) { status.Text = PairingError(error.Error); }
    }

    private void Copy(string value)
    {
        try { Clipboard.SetText(value); }
        catch (ExternalException) { MessageBox.Show(this, UiText.Text("Windows could not copy. Try again.", "Windows не удалось скопировать. Попробуйте ещё раз."), Text); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !closed)
        {
            closed = true;
            lifetime.Cancel();
            lifetime.Dispose();
            ClearInvitation();
            expiryTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    private static string PairingError(BridgePairingError error) => error switch
    {
        BridgePairingError.InvalidOrigin => UiText.Text("Enter an HTTPS address such as https://mobile.example.com.", "Введите HTTPS-адрес, например https://mobile.example.com."),
        BridgePairingError.PublicUnavailable => UiText.Text("The HTTPS address could not be reached from this PC.", "Не удалось подключиться к HTTPS-адресу с этого ПК."),
        BridgePairingError.PublicTls => UiText.Text("Windows could not verify the HTTPS certificate for this address.", "Windows не смогла проверить HTTPS-сертификат этого адреса."),
        BridgePairingError.PublicRoutes => UiText.Text("The HTTPS address must forward /healthz and /v1/ to this Bridge.", "HTTPS-адрес должен перенаправлять /healthz и /v1/ на этот Bridge."),
        BridgePairingError.PublicInternalRoute => UiText.Text("Block /internal/ on the public HTTPS address before pairing.", "Закройте доступ к /internal/ по публичному HTTPS-адресу перед подключением."),
        BridgePairingError.BridgeNotReady => UiText.Text("Start Codex Mobile Bridge and wait for it to connect to Codex.", "Запустите Codex Mobile Bridge и дождитесь подключения к Codex."),
        BridgePairingError.LocalOwner => UiText.Text("The installed Bridge could not be verified. Check its status and try again.", "Не удалось проверить установленный Bridge. Проверьте его состояние и попробуйте снова."),
        _ => UiText.Text("The Bridge could not issue a pairing code. Check its status and try again.", "Bridge не смог выдать код подключения. Проверьте его состояние и попробуйте снова.")
    };
}
