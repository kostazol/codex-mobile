using System.Runtime.InteropServices;
using CodexMobile.Contracts;

namespace CodexMobile.Bridge;

internal sealed class PhoneRow : Panel
{
    private const TextFormatFlags Plain = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | BridgeUi.KeepPaintClip;
    private const TextFormatFlags Wrap = Plain | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl;
    private readonly Button header = new() { FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, TabIndex = 0 };
    private readonly Label caption = BridgeUi.Label(UiText.Text("Device ID", "ID устройства"), 8.5f);
    private readonly Label id = new() { UseMnemonic = false };
    private readonly Button copy = BridgeUi.IconButton("\uE8C8", UiText.Text("Copy device ID", "Скопировать ID устройства"));
    private readonly Label access = BridgeUi.Label(UiText.Text("Allowed until revoked", "Доступ до отзыва"), 9.5f);
    private readonly Button revoke = BridgeUi.Button(UiText.Text("Revoke access", "Отозвать доступ"), quiet: true);
    private readonly Font nameFont = new("Segoe UI Semibold", 10.5f);
    private readonly Font mono = new("Consolas", 8.75f);
    private readonly string name;
    private readonly string shortId;
    private Rectangle idBox;
    private int nameHeight;
    private bool expanded;

    public DeviceInfo Device { get; }

