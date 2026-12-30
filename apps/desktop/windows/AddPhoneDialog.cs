using System.Runtime.InteropServices;
using CodexMobile.Host;
using QRCoder;

namespace CodexMobile.Bridge;

internal sealed partial class AddPhoneDialog : Form
{
    private readonly Func<string, CancellationToken, Task<BridgePairingInvitation>> issue;
    private readonly Action<string> copy;
    private readonly CancellationTokenSource lifetime = new();
    private readonly System.Windows.Forms.Timer expiryTimer = new() { Interval = 1000 };
    private BridgePairingInvitation? invitation;
    private bool generating;
    private bool manual;
    private bool closed;

    public AddPhoneDialog(HostSettings settings, string settingsFile)
        : this(new BridgePairingClient(settings, settingsFile, Path.Combine(AppContext.BaseDirectory, "CodexMobileBridge.exe"))) { }

    private AddPhoneDialog(BridgePairingClient client)
        : this(client.ReadConfiguredOrigin(), client.IssueAsync, Clipboard.SetText) { }

    internal AddPhoneDialog(string? address, Func<string, CancellationToken, Task<BridgePairingInvitation>> issue,
        Action<string> copy)
    {
        this.issue = issue;
        this.copy = copy;
        SuspendLayout();
        BuildWindow();
        origin.Text = address ?? "";
        origin.TextChanged += (_, _) =>
        {
            if (generating) return;
            ClearInvitation();
            ShowPage();
        };
        generate.Click += async (_, _) => await GenerateAsync();
        alternative.Click += (_, _) =>
        {
            Expire();
            if (invitation == null) return;
            manual = !manual;
            showCode.Checked = false;
            ShowPage();
            ActiveControl = manual ? copyLink : alternative;
        };
        showCode.CheckedChanged += (_, _) =>
        {
            Expire();
            code.UseSystemPasswordChar = !showCode.Checked;
        };
        copyLink.Click += (_, _) => CopyActive(useLink: true);
        copyCode.Click += (_, _) => CopyActive(useLink: false);
        expiryTimer.Tick += (_, _) => Expire();
        ResumeLayout(false);
    }

    private async Task GenerateAsync()
    {
        if (generating || invitation != null || closed) return;
        generating = true;
        origin.ReadOnly = true;
        ShowPage();
        try
        {
            var issued = await issue(origin.Text, lifetime.Token);
            if (closed) return;
            origin.Text = issued.Origin;
            invitation = issued;
            code.Text = issued.Code;
            expiryTimer.Start();
            Expire();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (BridgePairingException error) { if (!closed) status.Text = PairingError(error.Error); }
        catch (Exception) { if (!closed) status.Text = PairingError(BridgePairingError.EnrollmentUnavailable); }
        finally
        {
            generating = false;
            if (!closed)
            {
                origin.ReadOnly = false;
                ShowPage(invitation == null ? status.Text : null);
                ActiveControl = invitation == null ? origin : manual ? copyLink : alternative;
            }
        }
    }

    private bool DisplayQr(string link)
    {
        // Draw whole modules and the quiet zone at the actual monitor DPI.
        using var data = QRCodeGenerator.GenerateQrCode(link, QRCodeGenerator.ECCLevel.M);
        var count = data.ModuleMatrix.Count;
        var size = Math.Min(qr.Width, qr.Height) / count;
        if (size < 2) return false;
        var image = new Bitmap(size * count, size * count);
        using (var graphics = Graphics.FromImage(image))
        {
            graphics.Clear(Color.White);
            for (var y = 0; y < count; y++)
                for (var x = 0; x < count; x++)
                    if (data.ModuleMatrix[y][x]) graphics.FillRectangle(Brushes.Black, x * size, y * size, size, size);
        }
        qr.Image = image;
        return true;
    }

    private void Expire()
    {
        if (invitation == null) return;
        var remaining = invitation.ExpiresAt - DateTimeOffset.UtcNow;
        if (remaining > TimeSpan.Zero)
        {
            var seconds = (int)Math.Ceiling(remaining.TotalSeconds);
            countdown.Text = UiText.Format("PairingTimeLeft", $"{seconds / 60}:{seconds % 60:00}");
            return;
        }
        ClearInvitation();
        ShowPage(UiText.Get("PairingExpired"));
        ActiveControl = generate;
    }

    private void ClearInvitation()
    {
        expiryTimer.Stop();
        invitation = null;
        manual = false;
        qr.Visible = false;
        ClearQr();
        code.Clear();
        showCode.Checked = false;
        countdown.Text = "";
    }

    private void ClearQr()
    {
        var image = qr.Image;
        qr.Image = null;
        image?.Dispose();
    }

    private void CopyActive(bool useLink)
    {
        Expire();
        if (!manual || invitation is not { } current) return;
        try
        {
            copy(useLink ? current.Link : current.Code);
            copyLink.Text = useLink ? UiText.Get("PairingLinkCopied") : CopyLinkCaption;
            copyCode.Text = useLink ? CopyCodeCaption : UiText.Get("PairingCodeCopied");
        }
        catch (ExternalException)
        {
            MessageBox.Show(this, UiText.Get("PairingCopyFailed"), Text);
        }
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData != Keys.Escape) return base.ProcessDialogKey(keyData);
        Close();
        return true;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        StopPairing();
        base.OnFormClosed(e);
    }

    private void StopPairing()
    {
        if (closed) return;
        closed = true;
        lifetime.Cancel();
        ClearInvitation();
        expiryTimer.Dispose();
        lifetime.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) StopPairing();
        base.Dispose(disposing);
    }

    private static string PairingError(BridgePairingError error) => error switch
    {
        BridgePairingError.InvalidOrigin => UiText.Get("PairingInvalidOrigin"),
        BridgePairingError.PublicUnavailable => UiText.Get("PairingPublicUnavailable"),
        BridgePairingError.PublicTls => UiText.Get("PairingPublicTls"),
        BridgePairingError.PublicRoutes => UiText.Get("PairingPublicRoutes"),
        BridgePairingError.PublicInternalRoute => UiText.Get("PairingPublicInternalRoute"),
        BridgePairingError.BridgeNotReady => UiText.Get("PairingBridgeNotReady"),
        BridgePairingError.LocalOwner => UiText.Get("PairingLocalOwner"),
        _ => UiText.Get("PairingInvitationFailed")
    };
}
