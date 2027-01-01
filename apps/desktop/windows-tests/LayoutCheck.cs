using System.Globalization;
using System.Reflection;
using CodexMobile.Host;
using CodexMobile.Bridge;
using CodexMobile.Contracts;

internal static class LayoutCheck
{
    sealed class Discovery : ICodexProcessDiscovery
    {
        public int CurrentSessionId => 1;
        public IReadOnlyList<CodexProcessIdentity> ReadProcesses() => [];
        public IReadOnlyList<CodexProcessIdentity> ReadSharedLaunchers() => [];
    }
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    static object Get(object obj, string field) => obj.GetType().GetField(field, Flags)!.GetValue(obj)!;
    static void Set(object obj, string field, object value) => obj.GetType().GetField(field, Flags)!.SetValue(obj, value);
    static void Call(object obj, string name, params object?[] values) => obj.GetType().GetMethod(name, Flags)!.Invoke(obj,values);
    [STAThread]
    static void Main(string[] args)
    {
        Application.SetHighDpiMode(args.Contains("--unaware") ? HighDpiMode.DpiUnaware : HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        if (args.Contains("--visible"))
        {
            Exercise(args.Contains("--ru") ? "ru-RU" : "en-US", capture: false, visible: true);
            return;
        }
        CheckLocalizedResources();
        CheckSharedDesktopRegistration();
        foreach (var culture in new[] { "ru-RU", "en-US" }) Exercise(culture, args.Contains("--capture"));
        Console.WriteLine("PASS Windows overview modes, update choices, DPI layout and placement");
    }

    private static void CheckLocalizedResources()
    {
        var resources = new System.Resources.ResourceManager("CodexMobile.Bridge.BridgeStrings", typeof(UiText).Assembly);
        Dictionary<string, string> ReadExact(CultureInfo culture)
        {
            var set = resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
                ?? throw new InvalidOperationException($"Missing Bridge resources for {culture.Name}.");
            return set.Cast<System.Collections.DictionaryEntry>()
                .ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value!, StringComparer.Ordinal);
        }

        var english = ReadExact(CultureInfo.InvariantCulture);
        var russian = ReadExact(CultureInfo.GetCultureInfo("ru"));
        if (english.Count == 0 || !english.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(russian.Keys))
            throw new InvalidOperationException("The English and Russian Bridge resource keys must match.");
        foreach (var (key, value) in english)
        {
            if (string.IsNullOrWhiteSpace(value) || string.IsNullOrWhiteSpace(russian[key]) ||
                System.Text.CompositeFormat.Parse(value).MinimumArgumentCount !=
                System.Text.CompositeFormat.Parse(russian[key]).MinimumArgumentCount)
                throw new InvalidOperationException($"Invalid Bridge translation for {key}.");
        }

        var previous = CultureInfo.CurrentUICulture;
        try
        {
            var date = new DateOnly(2026, 12, 30);
            foreach (var culture in new[] { "ru-RU", "en-US", "ru-KZ", "fr-FR" })
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
                bool ru = culture.StartsWith("ru-", StringComparison.Ordinal);
                if (UiText.Get("PairingCreateQr") != (ru ? "Создать QR-код" : "Create QR code") ||
                    UiText.Phase(BridgePhase.Ready, false) != (ru ? "Подключено к ChatGPT Desktop" : "Connected to ChatGPT Desktop") ||
                    UiText.Format("PairingTimeLeft", "1:03") != (ru ? "Осталось 1:03" : "Time left 1:03") ||
                    UiText.CompatibilityVerified(date) != (ru
                        ? $"Совместимость в общем режиме подтверждена {date:d}."
                        : $"Shared-mode compatibility verified on {date:d}."))
                    throw new InvalidOperationException($"Wrong Bridge translation or formatting for {culture}.");
            }
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    private static void CheckSharedDesktopRegistration()
    {
        string fixture = Path.Combine(AppContext.BaseDirectory, Path.GetRandomFileName());
        string startup = Path.Combine(fixture, "s");
        string launcher = Path.Combine(fixture, "l");
        string entry = Path.Combine(startup, SharedDesktopStartup.ShortcutName);
        string launcherExe = Path.Combine(launcher, "SharedDesktopLauncher.exe");
        string config = Path.Combine(launcher, "launcher.json");
        bool blocked = false;
        var registration = new SharedDesktopStartup(startup, launcher, _ => blocked);

        void Require(bool state, string description)
        {
            if (!state) throw new InvalidOperationException(description);
        }

        try
        {
            Directory.CreateDirectory(launcher);
            File.WriteAllText(launcherExe, "fixture only");
            File.WriteAllText(config, "{}");
            Require(registration.Read() == SharedDesktopStartupState.Off, "Fresh installation leaves Desktop startup off.");
            registration.SetEnabled(true);
            var original = File.ReadAllBytes(entry);
            Require(registration.Read() == SharedDesktopStartupState.On, "Exact launcher registration reads as on.");
            registration.SetEnabled(true);
            Require(File.ReadAllBytes(entry).SequenceEqual(original), "Repeated enable preserves the exact entry.");
            blocked = true;
            Require(registration.Read() == SharedDesktopStartupState.BlockedByWindows, "Windows can disable a registered entry.");
            blocked = false;
            File.Delete(config);
            Require(registration.Read() == SharedDesktopStartupState.Unavailable, "A missing launcher configuration cannot report on.");
            registration.SetEnabled(false);
            Require(registration.Read() == SharedDesktopStartupState.Off, "Disable removes the exact entry even if the package is missing.");

            File.WriteAllText(entry, new string('x', 32769));
            Require(registration.Read() == SharedDesktopStartupState.Unavailable, "An unrelated entry is unverified.");
            foreach (bool enable in new[] { false, true })
            {
                bool refused = false;
                try { registration.SetEnabled(enable); }
                catch (InvalidOperationException) { refused = true; }
                Require(refused && new FileInfo(entry).Length == 32769, "An unrelated entry is preserved.");
            }
        }
        finally
        {
            File.Delete(entry);
            File.Delete(config);
            File.Delete(launcherExe);
            if (Directory.Exists(startup)) Directory.Delete(startup);
            if (Directory.Exists(launcher)) Directory.Delete(launcher);
            if (Directory.Exists(fixture)) Directory.Delete(fixture);
        }
    }

    private static void CheckPhonePairing(string culture, bool capture)
    {
        const string example = "https://mobile.example.org";
        var syntheticCode = new string('x', 43);
        BridgePairingInvitation Invitation(int seconds, bool local = false) =>
            (BridgePairingInvitation)Activator.CreateInstance(typeof(BridgePairingInvitation), Flags, null,
                [example, syntheticCode, DateTimeOffset.UtcNow.AddSeconds(seconds), local], null)!;
        var issued = Invitation(300);
        int requests = 0;
        var copies = new List<string>();
        Task<BridgePairingInvitation> Issue(string address, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (BridgePairingClient.NormalizeOrigin(address) != example) throw new InvalidOperationException();
            requests++;
            return Task.FromResult(issued);
        }
        using (var phone = new AddPhoneDialog(example, Issue, copies.Add) { Opacity = 0 })
        {
            // Exercise both themes without changing any Windows preferences.
            typeof(BridgeUi).GetProperty("Dark", BindingFlags.Static | BindingFlags.NonPublic)!
                .SetValue(null, culture == "ru-RU");
            phone.Show();
            var origin = (TextBox)Get(phone, "origin");
            var generate = (Button)Get(phone, "generate");
            void CheckPhone(string stage)
            {
                phone.PerformLayout();
                Application.DoEvents();
                Console.WriteLine($"{culture} phone {stage} at {phone.DeviceDpi} DPI: {phone.ClientSize}");
                if (capture)
                {
                    using var bmp = new Bitmap(phone.ClientSize.Width, phone.ClientSize.Height);
                    foreach (Control child in phone.Controls)
                        if (child.Visible) child.DrawToBitmap(bmp, child.Bounds);
                    bmp.Save(Path.Combine(AppContext.BaseDirectory, $"phone-{culture}-{stage}-{phone.DeviceDpi}.png"));
                }
                foreach (var button in Descendants(phone).OfType<Button>().Where(b => b.Visible))
                {
                    var text = TextRenderer.MeasureText(button.Text, button.Font);
                    if (text.Width > button.Width || text.Height > button.Height)
                        throw new InvalidOperationException($"Clipped pairing label {button.Text}");
                    if (phone.VerticalScroll.Visible) phone.ScrollControlIntoView(button);
                    var bounds = button.RectangleToScreen(button.ClientRectangle);
                    for (var parent = button.Parent; parent != null; parent = parent.Parent)
                        if (!parent.RectangleToScreen(parent.ClientRectangle).Contains(bounds))
                            throw new InvalidOperationException($"Clipped pairing button {button.Text} in {parent.GetType().Name}");
                }
            }
            CheckPhone("start");
            if (generate.Top < origin.Parent!.Bottom || generate.Width < origin.Width || phone.BackColor != BridgeUi.Surface ||
                generate.ForeColor != BridgeUi.OnAccent)
                throw new InvalidOperationException("The primary QR action must be directly below the address in the Bridge theme.");
            if (phone.AcceptButton != generate || !generate.Visible || !generate.Enabled ||
                Descendants(phone).OfType<Button>().Count(b => b.Visible) != 1)
                throw new InvalidOperationException("Creating a QR code must be the only initial action.");
            if (requests != 0 || phone.ActiveControl != generate || origin.Text != example)
                throw new InvalidOperationException("The saved address must lead to the focused QR action without issuing a secret.");
            generate.PerformClick();
            CheckPhone("scan");
            var qr = (PictureBox)Get(phone, "qr");
            if (!qr.Visible || qr.Image is not Bitmap bitmap || bitmap.Width < 120 ||
                bitmap.Width > qr.Width || bitmap.Height > qr.Height ||
                bitmap.GetPixel(0, 0).ToArgb() != Color.White.ToArgb())
                throw new InvalidOperationException("The pairing QR code must fit and include a quiet zone.");
            var alternative = (Button)Get(phone, "alternative");
            var link = (Button)Get(phone, "copyLink");
            var copyCode = (Button)Get(phone, "copyCode");
            var showCode = (CheckBox)Get(phone, "showCode");
            var code = (TextBox)Get(phone, "code");
            if (generate.Visible || link.Visible || copyCode.Visible || code.Visible || !alternative.Visible ||
                ((Label)Get(phone, "countdown")).Text.Length == 0 || phone.AcceptButton != null)
                throw new InvalidOperationException("Manual actions compete with the QR code.");
            var compactHeight = phone.LogicalToDeviceUnits(400);
            Call(phone, "ArrangePage", phone.ClientSize.Width, compactHeight);
            if (alternative.Bottom > compactHeight || qr.Bottom > alternative.Top)
                throw new InvalidOperationException("The QR code and alternative must fit a compact screen.");
            alternative.PerformClick();
            CheckPhone("manual");
            if (qr.Visible || !code.Visible || !code.UseSystemPasswordChar)
                throw new InvalidOperationException("The manual code must initially be masked.");
            showCode.Checked = true;
            link.PerformClick();
            copyCode.PerformClick();
            if (code.UseSystemPasswordChar || !copies.SequenceEqual([issued.Link, syntheticCode]))
                throw new InvalidOperationException("The manual actions must use the active invitation.");
            alternative.PerformClick();
            if (!qr.Visible || !code.UseSystemPasswordChar || requests != 1)
                throw new InvalidOperationException("Switching methods must reuse the invitation and hide the code.");
            origin.Text = "";
            if (qr.Visible || qr.Image != null) throw new InvalidOperationException("Pairing image outlived invitation.");
            if (generate.Enabled || code.TextLength != 0) throw new InvalidOperationException("An empty address retained the invitation.");
            origin.Text = "http://localhost";
            generate.PerformClick();
            CheckPhone("error");
            if (qr.Visible || requests != 1 || !((Label)Get(phone, "status")).Text.Contains("HTTPS"))
                throw new InvalidOperationException("An invalid origin needs HTTPS guidance.");
            origin.Text = example;
            issued = Invitation(300, local: true);
            generate.PerformClick();
            CheckPhone("local");
            if (!((Label)Get(phone, "status")).Visible)
                throw new InvalidOperationException("The local-only HTTPS check must be explained.");
            alternative.PerformClick();
            Set(phone, "invitation", Invitation(-1));
            link.PerformClick();
            if (copies.Count != 2 || qr.Image != null || code.TextLength > 0 || !generate.Visible)
                throw new InvalidOperationException("An expired invitation must never reach the clipboard.");
            generate.PerformClick();
            phone.Close();
            if (qr.Image != null || Get(phone, "invitation") != null)
                throw new InvalidOperationException("The pairing window retained a secret after closing.");
        }
    }

    private static void Exercise(string culture, bool capture, bool visible = false)
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "sandbox");
        var settings = new HostSettings
        {
            StateDirectory = Path.Combine(dir, "state"), RuntimeDirectory = Path.Combine(dir,"runtime"),
            ProtectedStateDirectory = Path.Combine(dir, "untouched"), ProtectedStateDirectories=[Path.Combine(dir,"other")],
            CodexHome = dir, CodexExecutable = Path.Combine(dir, "unavailable.exe"), NativeObservationMode="shared"
        };
        var file = Path.Combine(dir, "test.json");
        var supervisor = new BackendSupervisor(settings, null!, null!);
        CultureInfo.CurrentUICulture = new CultureInfo(culture);
        using (var empty = new AddPhoneDialog(settings, file) { Opacity = 0 })
        {
            empty.Show();
            if (((Button)Get(empty, "generate")).Enabled || !((TextBox)Get(empty, "origin")).Focused)
                throw new InvalidOperationException("An unconfigured computer must prompt for its address.");
        }
        try { CheckPhonePairing(culture, capture); }
        finally { BridgeUi.ReadTheme(); }
        var desktopStartup = new SharedDesktopStartup(Path.Combine(dir, "test-startup"), Path.Combine(dir, "test-launcher"), _ => false);
        var lookup = new TaskCompletionSource<BridgeReleaseCandidate?>();
        var lookups = 0;
        using var form = new StatusWindow(settings, file, supervisor, new CodexLauncher(new Discovery()), new LoginStartup(file, settings),
            SystemIcons.Information, () => Task.CompletedTask, desktopStartup, _ => { lookups++; return lookup.Task; });
        form.ShowInTaskbar = visible;
        if (visible) form.Text = "Bridge Overview Test";
        else form.Opacity = 0;
        form.Show();
        Set(form,"<HasSharedModeRestart>k__BackingField",true);
        form.UpdateSnapshot(new BridgeSnapshot(BridgePhase.Ready));
        Set(form,"showManagedVersions",true);
        Set(form,"hasUpdateChannel",true);
        Set(form,"installedVersion","0.11.91-preview.22");
        Set(form,"installedCompatibility",new AppServerCompatibility("0.177.3",new string('a',64)));
        Set(form,"appServer",new ManagedAppServerStatus("0.177.3","0.177.3"));
        Set(form,"candidate",new BridgeReleaseCandidate("0.11.92-preview.1","v1","","","",1,1,new("0.179.0",new string('b',64))));
        Call(form,"UpdateVersionLabels",new object?[]{null});
        form.ShowDesktopConnection(new(DesktopMode.Shared, new Version(26,12,1,1), Running:true));
        var phones = Get(form,"phones");
        var list = new DeviceInfo[]
        {
            new("e7a1281d-b65a-4284-8935-b49ab78b01dc", "Pixel 9 Pro", 0),
            new("9bc10864-f542-47a2-8781-f745ca42d7e9", "Galaxy S24", 0),
            new("60f26c34-32a1-4631-b22a-8bd1ce41ea50", "Android", 0)
        };
        Call(phones,"UpdateList",list,"",true);
        Control Field(string name) => (Control)Get(form,name);
        Button[] UpdateButtons() => Field("releases").Controls.OfType<Button>()
            .Where(button => button.Visible && button != Field("checkUpdates") && button != Field("versions")).ToArray();
        Field("phoneAddress").Text = "https://mobile.example.com";
        Field("copyPhone").Enabled = true;
        var desktopLogin = (CheckBox)Field("desktopLogin");
        var usageLimitContinuation = (CheckBox)Field("usageLimitContinuation");
        var usageLimitPreferenceStatus = Field("usageLimitPreferenceStatus");
        if (visible)
        {
            form.AllowClose = true;
            Directory.CreateDirectory(dir);
            ((CheckBox)Field("login")).Checked = true;
            ((CheckBox)Field("downloadUpdates")).Checked = true;
            form.ShowDesktopConnection(new(DesktopMode.Shared, Running: true));
            form.PerformLayout();
            using var timeout = new System.Windows.Forms.Timer { Interval = 180000 };
            timeout.Tick += (_, _) => form.Close();
            timeout.Start();
            Console.WriteLine($"Visible overview test at {form.DeviceDpi} DPI");
            Application.Run(form);
            return;
        }
        void Assert(bool value,string label)
        {
            if (!value) throw new InvalidOperationException($"{culture} at {form.DeviceDpi} DPI: {label}");
        }
        void Render(string test)
        {
            form.PerformLayout();
            Application.DoEvents();
            Console.WriteLine($"{culture} {test} at {form.DeviceDpi}: {form.ClientSize}, content {Field("body").Size}");
            if (capture && culture=="ru-RU")
            {
                using var bmp = new Bitmap(form.ClientSize.Width, form.ClientSize.Height);
                foreach(Control c in form.Controls)
                    c.DrawToBitmap(bmp,c.Bounds);
                bmp.Save(Path.Combine(AppContext.BaseDirectory, $"{test}-{form.DeviceDpi}.png"));
            }
            foreach (var name in new[] { "hero", "network", "releases", "devices", "footer" })
            {
                var group = Field(name);
                if (!group.Visible) continue;
                foreach(Control child in group.Controls)
                {
                    if(!child.Visible || child.Width==0) continue;
                    Assert(group.ClientRectangle.Contains(child.Bounds), $"{name}: {child.Text} outside {child.Bounds} of {group.Size}");
                    if(child is Button btn && btn.Enabled && btn.Text.Length > 2)
                        Assert(TextRenderer.MeasureText(btn.Text,btn.Font).Width <= btn.Width, "clipped button " + btn.Text);
                }
            }
            Assert(!((Panel)Field("canvas")).HorizontalScroll.Visible, "page must not scroll horizontally");
        }
        Assert(form.Bounds == Rectangle.Intersect(form.Bounds, Screen.FromControl(form).WorkingArea),"outside screen");
        form.ClientSize = form.LogicalToDeviceUnits(new Size(960,640));
        Render("overview");
        Assert(!((Panel)Field("canvas")).VerticalScroll.Visible,"default window scrolls");
        Assert(Field("devices").Visible && Field("network").Visible && Field("releases").Visible,"overview hides a section");
        Assert(desktopLogin.Visible && desktopLogin.Enabled && !desktopLogin.Checked && desktopLogin.Top >= Field("login").Bottom,
            "Desktop sign-in state is visible and separate from Bridge sign-in");
        Assert(usageLimitContinuation.Visible && !usageLimitContinuation.Enabled &&
            usageLimitPreferenceStatus.Visible && usageLimitPreferenceStatus.Top >= usageLimitContinuation.Bottom &&
            !desktopLogin.Bounds.IntersectsWith(usageLimitContinuation.Bounds),
            "quota continuation and its disconnected state are visible without overlapping Desktop sign-in");
        Assert(Field("status").Text == UiText.Phase(BridgePhase.Ready, true), "shared server status");
        Assert(Field("switchCodex").Visible && !Field("startCodex").Visible && form.Shared, "shared action");
        Assert(Field("switchCodex").Text == UiText.RestartDesktop && Field("switchCodex").Enabled, "direct restart");
        Assert(UpdateButtons().SequenceEqual(new[] { Field("installBridge") }), "a newer release offers only Bridge");
        Assert(Field("desktopMode").Text.Contains(culture=="ru-RU" ? "Общий режим" : "Shared mode"), "shared banner");
        foreach (var name in new[] { "copyPhone", "switchCodex", "restart", "copyLocal", "versions", "installBridge", "login", "desktopLogin", "downloadUpdates", "hide" })
        {
            var control = Field(name);
            var background = control.Parent is BridgeUi.Card card ? card.Fill : control.Parent!.BackColor;
            using var bitmap = new Bitmap(control.Width, control.Height);
            using var graphics = Graphics.FromImage(bitmap);
            graphics.Clear(Color.Magenta);
            using var paint = new PaintEventArgs(graphics, control.ClientRectangle);
            Call(control, "OnPaint", paint);
            Assert(bitmap.GetPixel(0, 0).ToArgb() == background.ToArgb(), $"repaint leaves stale pixels in {name}");
            Assert(bitmap.GetPixel(0, control.Height - 1).ToArgb() == background.ToArgb(), $"repaint leaves stale pixels below {name}");
        }
        var status = Field("status").Text;
        form.ShowDesktopConnection(new(DesktopMode.Ordinary, new Version(26,12,1,1), Running:true));
        Assert(Field("switchCodex").Text == UiText.RestartInSharedMode && Field("status").Text == status,"ordinary mode independent of server");
        Render("ordinary");
        form.UpdateSnapshot(new BridgeSnapshot(BridgePhase.Recovering));
        Assert(Field("desktopMode").Text.Contains(culture=="ru-RU" ? "Обычный" : "Ordinary"), "bridge recovery must not change mode");
        form.UpdateSnapshot(new BridgeSnapshot(BridgePhase.Ready));
        form.ShowDesktopConnection(new(DesktopMode.Unverified, Running:true));
        Assert(!Field("startCodex").Visible && !form.Shared, "unverified process is not closed");
        form.ShowDesktopConnection(default);
        Assert(Field("startCodex").Visible && !Field("switchCodex").Visible && Field("startCodex").Enabled, "start action");
        Render("closed");
        Set(form,"installedVersion","0.11.92-preview.1");
        Set(form,"installedCompatibility",new AppServerCompatibility("0.179.0",new string('b',64)));
        Call(form,"UpdateVersionLabels","0.177.3");
        Call(form,"UpdateActions");
        Assert(UpdateButtons().Length == 0 && Field("warning").Text == UiText.UntestedAppServer("0.177.3") &&
            Field("serverVersion").Text == "0.177.3" && Field("versions").Visible && !Field("updatesTitle").Text.Contains('·'),
            "an older App Server receives a compatibility warning without an update offer");
        Set(form,"installedVersion","0.11.91-preview.22");
        Set(form,"installedCompatibility",new AppServerCompatibility("0.177.3",new string('a',64)));
        Set(form,"appServer",new ManagedAppServerStatus("0.179.0","0.179.0"));
        Call(form,"UpdateVersionLabels","0.179.0");
        Call(form,"UpdateActions");
        Assert(UpdateButtons().SequenceEqual(new[] { Field("installBridge") }) && Field("warning").Text == UiText.UntestedAppServer("0.179.0"),
            "a newer untested App Server receives a warning and Bridge can still update");
        var verified = new BridgeCompatibilityFinding(BridgeCompatibilityStatus.Verified, new DateOnly(2026, 12, 14),
            new Uri("https://github.com/kostazol/codex-mobile"), null);
        Call(form, "ShowCatalogCompatibility", verified);
        Assert(Field("warning").Text == UiText.CompatibilityVerified(verified.VerifiedOn) &&
            UpdateButtons().SequenceEqual(new[] { Field("installBridge") }),
            "verified compatibility and the ordinary Bridge update remain independent");
        var incompatible = verified with { Status = BridgeCompatibilityStatus.Incompatible, FixedBridgeVersion = "0.11.94-preview.1" };
        Call(form, "ShowCatalogCompatibility", incompatible);
        Assert(Field("warning").Text == UiText.CompatibilityIncompatible(incompatible.FixedBridgeVersion),
            "a known incompatibility shows the Bridge version carrying the fix");
        Call(form, "ShowCatalogCompatibility", (object)null!);
        Assert(Field("warning").Text == UiText.CompatibilityUnknown, "a missing catalog entry is unverified");
        form.ClientSize = form.LogicalToDeviceUnits(new Size(675,580));
        Render("small");
        form.ClientSize = form.LogicalToDeviceUnits(new Size(500,500));
        Render("compact");
        Call(form, "SelectSection", Enum.Parse(form.GetType().GetNestedType("Section", BindingFlags.NonPublic)!, "Connection"));
        Render("compact-connection");
        Assert(desktopLogin.Visible, "Desktop sign-in state is discoverable in compact Connection");
        Assert(usageLimitContinuation.Visible && usageLimitContinuation.Top >= desktopLogin.Bottom && usageLimitPreferenceStatus.Visible,
            "quota continuation follows the sign-in options in compact Connection");
        form.ShowConnection();
        Assert(Field("releases").Visible && !Field("devices").Visible && Field("startCodex").Visible, "compact section");
        Render("compact-updates");
        var check = (Button)Field("checkUpdates");
        var observed = new TaskCompletionSource<ManagedAppServerStatus>();
        Set(form, "appServerRead", observed.Task);
        check.PerformClick();
        check.PerformClick();
        Assert(lookups == 1 && !check.Enabled && Field("restart").Enabled && check.Text == UiText.Get("CheckingGitHub"),
            "release lookup starts while version discovery is pending, without locking the connection or starting a second check");
        lookup.SetException(new BridgeReleaseException(BridgeReleaseError.Timeout));
        Application.DoEvents();
        Assert(Field("releaseStatus").Text == UiText.Get("ReleaseTimeout") && !check.Enabled &&
            check.Text == UiText.Get("CheckingCompatibility"),
            "the first completed check reports its own failure immediately");
        observed.SetResult((ManagedAppServerStatus)Get(form, "appServer"));
        Application.DoEvents();
        Assert(check.Enabled && UpdateButtons().Length == 1, "failed lookup keeps the previous verified update available");
        var deadline = DateTimeOffset.UtcNow.AddMinutes(15);
        var failure = new BridgeCompatibilityCheckResult(verified, false)
        {
            Error = BridgeCatalogError.Timeout, RequestAttempted = true, RetryAt = deadline
        };
        Call(form, "ShowCatalogResult", failure);
        var failedCatalog = Field("catalogStatus").Text;
        Call(form, "ShowCatalogResult", failure with { Error = BridgeCatalogError.Backoff, RequestAttempted = false });
        Call(form, "ShowCatalogResult", new BridgeCompatibilityCheckResult(verified, false));
        Assert(Field("warning").Text == UiText.Format("CachedCompatibility", UiText.CompatibilityVerified(verified.VerifiedOn)) &&
            failedCatalog.Contains(UiText.Get("CatalogTimeout")) && failedCatalog.Contains(UiText.Format("CatalogRetry", deadline.ToLocalTime())) &&
            failedCatalog == Field("catalogStatus").Text, "cache hits and backoff preserve the catalog failure and the last valid finding");
        Set(form, "downloadFailure", UiText.Get("SetupSaveFailed"));
        Call(form, "UpdateActions");
        Render("compact-update-errors");
        var messages = new[] { Field("warning"), Field("catalogStatus"), Field("releaseStatus"), Field("downloadStatus") };
        Assert(messages.All(message => message.Visible && message.Text.Length > 0) &&
            messages.Zip(messages.Skip(1)).All(pair => pair.First.Bottom <= pair.Second.Top) &&
            Field("releaseStatus").Text == UiText.Get("ReleaseTimeout") && Field("downloadStatus").Text == UiText.Get("SetupSaveFailed"),
            "compact Updates shows compatibility, catalog, release and Setup results on separate lines");
        Call(form, "ShowCatalogResult", new BridgeCompatibilityCheckResult(verified, true) { RequestAttempted = true });
        Assert(!Field("catalogStatus").Visible && Field("releaseStatus").Visible, "catalog recovery only clears its own failure");
        Set(form, "showManagedVersions", false);
        lookup = new();
        lookup.SetResult(null);
        check.PerformClick();
        Assert(check.Enabled && lookups == 2 && !Field("downloadStatus").Visible &&
            Field("releaseStatus").Text == UiText.Get("NoVerifiedUpdates") && UpdateButtons().Length == 0,
            "a successful manual retry clears obsolete errors and reports no newer release inline");
        var fit = WindowPlacement.Fit(new Rectangle(-1200,0,1200,720),new Rectangle(5000,3000,2400,1300),new Size(445,392));
        Assert(fit == new Rectangle(-1200,0,1200,720),"monitor change");
        Directory.CreateDirectory(dir);
        var saved = new WindowPlacement("Test monitor", 17, 26, 903, 641, true);
        var path = Path.Combine(dir, "geometry-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            saved.Save(path);
            Assert(WindowPlacement.Load(path) == saved, "saved window size, position and maximized state");
            File.WriteAllText(path, "{");
            Assert(WindowPlacement.Load(path) is null, "malformed window placement");
        }
        finally { File.Delete(path); }
        form.Hide();
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
