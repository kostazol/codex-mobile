using System.Diagnostics;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--fixture", var folder, var mode])
            {
                using var window = new HiddenWindow(folder, mode == "veto");
                Application.Run();
                return 0;
            }

            Check(args.Length == 0, "Unexpected fixture command.");
            using var target = Fixture.Start(veto: false);
            using var neighbor = Fixture.Start(veto: true);
            Reject(() => DesktopRestartManager.Shutdown(target.Id, target.Started.AddSeconds(-1), target.Session));
            Reject(() => DesktopRestartManager.Shutdown(target.Id, target.Started, target.Session + 1));
            Check(target.Alive && !target.Queried && neighbor.Alive && !neighbor.Queried, "Unverified identity reached a fixture window.");

            DesktopRestartManager.Shutdown(target.Id, target.Started, target.Session);
            Check(target.ExitedGracefully, "The exact hidden owner did not confirm a graceful exit.");
            Check(neighbor.Alive && !neighbor.Queried, "Restart Manager reached an unrelated process of the same executable.");

            Reject(() => DesktopRestartManager.Shutdown(neighbor.Id, neighbor.Started, neighbor.Session));
            Check(neighbor.Alive && neighbor.Queried, "A fixture that vetoed graceful shutdown did not stay alive.");
            Console.WriteLine("Exact hidden owner shutdown, identity refusals, isolation and veto passed.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { return; }
        throw new InvalidOperationException("Unsafe shutdown was accepted.");
    }

    private static void Check(bool value, string error)
    {
        if (!value) throw new InvalidOperationException(error);
    }

    private sealed class Fixture(Process process, DirectoryInfo directory) : IDisposable
    {
        internal int Id => process.Id;
        internal DateTime Started => process.StartTime.ToUniversalTime();
        internal int Session => process.SessionId;
        internal bool Alive => !process.HasExited;
        internal bool Queried => File.Exists(Path.Combine(directory.FullName, "query"));
        internal bool ExitedGracefully => process.WaitForExit(7000) && process.ExitCode == 0 && Queried &&
            File.Exists(Path.Combine(directory.FullName, "graceful"));

        internal static Fixture Start(bool veto)
        {
            var directory = Directory.CreateTempSubdirectory("codex-launcher-switch-");
            try
            {
                var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
                foreach (var argument in new[] { "--fixture", directory.FullName, veto ? "veto" : "accept" })
                    start.ArgumentList.Add(argument);
                var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot launch the isolated fixture.");
                var fixture = new Fixture(process, directory);
                try
                {
                    var ready = Path.Combine(directory.FullName, "ready");
                    var timeout = Stopwatch.StartNew();
                    while (fixture.Alive && !File.Exists(ready) && timeout.Elapsed < TimeSpan.FromSeconds(8)) Thread.Sleep(40);
                    Check(fixture.Alive && File.Exists(ready) && process.MainWindowHandle == IntPtr.Zero,
                        "The isolated fixture did not establish a hidden process.");
                    return fixture;
                }
                catch { fixture.Dispose(); throw; }
            }
            catch
            {
                if (directory.Exists && !directory.EnumerateFileSystemInfos().Any()) directory.Delete();
                throw;
            }
        }

        public void Dispose()
        {
            using (process)
            {
                if (!process.HasExited) File.WriteAllText(Path.Combine(directory.FullName, "cleanup"), "exit fixture");
                Check(process.WaitForExit(7000), "The privately signaled test fixture did not exit.");
                foreach (var filename in new[] { "ready", "query", "graceful", "cleanup" })
                    File.Delete(Path.Combine(directory.FullName, filename));
                directory.Delete();
            }
        }
    }

    private sealed class HiddenWindow : NativeWindow, IDisposable
    {
        private readonly string folder;
        private readonly bool veto;
        private readonly System.Windows.Forms.Timer cleanup = new() { Interval = 100 };
        private readonly Stopwatch lifetime = Stopwatch.StartNew();

        internal HiddenWindow(string folder, bool veto)
        {
            this.folder = folder;
            this.veto = veto;
            CreateHandle(new CreateParams { Caption = "Codex Mobile hidden launcher test" });
            cleanup.Tick += (_, _) =>
            {
                if (File.Exists(Path.Combine(folder, "cleanup")) || lifetime.Elapsed > TimeSpan.FromMinutes(2)) Application.ExitThread();
            };
            cleanup.Start();
            File.WriteAllText(Path.Combine(folder, "ready"), "hidden");
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0011 && (message.LParam.ToInt64() & 1) != 0) // WM_QUERYENDSESSION / ENDSESSION_CLOSEAPP
            {
                File.WriteAllText(Path.Combine(folder, "query"), veto ? "veto" : "accept");
                message.Result = veto ? IntPtr.Zero : new IntPtr(1);
                return;
            }
            if (!veto && message.Msg == 0x0016 && message.WParam != IntPtr.Zero && (message.LParam.ToInt64() & 1) != 0) // WM_ENDSESSION
            {
                File.WriteAllText(Path.Combine(folder, "graceful"), "end session");
                Application.ExitThread();
            }
            base.WndProc(ref message);
        }

        public void Dispose()
        {
            cleanup.Dispose();
            DestroyHandle();
        }
    }
}
