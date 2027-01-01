using static CodexMobile.Bridge.BridgeUi;

namespace CodexMobile.Bridge;

internal sealed partial class StatusWindow
{
    private static int Measure(Control control) =>
        TextRenderer.MeasureText(control.Text, control.Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;

    private int ButtonWidth(Button button) => Measure(button) + P(22) + IconWidth(button);

    private int TextHeight(Control control, int width) => control.Text.Length == 0 ? 0 :
        TextRenderer.MeasureText(control.Text, control.Font, new Size(Math.Max(1, width), int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (!built || arranging || IsDisposed || WindowState == FormWindowState.Minimized) return;
        arranging = true;
        try
        {
            var width = ClientSize.Width;
            var footerHeight = P(51);
            footer.SetBounds(0, ClientSize.Height - footerHeight, width, footerHeight);
            quit.SetBounds(P(15), P(8), ButtonWidth(quit), P(34));
            int hideWidth = ButtonWidth(hide);
            hide.SetBounds(width - hideWidth - P(18), P(8), hideWidth, P(34));
            closingHint.TextAlign = ContentAlignment.MiddleRight;
            int space = hide.Left - quit.Right - P(20);
            closingHint.Visible = space >= Measure(closingHint) + P(8);
            closingHint.SetBounds(quit.Right + P(8), 0, Math.Max(0, space), footerHeight);
            canvas.SetBounds(0, 0, width, Math.Max(0, footer.Top));
            // Measure without a scrollbar first. Reserve its width only if the resulting content overflows.
            int height = ArrangePage(width, canvas.ClientSize.Height);
            if (height > canvas.ClientSize.Height)
            {
                width -= SystemInformation.VerticalScrollBarWidth;
                height = ArrangePage(width, canvas.ClientSize.Height);
            }
            body.Size = new Size(Math.Max(1, width), height);
            canvas.AutoScrollMinSize = new Size(0, height);
            body.Location = canvas.AutoScrollPosition;
        }
        finally { arranging = false; }
    }

    private int ArrangePage(int width, int available)
    {
        bool compact = width < P(665);
        int outer = P(width < P(800) ? 12 : 20), gap = P(14);
        int inner = Math.Max(1, width - outer * 2);
        int y = ArrangeHeader(outer, inner);
        var phoneWidth = compact ? inner : (inner - gap) / 2;
        var cardWidth = compact ? inner : inner - phoneWidth - gap;
        bool roomy = !compact && available >= P(568) && cardWidth >= P(416);
        int netHeight = ArrangeConnection(cardWidth, roomy);
        int releaseHeight = HasVersionPanel ? ArrangeUpdates(cardWidth, roomy) : 0;
        int bottom = P(14);
        if (roomy && HasVersionPanel && y + netHeight + gap + releaseHeight + bottom > available)
            releaseHeight = ArrangeUpdates(cardWidth, false);
        var height = Math.Max(P(255), available - y - bottom);
        devices.Padding = new Padding(P(12));
        foreach (var fold in folds) fold.Visible = false;
        if (compact)
        {
            // One expanded section keeps the desktop action accessible on small monitors.
            int foldHeight = P(41), spacing = P(8);
            int room = Math.Max(P(242), height - (HasVersionPanel ? 2 : 1) * (foldHeight + spacing));
            void Place(Section id, Control card, int desired)
            {
                bool open = section == id;
                card.Visible = open;
                var fold = folds[(int)id];
                fold.Visible = !open;
                var active = open ? card : fold;
                active.SetBounds(outer, y, inner, open ? desired : foldHeight);
                y = active.Bottom + spacing;
            }
            Place(Section.Phones, devices, room);
            Place(Section.Connection, network, netHeight);
            if (HasVersionPanel) Place(Section.Updates, releases, releaseHeight);
            else releases.Visible = false;
            return Math.Max(available, y - spacing + bottom);
        }

        devices.Visible = network.Visible = true;
        releases.Visible = HasVersionPanel;
        int right = outer + phoneWidth + gap;
        height = Math.Max(height, netHeight + (HasVersionPanel ? gap + releaseHeight : 0));
        devices.SetBounds(outer, y, phoneWidth, height);
        network.SetBounds(right, y, cardWidth, netHeight);
        if (HasVersionPanel)
        {
            int space = devices.Bottom - network.Bottom - gap;
            releases.SetBounds(right, network.Bottom + gap, cardWidth, Math.Min(space, releaseHeight + P(34)));
            if (hasUpdateChannel)
            {
                downloadUpdates.Top += releases.Height - releaseHeight;
                releases.Divider = downloadUpdates.Top - P(1);
            }
        }
        return devices.Bottom + bottom;
    }

    private int ArrangeHeader(int left, int width)
    {
        Button action = showStart ? startCodex : switchCodex;
        var inset = P(16);
        int icon = P(44), x = inset + icon + P(12);
        int buttonWidth = Math.Min(width - 2 * inset, ButtonWidth(action) + P(6));
        bool stack = width - x - buttonWidth - 2 * inset < P(264);
        var textWidth = Math.Max(P(50), width - x - inset - (stack ? 0 : buttonWidth + inset));
        int titleHeight = Math.Max(P(21), TextHeight(desktopTitle, textWidth));
        int textHeight = titleHeight + Math.Max(P(29), TextHeight(desktopMode, textWidth));
        var height = textHeight + P(30) + (stack ? P(44) : 0);
        hero.SetBounds(left, P(7), width, height);
        symbol.SetBounds(inset, P(15) + (textHeight - icon) / 2, icon, icon);
        desktopTitle.SetBounds(x, P(15), textWidth, titleHeight);
        desktopMode.SetBounds(x, desktopTitle.Bottom, textWidth, textHeight - titleHeight);
        if (stack) action.SetBounds(inset, desktopMode.Bottom + P(7), width - 2 * inset, P(37));
        else action.SetBounds(width - inset - buttonWidth, (height - P(38)) / 2, buttonWidth, P(38));

        int row = P(34), y = hero.Bottom + P(5);
        int dot = P(17);
        var statusWidth = Measure(status) + P(4) + dot;
        int caption = Measure(originCaption) + P(4);
        bool secondRow = width - statusWidth - row - P(14) < P(202);
        bool withCaption = width - (secondRow ? 0 : statusWidth + P(14)) - row - caption > P(218);
        int statusHeight = secondRow ? Math.Max(P(21), TextHeight(status, width - dot)) : row;
        statusDot.SetBounds(left, y, dot, statusHeight);
        status.SetBounds(left + dot, y, (secondRow ? width : statusWidth) - dot, statusHeight);
        if (secondRow) y += statusHeight;
        copyPhone.SetBounds(left + width - row, y, row, row);
        int originWidth = Math.Min(Measure(phoneAddress) + P(6),
            width - row - (withCaption ? caption : 0) - (secondRow ? 0 : statusWidth + P(14)));
        int originLeft = secondRow ? left + (withCaption ? caption : 0) : copyPhone.Left - originWidth;
        originCaption.Visible = withCaption;
        originCaption.SetBounds(originLeft - caption, y, caption, row);
        phoneAddress.SetBounds(originLeft, y, originWidth, row);
        if (secondRow) copyPhone.Left = phoneAddress.Right;
        return y + row + P(8);
    }

    private int ArrangeConnection(int width, bool roomy)
    {
        int pad = P(14), right = width - pad, w = right - pad, row = P(roomy && desktopStartup is null ? 41 : 35);
        int button = Math.Min(w, ButtonWidth(restart));
        bool wrap = w - button < Measure(connectionTitle);
        connectionTitle.SetBounds(pad, P(8), wrap ? w : w - button, row);
        restart.SetBounds(right - button, wrap ? connectionTitle.Bottom : connectionTitle.Top, button, row);
        int y = restart.Bottom + P(3);
        int text = Math.Min(w - row, Measure(localAddress) + P(6));
        int icon = P(25);
        bool separate = w - row - text - icon < Measure(localCaption);
        localIcon.SetBounds(pad, y, icon, row);
        localCaption.SetBounds(pad + icon, y, (separate ? w : w - row - text) - icon, row);
        if (separate) y += row;
        localAddress.SetBounds(right - row - text, y, text, row);
        copyLocal.SetBounds(right - row, y, row, row);
        y += row;
        portIcon.SetBounds(pad, y, icon, row);
        portCaption.SetBounds(pad + icon, y, w - P(96) - icon, row);
        portValue.SetBounds(right - P(96), y, P(96) - row, row);
        editPort.SetBounds(right - row, y, row, row);
        network.Divider = y + row;
        int switchesTop = y + row + P(2);
        int columnGap = roomy ? P(14) : 0;
        int startupWidth = roomy ? (w - columnGap) / 2 : w;
        int continuationWidth = roomy ? w - startupWidth - columnGap : w;
        void ArrangeSwitch(CheckBox control, int x, int top, int span) =>
            control.SetBounds(x, top, span, Math.Max(row, TextHeight(control, span - P(43)) + P(8)));

        ArrangeSwitch(login, pad, switchesTop, startupWidth);
        int startupBottom = login.Bottom;
        if (desktopStartup is not null)
        {
            ArrangeSwitch(desktopLogin, pad, startupBottom, startupWidth);
            startupBottom = desktopLogin.Bottom;
        }
        int continuationLeft = roomy ? pad + startupWidth + columnGap : pad;
        ArrangeSwitch(usageLimitContinuation, continuationLeft, roomy ? switchesTop : startupBottom, continuationWidth);
        usageLimitPreferenceStatus.SetBounds(continuationLeft, usageLimitContinuation.Bottom, continuationWidth,
            TextHeight(usageLimitPreferenceStatus, continuationWidth));
        return Math.Max(startupBottom, usageLimitPreferenceStatus.Bottom) + P(roomy ? 6 : 9);
    }

    private int ArrangeUpdates(int width, bool roomy)
    {
        int pad = P(14), right = width - pad, w = right - pad, row = P(roomy ? 40 : 35);
        int action = hasUpdateChannel ? Math.Min(w, ButtonWidth(checkUpdates)) : 0;
        bool wrap = w - action < Measure(updatesTitle);
        updatesTitle.SetBounds(pad, P(8), wrap ? w : w - action, row);
        checkUpdates.SetBounds(right - action, wrap ? updatesTitle.Bottom : updatesTitle.Top, action, row);
        int y = checkUpdates.Bottom + P(1);
        int next = showBridge ? Measure(nextBridge) : 0;
        int current = Math.Max(Measure(bridgeVersion), Measure(serverVersion));
        int icon = P(25);
        int caption = icon + Math.Max(Measure(bridgeCaption), Measure(serverCaption) + P(28));
        bool stack = caption + current + next + P(12) > w;
        void VersionRow(Label glyph, Label name, Label installed, Label? target, Button? info)
        {
            glyph.SetBounds(pad, y, icon, stack ? P(25) : row);
            name.SetBounds(pad + icon, y, Measure(name), glyph.Height);
            info?.SetBounds(name.Right, y, P(26), name.Height);
            if (stack) y += name.Height;
            int split = Math.Min(w, current + P(3));
            int targetWidth = target is null ? 0 : next;
            int x = stack ? pad : right - targetWidth - split - P(5);
            installed.TextAlign = stack ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleRight;
            installed.SetBounds(x, y, split, stack ? P(24) : row);
            if (target is not null)
            {
                if (stack && targetWidth + split > w) y += installed.Height;
                target.TextAlign = stack ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft;
                target.SetBounds(right - targetWidth, y, targetWidth, installed.Height);
            }
            y += installed.Height;
        }
        VersionRow(bridgeIcon, bridgeCaption, bridgeVersion, nextBridge, null);
        if (showManagedVersions) VersionRow(serverIcon, serverCaption, serverVersion, null, versions);
        void Note(Label item)
        {
            item.Visible = item.Text.Length > 0;
            if (item.Text.Length == 0) return;
            item.SetBounds(pad, y, w, TextHeight(item, w) + P(6));
            y = item.Bottom;
        }
        Note(warning);
        Note(catalogStatus);
        Note(releaseStatus);
        if (showBridge)
        {
            int size = Math.Min(w, ButtonWidth(installBridge));
            installBridge.SetBounds(right - size, y + P(2), size, row);
            y += row + P(7);
        }
        Note(downloadStatus);
        Note(preferenceStatus);
        if (hasUpdateChannel)
        {
            releases.Divider = y;
            downloadUpdates.SetBounds(pad, y + P(1), w, Math.Max(row, TextHeight(downloadUpdates, w - P(43)) + P(8)));
            y = downloadUpdates.Bottom;
        }
        return y + P(8);
    }
}
