using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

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
        using (var window = new SetupWindow(staging, args, logs))
        {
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

    private sealed class SetupWindow : Form
    {
        private const int VisibleOutputLimit = 128 * 1024;
        private readonly string staging;
        private readonly string logDirectory;
        private readonly ComboBox choice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly Label addressLabel = new Label { Text = Program.Text("Phone HTTPS address", "HTTPS-адрес для телефона"), AutoSize = true };
        private readonly TextBox address = new TextBox { Dock = DockStyle.Top };
        private readonly Label notice = new Label { AutoSize = true, MaximumSize = new Size(490, 0), Margin = new Padding(3, 10, 3, 10) };
        private readonly TextBox details = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
        private readonly ProgressBar progress = new ProgressBar { Style = ProgressBarStyle.Marquee, Dock = DockStyle.Top };
        private readonly Button apply = new Button { AutoSize = true };
        private readonly Button close = new Button { Text = Program.Text("Cancel", "Отмена"), AutoSize = true };
        private readonly Button openLog = new Button { Text = Program.Text("Open log", "Открыть журнал"), AutoSize = true, Visible = false };
        private string logPath;
        private bool running;

        internal int ExitCode { get; private set; }

        internal SetupWindow(string staging, string[] args, string logDirectory)
        {
            this.staging = staging;
            this.logDirectory = logDirectory;
            ExitCode = 1223; // ERROR_CANCELLED when closed before applying Setup.
            Text = Title;
            Font = new Font("Segoe UI", 10);
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(525, 245);
            MinimumSize = new Size(465, 275);

            var layout = new TableLayoutPanel { ColumnCount = 1, RowCount = 7, Dock = DockStyle.Fill, Padding = new Padding(14) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int row = 0; row < 5; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(choice, 0, 0);
            layout.Controls.Add(addressLabel, 0, 1);
            layout.Controls.Add(address, 0, 2);
            layout.Controls.Add(notice, 0, 3);
            layout.Controls.Add(progress, 0, 4);
            layout.Controls.Add(details, 0, 5);
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            buttons.Controls.Add(close);
            buttons.Controls.Add(openLog);
            buttons.Controls.Add(apply);
            layout.Controls.Add(buttons, 0, 6);
            layout.SizeChanged += (_, __) =>
                notice.MaximumSize = new Size(Math.Max(1, layout.ClientSize.Width - layout.Padding.Horizontal - notice.Margin.Horizontal), 0);
            Controls.Add(layout);

            choice.Items.AddRange(Choices(staging, args));
            choice.SelectedIndexChanged += (_, __) => ShowChoice();
            choice.SelectedIndex = 0;
            choice.Visible = choice.Items.Count > 1;
            progress.Visible = details.Visible = false;
            AcceptButton = apply;
            CancelButton = close;
            close.Click += (_, __) => Close();
            openLog.Click += (_, __) => OpenLog();
            apply.Click += Apply;
            address.TextChanged += (_, __) => ShowChoice();
            FormClosing += (_, closing) => { if (running) closing.Cancel = true; };
        }

        private static SetupAction[] Choices(string staging, string[] args)
        {
            var bridge = HasFlag(args, "-Update");
            var native = HasFlag(args, "-UpdateAppServer");
            var update = Program.Text("Update", "Обновить");
            if (bridge || native)
            {
                string name = bridge && native ? Program.Text("Update Bridge and App Server", "Обновить Bridge и App Server") :
                    bridge ? Program.Text("Update Bridge", "Обновить Bridge") : Program.Text("Update App Server", "Обновить App Server");
                return new[] { new SetupAction(name, update, args) };
            }

            var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexMobile", "Windows");
            var codexHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            var hasPin = File.Exists(Path.Combine(staging, "app", "app-server-compatibility.json"));
            if (!Directory.Exists(installed))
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
            if (hasPin)
            {
                actions.Add(new SetupAction(Program.Text("Update Bridge and App Server", "Обновить Bridge и App Server"),
                    update, new[] { "-Update", "-UpdateAppServer" }));
                actions.Add(new SetupAction(Program.Text("Update App Server", "Обновить App Server"),
                    update, new[] { "-UpdateAppServer" }));
            }
            actions.Add(new SetupAction(Program.Text("Repair shortcuts and startup", "Восстановить ярлыки и автозапуск"),
                Program.Text("Repair", "Восстановить"), new string[0]));
            actions.Add(new SetupAction(Program.Text("Change phone HTTPS address", "Изменить HTTPS-адрес для телефона"),
                Program.Text("Save", "Сохранить"), new string[0], showAddress: true, requireAddress: true));
            return actions.ToArray();
        }

        private void ShowChoice()
        {
            var selected = (SetupAction)choice.SelectedItem;
            addressLabel.Visible = address.Visible = selected.ShowAddress;
            addressLabel.Text = selected.RequireAddress
                ? Program.Text("Phone HTTPS address", "HTTPS-адрес для телефона")
                : Program.Text("Phone HTTPS address (optional)", "HTTPS-адрес для телефона (необязательно)");
            string confirmation = "";
            if (HasFlag(selected.Arguments, "-UpdateAppServer"))
                confirmation = Program.Text(
                    "Finish current work in Codex Desktop. Setup will gracefully close Desktop, Bridge and App Server when needed for this operation.",
                    "Завершите текущую работу в Codex Desktop. Установщик штатно закроет Desktop, Bridge и App Server, если этого требует операция.");
            else if (HasFlag(selected.Arguments, "-Update"))
                confirmation = Program.Text(
                    "Finish current work in Codex Desktop. Setup will stop Bridge and gracefully close Desktop if the shared launcher needs to exit.",
                    "Завершите текущую работу в Codex Desktop. Установщик остановит Bridge и штатно закроет Desktop, если требуется освободить общий лаунчер.");
            notice.Text = choice.Items.Count == 1
                ? (confirmation.Length == 0 ? selected.Name : selected.Name + "\n\n" + confirmation)
                : confirmation;
            notice.Visible = notice.Text.Length != 0;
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
            choice.Enabled = address.Enabled = apply.Enabled = close.Enabled = false;
            addressLabel.Visible = address.Visible = false;
            ClientSize = new Size(ClientSize.Width, Math.Max(ClientSize.Height, 370));
            progress.Visible = details.Visible = true;
            notice.Visible = true;
            notice.Text = Program.Text("Running Setup…", "Установка выполняется…");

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

            running = false;
            progress.Visible = apply.Visible = false;
            openLog.Visible = logPath != null;
            close.Text = Program.Text("Close", "Закрыть");
            close.Enabled = true;
            AcceptButton = close;
            notice.Text = ExitCode == 0
                ? Program.Text("Setup completed.", "Готово.")
                : Program.Text("Setup stopped. See the reason below.", "Установка остановлена. Причина указана ниже.");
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
