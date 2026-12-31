using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json;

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

            var selectionOnly = args is ["--app-server-selection"];
            Check(args.Length == 0 || selectionOnly, "Unexpected fixture command.");
            CheckManagedAppServerSelection();
            CheckStoppedAppServer();
            CheckOwnedRestart();
            CheckRestartEndpointAsync().GetAwaiter().GetResult();
            if (selectionOnly)
            {
                Console.WriteLine("Managed App Server selection, warning and strict checks passed.");
                return 0;
            }
            RetainedWorkChecks.RunAsync().GetAwaiter().GetResult();
            CheckUpdateDesktopOwners();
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

    private static void CheckUpdateDesktopOwners()
    {
        var started = DateTime.UtcNow;
        var ordinary = new DesktopOwner(11, started, 3, 10);
        var shared = new DesktopOwner(21, started, 3, 20);
        var renderer = new DesktopOwner(22, started.AddSeconds(1), 3, shared.Id);
        var processes = new[] { ordinary, shared, renderer }.ToDictionary(process => process.Id);

        var bridge = DesktopRestartManager.FindOwnerCandidates(processes, owner => owner == shared);
        Check(bridge.SequenceEqual([shared]), "A separate ordinary Desktop prevented selecting the shared Desktop.");

        var withoutSharedOwner = DesktopRestartManager.FindOwnerCandidates(processes, owner => owner == renderer);
        Check(withoutSharedOwner.Length == 0, "A child process was treated as a shared Desktop root.");

        var ambiguousShared = DesktopRestartManager.FindOwnerCandidates(processes, owner => owner == shared || owner == ordinary);
        Check(ambiguousShared.Length == 2, "Multiple eligible Desktop roots were treated as a unique owner.");

        var appServer = DesktopRestartManager.FindOwnerCandidates(processes);
        Check(appServer.Length == 2, "A host-wide check lost the evidence of multiple Desktop roots.");
    }

    private static void CheckOwnedRestart()
    {
        var target = new DesktopOwner(11, DateTime.UtcNow, 3, 10);
        var closed = 0;
        var checkedExit = 0;
        var exitedIndependently = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingConsent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = SharedRestartRequest.RunAsync(() => target, () => pendingConsent.Task, exitedIndependently.Task,
            () => throw new InvalidOperationException("Natural exit reached preflight."), _ => closed++, () => Task.CompletedTask);
        exitedIndependently.SetResult();
        Check(!pending.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult(), "Open confirmation held the launcher after exit.");
        pendingConsent.SetResult(true);
        bool Run(bool confirmed = true, bool idle = true, DesktopOwner? changed = null, bool exited = true)
        {
            var observed = 0;
            return SharedRestartRequest.RunAsync(
                () => ++observed == 1 ? target : changed ?? target,
                () => Task.FromResult(confirmed), new TaskCompletionSource().Task,
                () => idle ? Task.CompletedTask : throw new InvalidOperationException("Busy or unknown."),
                actual =>
                {
                    Check(actual == target && observed == 2, "Unverified Desktop was asked to close.");
                    closed++;
                },
                () =>
                {
                    checkedExit++;
                    if (!exited) throw new InvalidOperationException("Desktop vetoed shutdown.");
                    return Task.CompletedTask;
                }).GetAwaiter().GetResult();
        }

        Check(!Run(confirmed: false), "Declining a restart still requested a launch.");
        Reject(() => Run(idle: false));
        Reject(() => Run(changed: target with { StartedAtUtc = target.StartedAtUtc.AddTicks(1) }));
        Reject(() => Run(changed: target with { Id = 12 }));
        Reject(() => Run(changed: target with { SessionId = 4 }));
        Check(closed == 0 && checkedExit == 0, "A refused restart reached shutdown.");
        Reject(() => Run(exited: false));
        Check(closed == 1 && checkedExit == 1, "A shutdown veto caused a retry.");
        Check(Run() && closed == 2 && checkedExit == 2, "A confirmed idle restart did not verify exit exactly once.");
    }

    private static async Task CheckRestartEndpointAsync()
    {
        var started = DateTime.UtcNow;
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var name = FormattableString.Invariant($"CodexMobile.SharedRestart.{Environment.ProcessId}.{started.Ticks}");
        async Task<bool> SendAsync(bool trusted, byte command)
        {
            var accepted = SharedRestartRequest.WaitAsync(Environment.ProcessId, started, exited.Task,
                pid => trusted && pid == Environment.ProcessId);
            await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(timeout.Token);
            if (trusted) await pipe.WriteAsync(new byte[] { command }, timeout.Token);
            if (trusted && command == 1)
            {
                var response = new byte[1];
                await pipe.ReadExactlyAsync(response, timeout.Token);
                Check(response[0] == 1, "The caller did not receive confirmation admission.");
            }
            return await accepted.WaitAsync(timeout.Token);
        }

        Check(!await SendAsync(false, 1), "A caller outside the installed Bridge was accepted.");
        Check(!await SendAsync(true, 2), "An unsupported restart command was accepted.");
        Check(await SendAsync(true, 1), "The verified restart request was refused.");
        var listening = SharedRestartRequest.WaitAsync(Environment.ProcessId, started, exited.Task, _ => true);
        exited.SetResult();
        Check(!await listening.WaitAsync(timeout.Token), "A natural Desktop exit requested restart or stranded the launcher.");
    }

    private static void CheckStoppedAppServer()
    {
        var fixture = Directory.CreateTempSubdirectory("ca-");
        var record = Path.Combine(fixture.FullName, "pid");
        var socket = Path.Combine(fixture.FullName, "sock");
        bool IsStopped() => ManagedAppServerOwner.IsStoppedAsync(record, socket).GetAwaiter().GetResult();
        try
        {
            Check(IsStopped(), "A stopped App Server with no owner records was refused.");
            using var self = Process.GetCurrentProcess();
            var created = self.StartTime.ToFileTimeUtc();
            File.WriteAllText(record, JsonSerializer.Serialize(new { pid = self.Id, processStartTime = created.ToString() }));
            Check(!IsStopped(), "A live process matched by PID and creation time was treated as stopped.");
            File.WriteAllText(record, JsonSerializer.Serialize(new { pid = self.Id, processStartTime = (created - 1).ToString() }));
            Check(IsStopped(), "A stale record for a reused PID prevented update.");

            using (var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            {
                listener.Bind(new UnixDomainSocketEndPoint(socket));
                listener.Listen(2);
                Check(!IsStopped(), "A live socket with stale PID evidence was treated as stopped.");
                File.Delete(record);
                Check(!IsStopped(), "A live socket without a PID record was treated as stopped.");
            }
            Check(IsStopped(), "A closed socket prevented update.");

            File.WriteAllText(record, "not a process record");
            try { _ = IsStopped(); }
            catch (JsonException) { return; }
            throw new InvalidOperationException("A malformed PID record was treated as stopped.");
        }
        finally
        {
            File.Delete(record);
            File.Delete(socket);
            fixture.Delete();
        }
    }

    private static void CheckManagedAppServerSelection()
    {
        var fixture = Directory.CreateTempSubdirectory("codex-launcher-native-");
        var root = Path.Combine(fixture.FullName, "packages", "app-server-daemon");
        var current = Path.Combine(root, "current");
        var release = Directory.CreateDirectory(Path.Combine(root, "releases", "0.176.0-x86_64-pc-windows-msvc"));
        var next = Directory.CreateDirectory(Path.Combine(root, "releases", "0.177.0-x86_64-pc-windows-msvc"));
        var foreign = Directory.CreateDirectory(Path.Combine(fixture.FullName, "0.178.0-x86_64-pc-windows-msvc"));
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(release.FullName, "bin")).FullName, "codex.exe");
        var nextFile = Path.Combine(Directory.CreateDirectory(Path.Combine(next.FullName, "bin")).FullName, "codex.exe");
        var tested = new Version(0, 175, 0);
        var laterTested = new Version(0, 177, 0);
        var testedDigest = new string('a', 64);
        try
        {
            File.WriteAllText(file, "fixture executable bytes");
            CreateJunction(current, release.FullName);
            var actual = ManagedAppServerPackage.Read(fixture.FullName);
            Check(actual.Executable == file && actual.Version == new Version(0, 176, 0),
                "The launcher did not resolve the concrete managed release.");
            Check(actual.IsUntested(tested, testedDigest, requireTestedPackage: false),
                "A newer managed App Server did not produce a warning-only result.");
            // Bridge follows the owner's managed selection regardless of which version is newer.
            Check(actual.IsUntested(laterTested, testedDigest, requireTestedPackage: false),
                "An earlier managed App Server did not produce a warning-only result.");
            Check(!actual.IsUntested(actual.Version, actual.Sha256, requireTestedPackage: true),
                "An exact tested App Server was treated as untested.");
            Check(!actual.IsUntested(testedVersion: null, actual.Sha256, requireTestedPackage: false),
                "A legacy exact digest was rejected.");
            RefusePackage(() => actual.IsUntested(tested, testedDigest, requireTestedPackage: true));
            RefusePackage(() => actual.IsUntested(laterTested, testedDigest, requireTestedPackage: true));
            RefusePackage(() => actual.IsUntested(actual.Version, testedDigest, requireTestedPackage: false));
            RefusePackage(() => actual.IsUntested(tested, actual.Sha256, requireTestedPackage: false));
            RefusePackage(() => actual.IsUntested(testedVersion: null, testedDigest, requireTestedPackage: false));
            Check(ManagedAppServerPackage.ParseVersion("0.0176.0") is null &&
                ManagedAppServerPackage.ParseVersion("0.176.0-beta.1") is null,
                "A noncanonical release version was accepted.");
            var reconnect = actual.CreateProxyExecutableResolver(fixture.FullName, tested, testedDigest);
            Check(reconnect() == file, "Reconnect changed the current managed release.");
            File.WriteAllText(nextFile, "fixture executable bytes for next release");
            Directory.Delete(current);
            CreateJunction(current, next.FullName);
            Check(reconnect() == nextFile, "Reconnect did not follow the updated managed selection.");
            Directory.Delete(current);
            CreateJunction(current, foreign.FullName);
            RefusePackage(() => ManagedAppServerPackage.Read(fixture.FullName));
            RefusePackage(() => reconnect());
        }
        finally
        {
            if (Directory.Exists(current)) Directory.Delete(current);
            File.Delete(file);
            File.Delete(nextFile);
            Directory.Delete(Path.GetDirectoryName(file)!);
            Directory.Delete(Path.GetDirectoryName(nextFile)!);
            release.Delete();
            next.Delete();
            Directory.Delete(Path.GetDirectoryName(release.FullName)!);
            Directory.Delete(root);
            Directory.Delete(Path.GetDirectoryName(root)!);
            foreign.Delete();
            fixture.Delete();
        }
    }

    private static void RefusePackage(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("An invalid or untested App Server was accepted in a strict check.");
    }

    private static void CreateJunction(string path, string target)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            "/d /c mklink /J \"%CODEX_LAUNCHER_TEST_JUNCTION%\" \"%CODEX_LAUNCHER_TEST_TARGET%\"")
        { UseShellExecute = false, CreateNoWindow = true };
        start.Environment["CODEX_LAUNCHER_TEST_JUNCTION"] = path;
        start.Environment["CODEX_LAUNCHER_TEST_TARGET"] = target;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot create the fixture junction.");
        Check(process.WaitForExit(5000) && process.ExitCode == 0, "The fixture junction was not created.");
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
