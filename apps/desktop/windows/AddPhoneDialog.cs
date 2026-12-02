using System.Runtime.InteropServices;
using CodexMobile.Host;

namespace CodexMobile.Bridge;

internal sealed class AddPhoneDialog : Form
{
    private readonly BridgePairingClient client;
    private readonly TextBox origin = new() { Dock = DockStyle.Fill, MaxLength = 2048 };
    private readonly TextBox code = new() { Dock = DockStyle.Fill, ReadOnly = true, UseSystemPasswordChar = true };
    private readonly Label status = new() { Dock = DockStyle.Fill };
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
        ClientSize = new Size(590, 335);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 7 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));

        layout.Controls.Add(LabelText("Paste the pairing link in Codex Mobile. You can also enter the HTTPS address and one-time code manually.",
            "Вставьте ссылку в Codex Mobile. Можно также ввести HTTPS-адрес и одноразовый код вручную."), 0, 0);
        layout.Controls.Add(LabelText("HTTPS server address for this PC", "HTTPS-адрес сервера на этом ПК"), 0, 1);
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
        generate.Text = UiText.Text("Generate pairing link", "Создать ссылку");
        buttons.Controls.AddRange([close, copyLink, generate]);
        layout.Controls.Add(buttons, 0, 6);
        Controls.Add(layout);
        CancelButton = close;
        AcceptButton = generate;

        origin.Text = client.ReadConfiguredOrigin() ?? "";
        copyAddress.Enabled = origin.TextLength != 0;
        origin.TextChanged += (_, _) =>
        {
            copyAddress.Enabled = origin.TextLength != 0;
            if (invitation is null) return;
            ClearInvitation();
            status.Text = "";
        };
        showCode.CheckedChanged += (_, _) => code.UseSystemPasswordChar = !showCode.Checked;
        generate.Click += async (_, _) => await GenerateAsync();
        copyLink.Click += (_, _) => CopyActive(useLink: true);
        copyCode.Click += (_, _) => CopyActive(useLink: false);
        copyAddress.Click += (_, _) => CopyOrigin();
        expiryTimer.Tick += (_, _) => Expire();
        ResumeLayout(performLayout: true);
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
            status.Text = UiText.Text("Code expires at ", "Код действует до ") + issued.ExpiresAt.ToLocalTime().ToString("T") + ".";
            if (issued.LocalIngressOnly)
                status.Text += Environment.NewLine + UiText.Text("HTTPS was verified on this PC. External access could not be verified from here.",
                    "HTTPS проверен на этом ПК. Доступ извне не удалось проверить отсюда.");
            expiryTimer.Start();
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
        status.Text = UiText.Text("The code expired. Generate a new link to add a phone.", "Срок действия кода истёк. Создайте новую ссылку, чтобы добавить телефон.");
    }

    private void ClearInvitation()
    {
        expiryTimer.Stop();
        invitation = null;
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
            expiryTimer.Dispose();
            invitation = null;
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
