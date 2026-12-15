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
        foreach (var culture in new[] { "ru-RU", "en-US" }) Exercise(culture, args.Contains("--capture"));
        Console.WriteLine("PASS Windows overview modes, update choices, DPI layout and placement");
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
        using var form = new StatusWindow(settings, file, supervisor, new CodexLauncher(new Discovery()), new LoginStartup(file, settings), SystemIcons.Information, () => Task.CompletedTask);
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
        Field("login").Text = culture=="ru-RU" ? "Запускать при входе в Windows" : "Start when I sign in to Windows";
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
        Assert(Field("status").Text == UiText.Phase(BridgePhase.Ready, true), "shared server status");
        Assert(Field("switchCodex").Visible && !Field("startCodex").Visible && form.Shared, "shared action");
        Assert(Field("switchCodex").Text == UiText.RestartDesktop && Field("switchCodex").Enabled, "direct restart");
        Assert(UpdateButtons().SequenceEqual(new[] { Field("installBridge") }), "a newer release offers only Bridge");
        Assert(Field("desktopMode").Text.Contains(culture=="ru-RU" ? "Общий режим" : "Shared mode"), "shared banner");
        foreach (var name in new[] { "copyPhone", "switchCodex", "restart", "copyLocal", "versions", "installBridge", "login", "downloadUpdates", "hide" })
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
        form.ShowConnection();
        Assert(Field("releases").Visible && !Field("devices").Visible && Field("startCodex").Visible, "compact section");
        Render("compact-updates");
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
}
