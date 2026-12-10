using CodexMobile.Host;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodexMobile.Bridge;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        var background = args.Contains("--background", StringComparer.Ordinal);
        var settingsIndex = Array.IndexOf(args, "--settings");
        if (settingsIndex < 0 || settingsIndex + 1 >= args.Length)
        { if (!background) MessageBox.Show("Use the prepared Codex Mobile Bridge preview launcher.", "Codex Mobile Bridge", MessageBoxButtons.OK, MessageBoxIcon.Information); Environment.ExitCode = 2; return; }
        HostSettings? settings = null;
        try
        {
            settings = HostSettings.Load(args[settingsIndex + 1]);
            if (args.Contains("--open", StringComparer.Ordinal))
            {
                if (!CodexLauncher.IsInstalledBridge(settings, args[settingsIndex + 1]))
                    throw new InvalidOperationException("The Bridge shortcut requires the installed profile.");
                WindowsBridgeLauncher.OpenAsync(args[settingsIndex + 1], settings).GetAwaiter().GetResult();
                return;
            }
            if (args.Contains("--add-phone", StringComparer.Ordinal))
            {
                using var pairing = new AddPhoneDialog(settings, args[settingsIndex + 1]);
                pairing.ShowDialog();
                return;
            }
            if (args.Contains("--supervise", StringComparer.Ordinal))
            {
                RecordLifecycle(settings, "supervisor_started");
                Environment.ExitCode = WindowsBridgeSupervisor.RunAsync(args[settingsIndex + 1], settings).GetAwaiter().GetResult();
                RecordLifecycle(settings, "supervisor_stopped");
                return;
            }
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(settings.StateDirectory).ToUpperInvariant())));
            using var instance = new Mutex(true, "Global\\CodexMobileBridge-" + key, out var created);
            if (!created) { if (!background) MessageBox.Show(UiText.Text("This bridge is already running in the notification area.", "Это подключение уже работает в трее."), "Codex Mobile Bridge"); Environment.ExitCode = 2; return; }
            RecordLifecycle(settings, "started");
            using var probe = new LocalBridgeProbe();
            var supervisor = new BackendSupervisor(settings, new ServerBackendFactory(), probe);
            try
            {
                var launcher = new CodexLauncher();
                using var iconStream = typeof(Program).Assembly.GetManifestResourceStream("CodexMobile.Bridge.Icon")!;
                using var icon = new Icon(iconStream);
                using var context = new TrayContext(settings, args[settingsIndex + 1], supervisor, launcher, new LoginStartup(args[settingsIndex + 1], settings), icon, !background && args.Contains("--show"));
                var control = new BridgeControlServer(settings, supervisor, launcher, context.RequestQuit, context.ShowAsync);
                try { control.Ready.GetAwaiter().GetResult(); if (!args.Contains("--controlled", StringComparer.Ordinal)) _ = supervisor.StartAsync(); Application.Run(context); }
                finally { control.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            }
            finally { supervisor.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
            RecordLifecycle(settings, "stopped");
        }
        catch (Exception error)
        {
            Environment.ExitCode = 3;
            if (settings is not null) RecordLifecycle(settings, "failed", error.GetType().Name);
            if (!background) MessageBox.Show(UiText.Text("The bridge could not start. Check its private configuration and log folder. The other server was not changed.", "Не удалось запустить подключение. Проверьте настройки и журнал. Другой сервер не изменён."), "Codex Mobile Bridge", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static void RecordLifecycle(HostSettings settings, string phase, string? error = null)
    {
        try
        {
            settings.Validate();
            Directory.CreateDirectory(settings.LogDirectory);
            var file = Path.Combine(settings.LogDirectory, "host.jsonl");
            if (File.Exists(file) && new FileInfo(file).Length > 1024 * 1024)
            {
                if (File.Exists(file + ".1")) File.Move(file + ".1", file + ".2", true);
                File.Move(file, file + ".1", true);
            }
            File.AppendAllText(file, JsonSerializer.Serialize(new { at = DateTimeOffset.UtcNow, pid = Environment.ProcessId,
                phase, error, exitCode = Environment.ExitCode }) + Environment.NewLine);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidOperationException) { }
    }
}
