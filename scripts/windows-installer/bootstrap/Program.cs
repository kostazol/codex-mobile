using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Codex Mobile Setup")]
[assembly: AssemblyProduct("Codex Mobile Setup")]

internal static class Program
{
    private const string Title = "Codex Mobile Setup";
    private const string UpdateUiFlag = "-ShowUpdateUi";

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll")]
    private static extern uint GetConsoleProcessList(uint[] processIds, uint count);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);

    [STAThread]
    public static int Main(string[] args)
    {
        bool updateUi = HasFlag(args, UpdateUiFlag);
        bool update = HasFlag(args, "-Update") || HasFlag(args, "-UpdateAppServer");
        bool prepare = HasFlag(args, "-PrepareAppServer");
        bool headless = HasFlag(args, "-ValidateOnly") || HasFlag(args, "-NonInteractive") || prepare;
        bool showUi = !headless && (update || args.Length == 0);
        try
        {
            if (updateUi && (!update || headless))
                throw new ArgumentException("-ShowUpdateUi requires -Update or -UpdateAppServer in interactive Setup.");
            int prepared = Array.FindIndex(args, argument => SameFlag(argument, "-PreparedAppServerDirectory"));
            if (prepared >= 0)
            {
                string directory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AppServer");
                if (prepared + 1 >= args.Length || !string.Equals(args[prepared + 1], directory, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Use the App Server preparation directory beside this Setup.");
            }
            args = Array.FindAll(args, argument => !SameFlag(argument, UpdateUiFlag));
            using (Stream payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("CodexMobileSetup.Payload.zip"))
            {
                if (payload == null) throw new InvalidOperationException("This Setup executable does not contain an installer payload.");
                string staging = Path.Combine(Path.GetTempPath(), "CodexMobileSetup-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(staging);
                try
                {
                    using (var archive = new ZipArchive(payload, ZipArchiveMode.Read)) archive.ExtractToDirectory(staging);
                    return showUi ? RunWindow(staging, args) : RunInstaller(staging, args, null);
                }
                finally { CleanStaging(staging); }
            }
        }
        catch (Exception error)
        {
            if (showUi) MessageBox.Show(error.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            else Console.Error.WriteLine(Title + ": " + error.Message);
            return 1;
        }
    }

    private static bool SameFlag(string argument, string name)
    {
        return string.Equals(argument, name, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasFlag(string[] args, string name)
    {
        return Array.Exists(args, argument => SameFlag(argument, name));
    }

    private static string Text(string english, string russian)
    {
        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? russian : english;
    }

    private static int RunWindow(string staging, string[] args)
    {
        var console = GetConsoleWindow();
        if (console != IntPtr.Zero && GetConsoleProcessList(new uint[2], 2) == 1) ShowWindow(console, 0);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var logs = local.Length == 0 ? null : Path.Combine(local, "CodexMobile", "SetupLogs");
        using (var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
        using (var window = new SetupWindow(staging, args, logs))
        {
            if (icon != null) window.Icon = icon;
            Application.Run(window);
            return window.ExitCode;
        }
    }

    private static int RunInstaller(string staging, string[] args, Action<string, string> output)
    {
        string powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var arguments = new StringBuilder("-NoProfile -ExecutionPolicy Bypass -File ");
        arguments.Append(QuoteArgument(Path.Combine(staging, "install.ps1")));
        foreach (string argument in args) arguments.Append(' ').Append(QuoteArgument(argument));
        var command = new ProcessStartInfo(powershell, arguments.ToString()) { UseShellExecute = false };
        command.EnvironmentVariables.Remove("PSModulePath");
        if (HasFlag(args, "-PrepareAppServer")) command.CreateNoWindow = true;
        if (output != null)
        {
            command.CreateNoWindow = true;
            command.RedirectStandardOutput = true;
            command.RedirectStandardError = true;
        }
        using (Process installer = Process.Start(command))
        {
            if (installer == null) throw new InvalidOperationException("Windows PowerShell did not start.");
            if (output != null)
            {
                installer.OutputDataReceived += (_, message) => { if (message.Data != null) output("stdout", message.Data); };
                installer.ErrorDataReceived += (_, message) => { if (message.Data != null) output("stderr", message.Data); };
                installer.BeginOutputReadLine();
                installer.BeginErrorReadLine();
            }
            installer.WaitForExit();
            return installer.ExitCode;
        }
    }

    private sealed class SetupAction
    {
        internal readonly string Name;
        internal readonly string Button;
        internal readonly string[] Arguments;
        internal readonly bool ShowAddress;
        internal readonly bool RequireAddress;
        internal SetupAction(string name, string button, string[] arguments, bool showAddress = false,
            bool requireAddress = false)
        {
            Name = name;
            Button = button;
            Arguments = arguments;
            ShowAddress = showAddress;
            RequireAddress = requireAddress;
        }

        public override string ToString() { return Name; }
    }

    private sealed class SetupLog : IDisposable
    {
        private readonly object gate = new object();
        private const int OutputLimit = 1024 * 1024;
        private const int LineLimit = 4096;
        private readonly Queue<string> recent = new Queue<string>();
        private StreamWriter writer;
        private int remaining = OutputLimit;
        private bool savedTail;

        public string FilePath { get; private set; }
        public bool Unavailable { get; private set; }

        public SetupLog(string directory)
        {
            if (directory == null) { Unavailable = true; return; }
            try
            {
                for (var entry = new DirectoryInfo(directory); entry != null; entry = entry.Parent)
                {
                    if (entry.Exists && (entry.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Setup log directory contains a reparse point.");
                }
                Directory.CreateDirectory(directory);
                var name = "setup-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss'Z'", CultureInfo.InvariantCulture) +
                    "-" + Guid.NewGuid().ToString("N") + ".log";
                var path = Path.Combine(directory, name);
                writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
                FilePath = path;
                writer.AutoFlush = true;
            }
            catch (Exception error) { RecordLogError(error); }
        }

        private void RecordLogError(Exception error)
        {
            if (!(error is IOException || error is UnauthorizedAccessException || error is System.Security.SecurityException))
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            Unavailable = true;
        }

        public static string LimitLine(string message)
        {
            return message.Length <= LineLimit ? message : message.Substring(0, LineLimit) + " [line truncated]";
        }

        public void Write(string source, string message, bool summary = false)
        {
            lock (gate)
            {
                var line = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) + " [" + source + "] " + LimitLine(message);
                if (!summary)
                {
                    if (recent.Count == 8) recent.Dequeue();
                    recent.Enqueue(line);
                }
                if (writer == null || Unavailable || (!summary && remaining <= 0)) return;
                try
                {
                    if (summary && remaining <= 0 && !savedTail)
                    {
                        writer.WriteLine("[setup] Last installer messages:");
                        foreach (var previous in recent) writer.WriteLine(previous);
                        savedTail = true;
                    }
                    writer.WriteLine(line);
                    if (!summary)
                    {
                        remaining -= line.Length + Environment.NewLine.Length;
                        if (remaining <= 0) writer.WriteLine("[setup] Output limit reached. The last messages and final result follow.");
                    }
                }
                catch (Exception error) { RecordLogError(error); }
            }
        }

        public string RecentOutput()
        {
            lock (gate) return string.Join(Environment.NewLine, recent);
        }

        public void Dispose()
        {
            if (writer == null) return;
            try { writer.Dispose(); }
            catch (Exception error) { RecordLogError(error); }
            writer = null;
        }
    }

    // Keep these colors aligned with apps/desktop/windows/BridgeUi.cs. Setup
    // runs before the .NET Desktop Runtime required by Bridge is available.
    private sealed class SetupTheme
    {
        private readonly bool highContrast = SystemInformation.HighContrast;
        private readonly bool dark;

        internal SetupTheme()
        {
            try
            {
                dark = !highContrast && Equals(Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 1), 0);
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            catch (System.Security.SecurityException) { }
        }

        private Color Shade(int light, int darkColor, Color contrast)
        {
            return highContrast ? contrast : Color.FromArgb(unchecked((int)0xff000000) | (dark ? darkColor : light));
        }

        internal Color Background { get { return Shade(0xf3f6f7, 0x1c1f23, SystemColors.Control); } }
        internal Color Surface { get { return Shade(0xffffff, 0x292c30, SystemColors.Window); } }
        internal Color Ink { get { return Shade(0x18252c, 0xf4f6fa, SystemColors.WindowText); } }
        internal Color Muted { get { return Shade(0x566570, 0xb4c0ca, SystemColors.ControlText); } }
        internal Color Accent { get { return Shade(0x067668, 0x58d7bb, SystemColors.Highlight); } }
        internal Color OnAccent { get { return Shade(0xffffff, 0x0c2529, SystemColors.HighlightText); } }
        internal Color Edge { get { return Shade(0xdce3e6, 0x454c54, SystemColors.WindowText); } }
        internal Color Tint { get { return Shade(0xeaf5f3, 0x203c39, SystemColors.Window); } }
        internal Color Danger { get { return Shade(0xb43d3c, 0xffaaa9, SystemColors.WindowText); } }
        internal Color Success { get { return Shade(0x076c55, 0x67d9b2, SystemColors.WindowText); } }
    }

    private static void Round(Graphics graphics, Rectangle bounds, int diameter, Color fill, Color? stroke = null)
    {
        bounds.Width--;
        bounds.Height--;
        int d = Math.Min(diameter, Math.Min(bounds.Width, bounds.Height));
        if (d < 1) return;
        using (var shape = new GraphicsPath())
        using (var brush = new SolidBrush(fill))
        {
            shape.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            shape.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            shape.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            shape.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            shape.CloseFigure();
            var smoothing = graphics.SmoothingMode;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.FillPath(brush, shape);
            if (stroke.HasValue)
                using (var pen = new Pen(stroke.Value)) graphics.DrawPath(pen, shape);
            graphics.SmoothingMode = smoothing;
        }
    }

    private sealed class SetupCard : Panel
    {
        private readonly SetupTheme theme;

        internal SetupCard(SetupTheme theme)
        {
            this.theme = theme;
            DoubleBuffered = ResizeRedraw = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Round(e.Graphics, ClientRectangle, 22, theme.Surface, theme.Edge);
        }
    }

    private sealed class SetupButton : Button
    {
        private readonly SetupTheme theme;
        private readonly bool primary;

        internal SetupButton(SetupTheme theme, string text, bool primary = false)
        {
            this.theme = theme;
            this.primary = primary;
            Text = text;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(12, 4, 12, 4);
            MinimumSize = new Size(0, 34);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
            UseMnemonic = false;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            bool hover = Enabled && ClientRectangle.Contains(PointToClient(Cursor.Position));
            Color fill = primary && Enabled ? theme.Accent : hover ? theme.Tint : theme.Surface;
            Color ink = Enabled ? primary ? theme.OnAccent : theme.Ink : theme.Muted;
            Round(e.Graphics, ClientRectangle, 14, fill, Focused || hover ? theme.Accent : theme.Edge);
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform);
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -4, -4), ink, fill);
        }
    }

    private sealed class SetupProgress : Control
    {
        private readonly SetupTheme theme;
        private readonly System.Windows.Forms.Timer animation = new System.Windows.Forms.Timer { Interval = 35 };
        private int frame;

        internal SetupProgress(SetupTheme theme)
        {
            this.theme = theme;
            Visible = false;
            Height = 8;
            Dock = DockStyle.Top;
            TabStop = false;
            AccessibleRole = AccessibleRole.ProgressBar;
            AccessibleName = Program.Text("Setup progress", "Ход установки");
            DoubleBuffered = ResizeRedraw = true;
            animation.Tick += (_, __) => { frame = (frame + 1) % 80; Invalidate(); };
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            animation.Enabled = Visible;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Round(e.Graphics, ClientRectangle, Height, theme.Edge);
            int width = Math.Max(1, Width / 4);
            int left = (Width - width) * Math.Min(frame, 80 - frame) / 40;
            Round(e.Graphics, new Rectangle(left, 0, width, Height), Height, theme.Accent);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) animation.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class SetupWindow : Form
    {
        private const int VisibleOutputLimit = 128 * 1024;
        private readonly string staging;
        private readonly string logDirectory;
        private readonly SetupTheme theme = new SetupTheme();
        private readonly ComboBox choice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        private readonly Label heading = new Label { AutoSize = true, MaximumSize = new Size(444, 0) };
        private readonly Label addressLabel = new Label { AutoSize = true };
        private readonly TextBox address = new TextBox { Dock = DockStyle.Top };
        private readonly Label notice = new Label { AutoSize = true, MaximumSize = new Size(444, 0) };
        private readonly TextBox details = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Top, ScrollBars = ScrollBars.Vertical, Height = 160 };
        private readonly SetupProgress progress;
        private readonly Button apply;
        private readonly Button close;
        private readonly Button toggleDetails;
        private readonly Button openLog;
        private readonly TableLayoutPanel diagnostics;
        private bool detailsExpanded;
        private int? preferredDetailsHeight;
        private string logPath;
        private bool running;

        internal int ExitCode { get; private set; }

        internal SetupWindow(string staging, string[] args, string logDirectory)
        {
            this.staging = staging;
            this.logDirectory = logDirectory;
            ExitCode = 1223; // ERROR_CANCELLED when closed before applying Setup.
            SuspendLayout();
            Text = Title;
            Font = new Font("Segoe UI", 10);
            BackColor = theme.Background;
            ForeColor = theme.Ink;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            MinimumSize = SizeFromClientSize(new Size(520, 0));

            var layout = Column(3);
            layout.Padding = new Padding(18);
            var card = new SetupCard(theme) { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Top, Padding = new Padding(18), Margin = Padding.Empty };
            var content = Column(6);
            content.BackColor = theme.Surface;
            heading.Font = new Font("Segoe UI Semibold", 16);
            heading.Margin = new Padding(0, 0, 0, 8);
            notice.ForeColor = theme.Muted;
            notice.Margin = new Padding(0, 2, 0, 4);
            choice.FlatStyle = FlatStyle.Flat;
            choice.BackColor = address.BackColor = theme.Background;
            choice.ForeColor = address.ForeColor = theme.Ink;
            choice.AccessibleName = Program.Text("Setup operation", "Действие установщика");
            address.AccessibleName = Program.Text("Phone HTTPS address", "HTTPS-адрес для телефона");
            progress = new SetupProgress(theme) { Margin = new Padding(0, 12, 0, 0) };
            content.Controls.Add(heading, 0, 0);
            content.Controls.Add(choice, 0, 1);
            content.Controls.Add(addressLabel, 0, 2);
            content.Controls.Add(address, 0, 3);
            content.Controls.Add(notice, 0, 4);
            content.Controls.Add(progress, 0, 5);
            card.Controls.Add(content);
            layout.Controls.Add(card, 0, 0);

            apply = new SetupButton(theme, "", primary: true);
            close = new SetupButton(theme, Program.Text("Cancel", "Отмена"));
            toggleDetails = new SetupButton(theme, "") { Visible = false, Margin = Padding.Empty, Anchor = AnchorStyles.Left };
            openLog = new SetupButton(theme, Program.Text("Open log file", "Открыть файл журнала")) { Anchor = AnchorStyles.Left };
            var footer = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 2,
                Margin = new Padding(0, 12, 0, 0) };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.RightToLeft,
                Margin = Padding.Empty, Anchor = AnchorStyles.Right };
            close.Margin = Padding.Empty;
            apply.Margin = new Padding(0, 0, 8, 0);
            buttons.Controls.AddRange(new Control[] { close, apply });
            footer.Controls.Add(toggleDetails, 0, 0);
            footer.Controls.Add(buttons, 1, 0);
            layout.Controls.Add(footer, 0, 1);

            diagnostics = Column(2);
            diagnostics.Margin = new Padding(0, 12, 0, 0);
            details.Margin = Padding.Empty;
            details.BackColor = theme.Surface;
            details.ForeColor = theme.Ink;
            details.BorderStyle = BorderStyle.FixedSingle;
            details.AccessibleName = Program.Text("Setup log", "Журнал установки");
            openLog.Margin = new Padding(0, 8, 0, 0);
            diagnostics.Controls.Add(details, 0, 0);
            diagnostics.Controls.Add(openLog, 0, 1);
            SetDetailsExpanded(false);
            layout.Controls.Add(diagnostics, 0, 2);
            Controls.Add(layout);

            var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexMobile", "Windows");
            var codexHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            choice.Items.AddRange(Choices(staging, args, installed, codexHome));
            choice.SelectedIndexChanged += (_, __) => ShowChoice();
            choice.SelectedIndex = 0;
            choice.Visible = choice.Items.Count > 1;
            AcceptButton = apply;
            CancelButton = close;
            close.Click += (_, __) => Close();
            openLog.Click += (_, __) => OpenLog();
            toggleDetails.Click += (_, __) => SetDetailsExpanded(!detailsExpanded);
            apply.Click += Apply;
            address.TextChanged += (_, __) => ShowChoice();
            FormClosing += (_, closing) => { if (running) closing.Cancel = true; };
            ResumeLayout(true);
        }

        private static TableLayoutPanel Column(int rows)
        {
            var layout = new TableLayoutPanel { ColumnCount = 1, RowCount = rows, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = Padding.Empty };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int row = 0; row < rows; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            return layout;
        }

        private void SetDetailsExpanded(bool expanded)
        {
            var workArea = expanded && TopLevel ? Screen.FromControl(this).WorkingArea : Rectangle.Empty;
            detailsExpanded = expanded;
            toggleDetails.Text = expanded
                ? Program.Text("Hide log", "Свернуть журнал")
                : Program.Text("Show log", "Показать журнал");
            openLog.Visible = expanded && logPath != null;
            diagnostics.Visible = expanded;
            if (!workArea.IsEmpty) FitDetailsOnScreen(workArea);
            if (!expanded && preferredDetailsHeight.HasValue)
            {
                details.Height = preferredDetailsHeight.Value;
                preferredDetailsHeight = null;
            }
        }

        private void FitDetailsOnScreen(Rectangle workArea)
        {
            if (Height > workArea.Height)
            {
                if (!preferredDetailsHeight.HasValue) preferredDetailsHeight = details.Height;
                details.Height = Math.Max(3 * details.Font.Height, details.Height - (Height - workArea.Height));
            }
            Location = new Point(
                Math.Max(workArea.Left, Math.Min(Left, workArea.Right - Width)),
                Math.Max(workArea.Top, Math.Min(Top, workArea.Bottom - Height)));
        }

        private static SetupAction[] Choices(string staging, string[] args, string installed, string codexHome)
        {
            var update = Program.Text("Update", "Обновить");
            if (HasFlag(args, "-Update"))
                return new[] { new SetupAction(Program.Text("Update Bridge", "Обновить Bridge"), update, args) };

            var hasBridge = Directory.Exists(installed);
            if (HasFlag(args, "-UpdateAppServer"))
                return hasBridge
                    ? new[] { new SetupAction(Program.Text("Check App Server", "Проверить App Server"), Program.Text("Check", "Проверить"), args) }
                    : new[] { new SetupAction(Program.Text("Install Bridge and App Server", "Установить Bridge и App Server"), Program.Text("Install", "Установить"), args) };

            var hasPin = File.Exists(Path.Combine(staging, "app", "app-server-compatibility.json"));
            if (!hasBridge)
            {
                bool installNative = hasPin && !File.Exists(Path.Combine(codexHome, "packages", "app-server-daemon", "current", "bin", "codex.exe"));
                return new[] { new SetupAction(
                    installNative ? Program.Text("Install Bridge and App Server", "Установить Bridge и App Server") :
                        Program.Text("Install Bridge", "Установить Bridge"),
                    Program.Text("Install", "Установить"),
                    installNative ? new[] { "-UpdateAppServer" } : new string[0], showAddress: true) };
            }

            var actions = new System.Collections.Generic.List<SetupAction>();
            actions.Add(new SetupAction(Program.Text("Update Bridge", "Обновить Bridge"), update, new[] { "-Update" }));
            actions.Add(new SetupAction(Program.Text("Repair shortcuts and startup", "Восстановить ярлыки и автозапуск"),
                Program.Text("Repair", "Восстановить"), new string[0]));
            actions.Add(new SetupAction(Program.Text("Change phone HTTPS address", "Изменить HTTPS-адрес для телефона"),
                Program.Text("Save", "Сохранить"), new string[0], showAddress: true, requireAddress: true));
            return actions.ToArray();
        }

        private void ShowChoice()
        {
            var selected = (SetupAction)choice.SelectedItem;
            heading.Text = selected.Name;
            addressLabel.Visible = address.Visible = selected.ShowAddress;
            addressLabel.Text = selected.RequireAddress
                ? Program.Text("Phone HTTPS address", "HTTPS-адрес для телефона")
                : Program.Text("Phone HTTPS address (optional)", "HTTPS-адрес для телефона (необязательно)");
            string confirmation = "";
            if (HasFlag(selected.Arguments, "-Update"))
                confirmation = Program.Text(
                    "Setup restarts Bridge.\nChatGPT Desktop closes only if Setup replaces the shared launcher.",
                    "Установщик перезапустит Bridge.\nChatGPT Desktop закроется только при замене общего лаунчера.");
            else if (selected.ShowAddress && HasFlag(selected.Arguments, "-UpdateAppServer"))
                confirmation = Program.Text(
                    "Finish current work in Codex Desktop before the first App Server installation.",
                    "Завершите текущую работу в Codex Desktop перед первой установкой App Server.");
            notice.Text = confirmation;
            notice.Visible = confirmation.Length != 0;
            apply.Text = selected.Button;
            apply.Enabled = !selected.RequireAddress || !string.IsNullOrWhiteSpace(address.Text);
        }

        private void OpenLog()
        {
            try
            {
                var editor = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                using (Process.Start(new ProcessStartInfo(editor, QuoteArgument(logPath)) { UseShellExecute = false })) { }
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                MessageBox.Show(this, error.Message + Environment.NewLine + logPath, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private async void Apply(object sender, EventArgs args)
        {
            var selected = (SetupAction)choice.SelectedItem;
            var arguments = new System.Collections.Generic.List<string>(selected.Arguments) { "-NonInteractive" };
            if (selected.ShowAddress && !string.IsNullOrWhiteSpace(address.Text))
            {
                arguments.Add("-Origin");
                arguments.Add(address.Text.Trim());
            }

            running = true;
            apply.Enabled = close.Enabled = false;
            choice.Visible = addressLabel.Visible = address.Visible = apply.Visible = close.Visible = false;
            bool updatingBridge = HasFlag(selected.Arguments, "-Update");
            if (updatingBridge) heading.Text = Program.Text("Bridge update", "Обновление Bridge");
            progress.Visible = toggleDetails.Visible = true;
            notice.Visible = true;
            notice.Text = updatingBridge
                ? Program.Text("Installing the update…", "Устанавливаем обновление…")
                : Program.Text("Running Setup…", "Установка выполняется…");

            var log = new SetupLog(logDirectory);
            using (log)
            {
                var assembly = typeof(Program).Assembly;
                var version = (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(assembly, typeof(AssemblyInformationalVersionAttribute));
                log.Write("setup", "Setup version " + (version == null ? assembly.GetName().Version.ToString() : version.InformationalVersion));
                log.Write("setup", "Operation: " + selected.Name);
                long visibleCharacters = 0;
                try
                {
                    ExitCode = await Task.Run(() => RunInstaller(staging, arguments.ToArray(), (stream, output) =>
                    {
                        var line = SetupLog.LimitLine(output) + Environment.NewLine;
                        log.Write(stream, output);
                        var total = Interlocked.Add(ref visibleCharacters, line.Length);
                        if (total <= VisibleOutputLimit)
                            BeginInvoke(new Action(() => details.AppendText(line)));
                        else if (total - line.Length <= VisibleOutputLimit)
                            BeginInvoke(new Action(() => details.AppendText(Program.Text(
                                "The installer output was shortened in this window.", "Вывод установщика в этом окне сокращён.") + Environment.NewLine)));
                    }));
                }
                catch (Exception error)
                {
                    ExitCode = 1;
                    var reason = error.GetType().Name + ": " + error.Message;
                    log.Write("setup", reason, summary: true);
                    details.AppendText(reason + Environment.NewLine);
                }
                log.Write("setup", "Exit code: " + ExitCode.ToString(CultureInfo.InvariantCulture), summary: true);
                if (ExitCode != 0 && visibleCharacters > VisibleOutputLimit)
                    details.AppendText(log.RecentOutput() + Environment.NewLine);
                details.AppendText(Program.Text("Exit code: ", "Код завершения: ") + ExitCode + Environment.NewLine);
            }
            logPath = log.FilePath;
            if (logPath != null)
                details.AppendText(Program.Text("Log: ", "Журнал: ") + logPath + Environment.NewLine);
            if (log.Unavailable)
                details.AppendText(Program.Text("Setup could not save the full log.", "Установщику не удалось сохранить журнал целиком.") + Environment.NewLine);

            var workArea = detailsExpanded && TopLevel ? Screen.FromControl(this).WorkingArea : Rectangle.Empty;
            progress.Visible = false;
            openLog.Visible = detailsExpanded && logPath != null;
            close.Text = Program.Text("Close", "Закрыть");
            close.Visible = close.Enabled = true;
            AcceptButton = close;
            notice.ForeColor = ExitCode == 0 ? theme.Success : theme.Danger;
            notice.Text = ExitCode == 0
                ? Program.Text("Setup completed.", "Готово.")
                : Program.Text("Setup stopped. Open the log for details.", "Установка остановлена. Подробности в журнале.");
            if (!workArea.IsEmpty) FitDetailsOnScreen(workArea);
            running = false;
        }
    }

    // Windows argv parsing consumes backslashes before quotes. Preserve them and
    // the argument boundary, including in a path ending in a backslash.
    private static string QuoteArgument(string argument)
    {
        var value = new StringBuilder().Append('"');
        int slashes = 0;
        foreach (char character in argument)
        {
            if (character == '\\') { slashes++; continue; }
            value.Append('\\', character == '"' ? slashes * 2 + 1 : slashes).Append(character);
            slashes = 0;
        }
        return value.Append('\\', slashes * 2).Append('"').ToString();
    }

    private static void CleanStaging(string staging)
    {
        try { Directory.Delete(staging, true); }
        catch (IOException) { Console.Error.WriteLine("Setup could not remove temporary files at " + staging + "."); }
        catch (UnauthorizedAccessException) { Console.Error.WriteLine("Setup could not remove temporary files at " + staging + "."); }
    }
}