    public PhoneRow(DeviceInfo device, string name, ToolTip hints, Action<PhoneRow> toggle, Func<PhoneRow, Task> revokePhone)
    {
        Device = device;
        this.name = name;
        shortId = "…" + device.Id[^8..].ToUpperInvariant();
        DoubleBuffered = ResizeRedraw = true;
        header.FlatAppearance.BorderSize = 0;
        header.Paint += DrawHeader;
        header.Click += (_, _) => toggle(this);
        caption.AutoSize = access.AutoSize = false;
        access.TextAlign = ContentAlignment.MiddleLeft;
        id.Font = mono;
        id.AccessibleName = caption.Text + " " + device.Id;
        copy.TabIndex = 1;
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(device.Id);
                hints.Show(UiText.Text("ID copied", "ID скопирован"), copy, 0, copy.Height, 1500);
            }
            catch (ExternalException)
            {
                MessageBox.Show(this, UiText.Text("Windows could not copy. Try again.", "Windows не удалось скопировать. Попробуйте ещё раз."), caption.Text);
            }
        };
        revoke.TabIndex = 2;
        revoke.Click += async (_, _) => await revokePhone(this);
        Controls.AddRange([header, caption, id, copy, access, revoke]);
        SetExpanded(false);
    }

    public void FocusHeader() => header.Focus();
    public void AllowRevoke(bool enabled) => revoke.Enabled = enabled;

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (header.Focused && Parent is { } list)
        {
            if (keyData is Keys.Up or Keys.Down)
            {
                var index = list.Controls.GetChildIndex(this) + (keyData == Keys.Up ? -1 : 1);
                if (index >= 0 && index < list.Controls.Count && list.Controls[index] is PhoneRow next)
                    next.FocusHeader();
                return true;
            }
            if (keyData is Keys.Left or Keys.Right)
            {
                if (expanded != (keyData == Keys.Right)) header.PerformClick();
                return true;
            }
        }
        return base.ProcessDialogKey(keyData);
    }

    public void SetExpanded(bool value)
    {
        expanded = value;
        header.AccessibleName = name + ", " + shortId + ", " + (expanded
            ? UiText.Text("Collapse details", "Свернуть сведения")
            : UiText.Text("Show details", "Показать сведения"));
        caption.Visible = id.Visible = copy.Visible = access.Visible = revoke.Visible = expanded;
        ApplyTheme();
    }

    public void ApplyTheme()
    {
        BackColor = caption.BackColor = id.BackColor = copy.BackColor = BridgeUi.Surface;
        header.BackColor = expanded ? BridgeUi.Tint : BridgeUi.Surface;
        header.FlatAppearance.MouseOverBackColor = expanded ? BridgeUi.Tint : BridgeUi.Background;
        header.FlatAppearance.MouseDownBackColor = BridgeUi.Tint;
        access.BackColor = revoke.BackColor = BridgeUi.Tint;
        access.ForeColor = BridgeUi.Success;
        revoke.ForeColor = BridgeUi.Danger;
        copy.ForeColor = caption.ForeColor = BridgeUi.Muted;
        id.ForeColor = BridgeUi.Ink;
        Invalidate(true);
    }

    private int Px(int units) => BridgeUi.Px(this, units);

    public void Arrange(int top, int width)
    {
        int inset = Px(6), margin = Px(12), button = Px(34);
        int textWidth = Math.Max(Px(40), width - 2 * inset - Px(80));
        nameHeight = expanded
            ? TextRenderer.MeasureText(name, nameFont, new Size(textWidth, int.MaxValue), Wrap).Height
            : nameFont.Height;
        int headerHeight = Math.Max(Px(54), nameHeight + mono.Height + 2 * inset);
        header.SetBounds(inset, inset, Math.Max(0, width - 2 * inset), headerHeight);
        int height = header.Bottom + inset;
        if (expanded)
        {
            int left = margin + Px(9);
            int idWidth = Math.Max(1, width - left - margin - button - inset);
            // Wrap on an existing UUID separator. Copy always uses the unmodified ID.
            id.Text = TextRenderer.MeasureText(Device.Id, mono).Width <= idWidth
                ? Device.Id : Device.Id[..24] + Environment.NewLine + Device.Id[24..];
            int idHeight = id.GetPreferredSize(new Size(idWidth, 0)).Height;
            int captionHeight = caption.PreferredHeight;
            idBox = new Rectangle(margin, height, Math.Max(0, width - 2 * margin),
                Math.Max(Px(50), captionHeight + idHeight + 2 * inset));
            caption.SetBounds(left, idBox.Top + (idBox.Height - captionHeight - idHeight) / 2, idWidth, captionHeight);
            id.SetBounds(left, caption.Bottom, idWidth, idHeight);
            copy.SetBounds(idBox.Right - button - Px(3), idBox.Top + (idBox.Height - button) / 2, button, button);

            var actionWidth = TextRenderer.MeasureText(revoke.Text, revoke.Font).Width + Px(18);
            bool stack = access.PreferredWidth + Px(26) + actionWidth > idBox.Width;
            int accessLeft = margin + Px(21);
            access.SetBounds(accessLeft, idBox.Bottom + inset, Math.Max(0, idBox.Right - accessLeft - (stack ? 0 : actionWidth)), button);
            revoke.SetBounds(stack ? margin : idBox.Right - actionWidth, stack ? access.Bottom : access.Top, actionWidth, button);
            height = revoke.Bottom + Px(9);
        }
        SetBounds(0, top, width, height);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        if (!expanded || Width < Px(40)) return;
        BridgeUi.Round(e.Graphics, ClientRectangle, Px(9), BridgeUi.Tint, BridgeUi.Edge);
        BridgeUi.Round(e.Graphics, idBox, Px(6), BridgeUi.Surface, BridgeUi.Edge);
        DrawIcon(e.Graphics, "\uE83D", new Rectangle(idBox.Left, access.Top, Px(16), access.Height), BridgeUi.Success);
    }

    private void DrawHeader(object? sender, PaintEventArgs e)
    {
        int tile = Px(38), left = Px(54);
        var icon = new Rectangle(Px(6), (header.Height - tile) / 2, tile, tile);
        BridgeUi.Round(e.Graphics, icon, Px(9), expanded ? Color.FromArgb(22, BridgeUi.Accent) : BridgeUi.Background);
        DrawIcon(e.Graphics, "\uE8EA", icon, expanded ? BridgeUi.Accent : BridgeUi.Muted);
        DrawIcon(e.Graphics, expanded ? "\uE70E" : "\uE70D",
            new Rectangle(header.Width - Px(26), 0, Px(24), header.Height), BridgeUi.Muted);
        int width = Math.Max(1, header.Width - left - Px(26));
        int top = (header.Height - nameHeight - mono.Height - Px(3)) / 2;
        TextRenderer.DrawText(e.Graphics, name, nameFont, new Rectangle(left, top, width, nameHeight), BridgeUi.Ink,
            expanded ? Wrap : Plain | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(e.Graphics, shortId, mono,
            new Rectangle(left, top + nameHeight + Px(3), width, mono.Height), BridgeUi.Muted, Plain);
    }

    private void DrawIcon(Graphics graphics, string glyph, Rectangle bounds, Color color) =>
        TextRenderer.DrawText(graphics, glyph, copy.Font, bounds, color,
            Plain | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            nameFont.Dispose();
            mono.Dispose();
        }
        base.Dispose(disposing);
    }
}
