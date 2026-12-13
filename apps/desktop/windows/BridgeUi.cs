using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CodexMobile.Bridge;

internal static class BridgeUi
{
    internal static bool Dark { get; private set; }

    internal static void ReadTheme()
    {
        try
        {
            Dark = !SystemInformation.HighContrast &&
                Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 1) is 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            Dark = false;
        }
    }

    private static Color Shade(int light, int dark, Color contrast) => SystemInformation.HighContrast
        ? contrast : Color.FromArgb(unchecked((int)0xff000000) | (Dark ? dark : light));
    internal static Color Surface => Shade(0xffffff, 0x292c30, SystemColors.Window);
    internal static Color Background => Shade(0xf3f6f7, 0x1c1f23, SystemColors.Control);
    internal static Color Ink => Shade(0x18252c, 0xf4f6fa, SystemColors.WindowText);
    internal static Color Muted => Shade(0x566570, 0xb4c0ca, SystemColors.WindowText);
    internal static Color Accent => Shade(0x067668, 0x58d7bb, SystemColors.Highlight);
    internal static Color OnAccent => Shade(0xffffff, 0x0c2529, SystemColors.HighlightText);
    internal static Color Edge => Shade(0xdce3e6, 0x454c54, SystemColors.WindowText);
    internal static Color Tint => Shade(0xeaf5f3, 0x203c39, SystemColors.Window);
    internal static Color Danger => Shade(0xb43d3c, 0xffaaa9, SystemColors.WindowText);
    internal static Color Success => Shade(0x076c55, 0x67d9b2, SystemColors.WindowText);
    internal static Color Amber => Shade(0x915109, 0xffca7e, SystemColors.WindowText);
    internal static Color Warm => Shade(0xfff6e9, 0x403122, SystemColors.Window);

    public static int Px(Control control, int value) => control.LogicalToDeviceUnits(value);

    internal const TextFormatFlags KeepPaintClip =
        TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform;

    internal static void SetCaptionTheme(Form form)
    {
        if (!form.IsHandleCreated || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        const uint useImmersiveDarkMode = 20;
        int enabled = Dark ? 1 : 0;
        _ = DwmSetWindowAttribute(form.Handle, useImmersiveDarkMode, in enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr window, uint attribute, in int value, uint size);

    public static Label Label(string text, float size = 10f, bool bold = false) => new()
    {
        Text = text, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft, AutoSize = true,
        Font = new Font(bold ? "Segoe UI Semibold" : "Segoe UI", size), ForeColor = Ink
    };

    public static Button Button(string text, bool primary = false, bool quiet = false, string? glyph = null) =>
        new ActionButton(primary, quiet, glyph) { Text = text };

    public static int IconWidth(Button button) => button is ActionButton { Glyph: not null } ? Px(button, 22) : 0;

    public static Label IconLabel(string glyph) => new()
    {
        Text = glyph, Font = new Font("Segoe MDL2 Assets", 11), TextAlign = ContentAlignment.MiddleCenter,
        AccessibleRole = AccessibleRole.None, ForeColor = Muted, UseMnemonic = false
    };

    public static Button IconButton(string glyph, string accessibleName)
    {
        var button = Button(glyph, quiet: true);
        button.Font = new Font("Segoe Fluent Icons", 11.5f);
        if (!button.Font.Name.Equals("Segoe Fluent Icons", StringComparison.OrdinalIgnoreCase))
            button.Font = new Font("Segoe MDL2 Assets", 11.5f);
        button.AccessibleName = accessibleName;
        return button;
    }

    public static void Round(Graphics graphics, Rectangle bounds, int radius, Color fill, Color? stroke = null)
    {
        bounds.Width--;
        bounds.Height--;
        int d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (d < 1) return;
        using var shape = new GraphicsPath();
        shape.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        shape.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        shape.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        shape.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        shape.CloseFigure();
        using var brush = new SolidBrush(fill);
        var previous = graphics.SmoothingMode;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.FillPath(brush, shape);
        if (stroke.HasValue)
        {
            using var pen = new Pen(stroke.Value);
            graphics.DrawPath(pen, shape);
        }
        graphics.SmoothingMode = previous;
    }

    public static void Style(Button button, bool primary)
    {
        if (button is ActionButton action) action.Apply(primary);
    }

    public static void Refresh(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            if (child is ActionButton button) button.Apply(button.Primary);
            if (child is Label) child.ForeColor = Ink;
            if (child.HasChildren) Refresh(child);
        }
    }

    internal static void SetChildBackgrounds(Control container, Color color)
    {
        foreach (Control child in container.Controls)
            if (child is System.Windows.Forms.Label or ButtonBase) child.BackColor = color;
    }

    private static void FillControl(Control control, Graphics graphics)
    {
        // ButtonBase paints as opaque. Fully initialize the buffer on every
        // WM_PAINT, including the pixels outside a rounded button.
        using var brush = new SolidBrush(control.BackColor);
        graphics.FillRectangle(brush, control.ClientRectangle);
    }

    private sealed class ActionButton : Button
    {
        private readonly bool quiet;
        private bool hovering;
        internal bool Primary { get; private set; }
        private readonly Font? iconFont;
        internal string? Glyph { get; }
        internal ActionButton(bool primary, bool quiet, string? glyph)
        {
            Glyph = glyph;
            if (glyph != null) iconFont = new Font("Segoe MDL2 Assets", 10.5f);
            this.quiet = quiet;
            AutoSize = false;
            UseMnemonic = false;
            Cursor = Cursors.Hand;
            Font = new Font("Segoe UI Semibold", 9.5f);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            BackColor = Surface;
            DoubleBuffered = true;
            Apply(primary);
        }

        public void Apply(bool primary)
        {
            Primary = primary;
            ForeColor = primary ? OnAccent : quiet ? Muted : Ink;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hovering = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hovering = false;
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) iconFont?.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            FillControl(this, e.Graphics);
            bool hover = Enabled && hovering;
            var background = Primary ? Enabled ? Accent : Muted : hover ? Tint : quiet ? BackColor : Surface;
            Round(e.Graphics, ClientRectangle, Px(this, 7), background,
                Focused || hover ? Accent : !quiet && !Primary ? Edge : null);
            var textBounds = ClientRectangle;
            var color = Enabled || Primary ? ForeColor : Muted;
            if (Glyph != null && iconFont != null && Width >= TextRenderer.MeasureText(Text, Font).Width + IconWidth(this))
            {
                var leading = IconWidth(this);
                var left = (Width - leading - TextRenderer.MeasureText(Text, Font).Width) / 2;
                TextRenderer.DrawText(e.Graphics, Glyph, iconFont, new Rectangle(left, 0, leading, Height), color,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | KeepPaintClip);
                textBounds.X += leading;
                textBounds.Width -= leading;
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, textBounds, color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | KeepPaintClip);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -4, -4), ForeColor, background);
        }
    }

    internal sealed class Card : Panel
    {
        internal Color Fill = Surface;
        internal Color Border = Edge;
        internal int Divider;
        public Card() { DoubleBuffered = ResizeRedraw = true; }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Round(e.Graphics, ClientRectangle, Px(this, 12), Fill, Border);
            if (Divider > 0)
            {
                using var pen = new Pen(Edge);
                e.Graphics.DrawLine(pen, Px(this, 15), Divider, Width - Px(this, 15), Divider);
            }
        }
    }

    internal sealed class Switch : CheckBox
    {
        internal Switch(string text)
        {
            Text = text;
            AccessibleName = text;
            Cursor = Cursors.Hand;
            AutoSize = false;
            Font = new Font("Segoe UI", 9.5f);
            UseVisualStyleBackColor = false;
            BackColor = Surface;
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            FillControl(this, e.Graphics);
            int w = Px(this, 36), h = Px(this, 20), inset = Px(this, 4);
            var track = new Rectangle(Width - w, (Height - h) / 2, w, h);
            Round(e.Graphics, track, h / 2, Checked ? Accent : Background, Checked ? Accent : Muted);
            var thumb = new Rectangle(Checked ? Width - h + inset : track.Left + inset, track.Top + inset,
                h - 2 * inset, h - 2 * inset);
            Round(e.Graphics, thumb, h / 2, Checked ? OnAccent : Muted);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(0, 0, track.Left - Px(this, 5), Height),
                Enabled ? Ink : Muted, TextFormatFlags.WordBreak | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | KeepPaintClip);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle);
        }
    }
}
