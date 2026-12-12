using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using CodexMobile.Bridge;

internal static partial class Program
{
    private static async Task CodexDiscoveryRegression()
    {
        const string executable = @"C:\Program Files\WindowsApps\OpenAI.Codex_1.2.3.4_x64__2p2nqsd0c76g0\app\ChatGPT.exe";
        var current = new CodexMobile.Bridge.Process(8, executable);
        CodexMobile.Bridge.Process.Reset(current);
        Check(new CodexLauncher().IsRunning(), "Current-session packaged Desktop was not discovered.");
        Check(current.Disposed, "Discovery retained a process handle.");
        var remaining = new CodexMobile.Bridge.Process(8, executable);
        CodexMobile.Bridge.Process.Reset(new CodexMobile.Bridge.Process(8, executable), remaining);
        Check(new CodexLauncher().IsRunning() && remaining.Disposed, "Successful discovery retained another enumerated process handle.");

        var foreign = new CodexMobile.Bridge.Process(1, executable);
        CodexMobile.Bridge.Process.Reset(foreign);
        Check(!new CodexLauncher().IsRunning(), "A foreign Windows session suppressed current-session Desktop activation.");
        Check(foreign.Disposed, "Foreign-session discovery retained a process handle.");

        var unreadable = new CodexMobile.Bridge.Process(8, executable) { UnreadableExecutable = true };
        var exited = new CodexMobile.Bridge.Process(8, executable) { UnreadableSession = true };
        CodexMobile.Bridge.Process.Reset(unreadable, exited, new CodexMobile.Bridge.Process(8, executable));
        Check(new CodexLauncher().IsRunning(), "An unreadable or exited process hid a readable current-session Desktop.");
        Check(unreadable.Disposed && exited.Disposed, "Unreadable discovery retained a process handle.");
        CodexMobile.Bridge.Process.Reset(new CodexMobile.Bridge.Process(8, executable) { UnreadableExecutable = true },
            new CodexMobile.Bridge.Process(8, executable) { UnreadableSession = true });
        Check(!new CodexLauncher().IsRunning(), "Unreadable processes were reported as available Desktop evidence.");

        Check(!new CodexLauncher(new Discovery([new(1, executable)])).IsRunning(), "The discovery port accepted a foreign-session identity.");
        Check(new CodexLauncher(new Discovery([new(8, executable)])).IsRunning(), "The discovery port rejected the current-session identity.");

        foreach (var other in new[] { @"C:\Tools\ChatGPT.exe", executable + ".other", executable.Replace("\\app\\", "\\other\\", StringComparison.Ordinal) })
        {
            CodexMobile.Bridge.Process.Reset(new CodexMobile.Bridge.Process(8, other));
            Check(!new CodexLauncher().IsRunning(), "Desktop discovery accepted another executable identity.");
        }
        CodexMobile.Bridge.Process.Reset(new CodexMobile.Bridge.Process(1, executable));
        Check(await new CodexLauncher().StartAsync() && CodexMobile.Bridge.Process.Starts == 1,
            "A foreign-session Desktop prevented explicit activation in the current session.");
        Check(CodexMobile.Bridge.Process.LastStart?.ArgumentList.Single() == "shell:AppsFolder\\" + CodexLauncher.AppId,
            "Activation changed the fixed packaged application.");
        CodexMobile.Bridge.Process.Reset(new CodexMobile.Bridge.Process(8, executable));
        Check(!await new CodexLauncher().StartAsync() && CodexMobile.Bridge.Process.Starts == 0,
            "Explicit activation relaunched an existing current-session Desktop.");
        await BridgeWindowLaunchRegression(executable);
    }

    private static async Task BridgeWindowLaunchRegression(string desktopExecutable)
    {
        var fixture = Directory.CreateTempSubdirectory("codex-bridge-launch-fixture-");
        var launcherDirectory = fixture.CreateSubdirectory("shared-launcher");
        var launcherPath = Path.Combine(launcherDirectory.FullName, "SharedDesktopLauncher.exe");
        var configPath = Path.Combine(launcherDirectory.FullName, "launcher.json");
        try
        {
            var installed = Settings with { Preview = false, ProfileId = "windows-install", NativeObservationMode = "shared" };
            var installedSettings = Path.Combine(fixture.FullName, "bridge.settings.json");
            var installedApp = Path.Combine(fixture.FullName, "app");
            var sourceSettings = Path.Combine(fixture.FullName, "preview.json");
            var sourceApp = Path.Combine(fixture.FullName, "preview");
            var launcher = new CodexLauncher();

            CodexMobile.Bridge.Process.Reset();
            await ExpectManagedRefusal(() => launcher.StartFromBridgeAsync(installed, installedSettings, fixture.FullName, installedApp));
            File.WriteAllText(launcherPath, "Fixture executable. The process shim does not run it.");
            await ExpectManagedRefusal(() => launcher.StartFromBridgeAsync(installed, installedSettings, fixture.FullName, installedApp));
            File.WriteAllText(configPath, "{}");
            await ExpectManagedRefusal(() => launcher.StartFromBridgeAsync(installed, sourceSettings, fixture.FullName, installedApp));
            await ExpectManagedRefusal(() => launcher.StartFromBridgeAsync(installed with { NativeObservationMode = "desktop" }, installedSettings, fixture.FullName, installedApp));

            CodexMobile.Bridge.Process.Reset(new CodexMobile.Bridge.Process(8, desktopExecutable));
            Check(!await launcher.StartFromBridgeAsync(installed, installedSettings, fixture.FullName, installedApp)
                && CodexMobile.Bridge.Process.Starts == 0, "The Bridge window relaunched an active Desktop.");

            CodexMobile.Bridge.Process.Reset(new CodexMobile.Bridge.Process(1, desktopExecutable));
            Check(await launcher.StartFromBridgeAsync(installed, installedSettings, fixture.FullName, installedApp)
                && CodexMobile.Bridge.Process.Starts == 1, "The Bridge window did not start the installed launcher exactly once.");
            var start = CodexMobile.Bridge.Process.LastStart;
            Check(start is not null && start.FileName == launcherPath && start.WorkingDirectory == launcherDirectory.FullName
                && !start.UseShellExecute && start.ArgumentList.Count == 0,
                "The Bridge window did not use the installed shared shortcut's executable and working directory.");

            CodexMobile.Bridge.Process.Reset();
            Check(await launcher.StartFromBridgeAsync(Settings, sourceSettings, fixture.FullName, sourceApp)
                && CodexMobile.Bridge.Process.LastStart?.ArgumentList.Single() == "shell:AppsFolder\\" + CodexLauncher.AppId,
                "The source preview tried to use a production installation's shared launcher.");
        }
        finally
        {
            File.Delete(launcherPath);
            File.Delete(configPath);
            launcherDirectory.Delete();
            fixture.Delete();
        }
    }

    private static async Task SharedModeRestartRegression()
    {
        await OwnedSharedRestartRegression();
        const string desktopExecutable = @"C:\Program Files\WindowsApps\OpenAI.Codex_1.2.3.4_x64__2p2nqsd0c76g0\app\ChatGPT.exe";
        var fixture = Directory.CreateTempSubdirectory("codex-bridge-shared-restart-");
        var launcherDirectory = fixture.CreateSubdirectory("shared-launcher");
        var launcherPath = Path.Combine(launcherDirectory.FullName, "SharedDesktopLauncher.exe");
        var configPath = Path.Combine(launcherDirectory.FullName, "launcher.json");
        try
        {
            var installed = Settings with { Preview = false, ProfileId = "windows-install", NativeObservationMode = "shared" };
            var installedSettings = Path.Combine(fixture.FullName, "bridge.settings.json");
            var installedApp = Path.Combine(fixture.FullName, "app");
            var running = new CodexMobile.Bridge.Process(8, desktopExecutable);
            CodexMobile.Bridge.Process.Reset(running);
            var launcher = new CodexLauncher();

            await ExpectManagedRefusal(() => launcher.RestartInSharedModeAsync(installed, installedSettings, fixture.FullName, installedApp));
            File.WriteAllText(launcherPath, "Fixture executable. The process shim does not run it.");
            await ExpectManagedRefusal(() => launcher.RestartInSharedModeAsync(installed, installedSettings, fixture.FullName, installedApp));
            File.WriteAllText(configPath, "{}");
            await ExpectManagedRefusal(() => launcher.RestartInSharedModeAsync(installed with { Preview = true }, installedSettings, fixture.FullName, installedApp));
            await ExpectManagedRefusal(() => launcher.RestartInSharedModeAsync(installed with { NativeObservationMode = "desktop" }, installedSettings, fixture.FullName, installedApp));
            await ExpectManagedRefusal(() => launcher.RestartInSharedModeAsync(Settings, Path.Combine(fixture.FullName, "preview.json"), fixture.FullName, installedApp));

            Check(await launcher.RestartInSharedModeAsync(installed, installedSettings, fixture.FullName, installedApp)
                && CodexMobile.Bridge.Process.Starts == 1, "The explicit restart did not reach the installed launcher while Desktop was running.");
            var start = CodexMobile.Bridge.Process.LastStart;
            Check(start is not null && start.FileName == launcherPath && start.WorkingDirectory == launcherDirectory.FullName
                && !start.UseShellExecute && start.ArgumentList.SequenceEqual(["--switch-to-shared"]),
                "Restart did not pass the explicit switch action to the same installed launcher.");
            Check(!running.Disposed, "Bridge inspected the running Desktop instead of leaving restart authority to the launcher.");
        }
        finally
        {
            File.Delete(launcherPath);
            File.Delete(configPath);
            launcherDirectory.Delete();
            fixture.Delete();
        }
    }

    private static async Task OwnedSharedRestartRegression()
    {
        CodexMobile.Bridge.Process.Reset();
        var fixture = Directory.CreateTempSubdirectory("codex-shared-owner-");
        var directory = fixture.CreateSubdirectory("shared-launcher");
        var owner = Path.Combine(fixture.FullName, "desktop-owner.json");
        var status = Path.Combine(directory.FullName, "status.json");
        var settings = Path.Combine(fixture.FullName, "bridge.settings.json");
        var app = Path.Combine(fixture.FullName, "app");
        var installed = Settings with { Preview = false, ProfileId = "windows-install", NativeObservationMode = "shared" };
        var started = DateTime.UtcNow.AddSeconds(-1);
        const string image = @"C:\Program Files\WindowsApps\OpenAI.Codex_1.2.3.4_x64__2p2nqsd0c76g0\app\ChatGPT.exe";
        var desktop = new CodexProcessIdentity(8, image, 24, started);
        var host = new CodexProcessIdentity(8, Path.Combine(directory.FullName, "SharedDesktopLauncher.exe"),
            Environment.ProcessId, started.AddSeconds(-1));
        var config = Path.Combine(directory.FullName, "launcher.json");
        Task<bool> Send(CodexProcessIdentity target, CodexProcessIdentity launcher) =>
            new CodexLauncher(new Discovery([target], [launcher])).RestartSharedAsync(installed, settings, fixture.FullName, app);
        try
        {
            File.WriteAllText(host.Executable, "The synthetic launcher only talks to its private test pipe.");
            File.WriteAllText(config, "{}");
            File.WriteAllText(owner, JsonSerializer.Serialize(new { time = started, status = new { desktopPid = 24, startedAtUtc = started, sessionId = 8 } }));
            void Record(string phase, bool supportsSharedRestart = true) => File.WriteAllText(status, JsonSerializer.Serialize(
                new { time = DateTime.UtcNow, status = new { phase, desktopPid = 24, desktopVersion = "1.2.3.4", supportsSharedRestart } }));
            Record("desktop-exited");
            await ExpectManagedRefusal(() => Send(desktop with { ProcessId = 25, StartedAtUtc = started.AddSeconds(1) }, host));
            Record("connection-not-confirmed");
            await ExpectManagedRefusal(() => Send(desktop, host));
            Record("connected", supportsSharedRestart: false);
            await ExpectManagedRefusal(() => Send(desktop, host));
            Record("connected");
            await ExpectManagedRefusal(() => Send(desktop with { StartedAtUtc = started.AddTicks(1) }, host));
            await ExpectManagedRefusal(() => Send(desktop, host with { SessionId = 9 }));
            await ExpectManagedRefusal(() => new CodexLauncher(new Discovery([desktop], [host]))
                .RestartSharedAsync(installed with { Preview = true }, settings, fixture.FullName, app));
            if (!OperatingSystem.IsWindows()) return;

            File.Delete(config);
            await ExpectManagedRefusal(() => Send(desktop, host));
            File.WriteAllText(config, "{}");
            var name = FormattableString.Invariant($"CodexMobile.SharedRestart.24.{started.Ticks}");
            await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var waiting = pipe.WaitForConnectionAsync(timeout.Token);
            var wrongServer = ExpectManagedRefusal(() => Send(desktop, host with { ProcessId = Environment.ProcessId + 1 }));
            await waiting;
            var command = new byte[1];
            Check(await pipe.ReadAsync(command, timeout.Token) == 0, "A foreign restart endpoint received a request.");
            await wrongServer;
            pipe.Disconnect();

            waiting = pipe.WaitForConnectionAsync(timeout.Token);
            var accepted = Send(desktop, host);
            await waiting;
            await pipe.ReadExactlyAsync(command, timeout.Token);
            Check(command[0] == 1, "The installed owner did not receive the confirmation request.");
            await pipe.WriteAsync(new byte[] { 1 }, timeout.Token);
            Check(await accepted && CodexMobile.Bridge.Process.Starts == 0,
                "A shared restart must use the exact running owner without creating a second launcher.");
        }
        finally
        {
            File.Delete(owner);
            File.Delete(status);
            File.Delete(host.Executable);
            File.Delete(config);
            directory.Delete();
            fixture.Delete();
        }
    }

    private static async Task ExpectManagedRefusal(Func<Task<bool>> launch)
    {
        try { await launch(); }
        catch (SharedDesktopLauncherUnavailableException)
        {
            Check(CodexMobile.Bridge.Process.Starts == 0, "A broken managed launch fell back to ordinary Desktop.");
            return;
        }
        throw new Exception("A broken managed launch did not report the installation problem.");
    }

    private static Task SharedDesktopUpdateRegression()
    {
        const string previousVersion = "26.1123.13983.0";
        const string updatedVersion = "26.1201.5006.0";
        static string Image(string version) => $@"C:\Program Files\WindowsApps\OpenAI.Codex_{version}_x64__2p2nqsd0c76g0\app\ChatGPT.exe";
        var fixture = Directory.CreateTempSubdirectory("codex-bridge-shared-update-");
        var launcher = fixture.CreateSubdirectory("shared-launcher");
        var status = Path.Combine(launcher.FullName, "status.json");
        var owner = Path.Combine(fixture.FullName, "desktop-owner.json");
        var start = DateTimeOffset.Parse("2026-12-06T03:00:00Z");
        var exited = start.AddHours(1);
        var previous = new CodexProcessIdentity(8, Image(previousVersion), 24, start.UtcDateTime);
        var updated = new CodexProcessIdentity(8, Image(updatedVersion), 25, exited.AddSeconds(1).UtcDateTime);
        void WriteStatus(string phase, int pid = 24) => File.WriteAllText(status, JsonSerializer.Serialize(new
        {
            time = exited,
            status = new { phase, desktopPid = pid, desktopVersion = previousVersion }
        }));
        void WriteOwner(int session = 8) => File.WriteAllText(owner, JsonSerializer.Serialize(new
        {
            time = start,
            status = new { desktopPid = 24, startedAtUtc = start, sessionId = session }
        }));
        IReadOnlyList<CodexProcessIdentity> sharedLaunchers = [];
        var liveLauncher = new CodexProcessIdentity(8, Path.Combine(launcher.FullName, "SharedDesktopLauncher.exe"),
            23, start.AddSeconds(-1).UtcDateTime);
        DesktopConnectionState Observe(params CodexProcessIdentity[] processes) =>
            new SharedDesktopUpdateMonitor(new Discovery(processes, sharedLaunchers), fixture.FullName).ReadState();
        try
        {
            Check(Observe(updated) == new DesktopConnectionState(DesktopMode.Unverified, Running: true),
                "A disabled Start button with no launcher receipt was mistaken for proof of shared mode.");
            WriteOwner();
            WriteStatus("desktop-exited");
            var updatedState = new DesktopConnectionState(DesktopMode.Ordinary, Version.Parse(updatedVersion), Updated: true, Running: true);
            Check(Observe(updated, updated with { ProcessId = 26 }) == updatedState,
                "A newer ordinary Desktop after the verified shared exit did not produce the upgrade warning.");
            Check(Observe(updated with { ProcessId = 24 }) == updatedState, "Reused PID hid a newer Desktop incarnation.");
            Check(Observe() == default && Observe(updated with { Executable = Image(previousVersion) }) ==
                new DesktopConnectionState(DesktopMode.Ordinary, Version.Parse(previousVersion), Running: true),
                "An exited or intentionally relaunched same-version Desktop produced the upgrade warning.");
            Check(Observe(previous, updated).Mode == DesktopMode.Unverified, "A still-running previous Desktop was reported as replaced.");
            Check(Observe(updated with { SessionId = 9 }).Mode == DesktopMode.Unverified &&
                Observe(updated with { ProcessId = 0 }).Mode == DesktopMode.Unverified &&
                Observe(updated with { StartedAtUtc = start.AddSeconds(-1).UtcDateTime }).Mode == DesktopMode.Unverified,
                "The warning used a foreign, unknown or older process identity.");
            Check(Observe(updated with { Executable = updated.Executable.Replace("2p2nqsd0c76g0", "foreign-family") }) == default &&
                Observe(updated with { Executable = updated.Executable.Replace("WindowsApps", "Unrelated") }) == default,
                "The warning used a foreign package or unpackaged executable.");
            WriteOwner(9);
            Check(Observe(updated).Mode == DesktopMode.Unverified, "A previous shared launch in a different Windows session produced a warning.");
            WriteOwner();
            WriteStatus("desktop-exited", 99);
            Check(Observe(updated).Mode == DesktopMode.Unverified, "Mismatching shared launcher and owner receipts produced a warning.");
            foreach (var phase in new[] { "preflight-passed", "connected", "connection-not-confirmed" })
            {
                WriteStatus(phase);
                Check(Observe(updated).Mode == DesktopMode.Unverified, "An ongoing shared launch was mistaken for a Store restart.");
            }
            WriteStatus("connected");
            Check(Observe(previous).Mode == DesktopMode.Unverified, "A crashed launcher left a false shared-mode status.");
            sharedLaunchers = [liveLauncher with { SessionId = 9 }];
            Check(Observe(previous).Mode == DesktopMode.Unverified, "A launcher in another Windows session was accepted.");
            sharedLaunchers = [liveLauncher with { Executable = Path.Combine(fixture.FullName, "SharedDesktopLauncher.exe") }];
            Check(Observe(previous).Mode == DesktopMode.Unverified, "A stray launcher was accepted as the installed gateway.");
            sharedLaunchers = [liveLauncher with { StartedAtUtc = exited.UtcDateTime }];
            Check(Observe(previous).Mode == DesktopMode.Unverified, "A newer launcher was associated with an older Desktop owner.");
            sharedLaunchers = [liveLauncher, liveLauncher with { ProcessId = 27 }];
            Check(Observe(previous).Mode == DesktopMode.Unverified, "Ambiguous live launchers confirmed shared mode.");
            sharedLaunchers = [liveLauncher];
            Check(Observe(previous) == new DesktopConnectionState(DesktopMode.Shared, Version.Parse(previousVersion), Running: true),
                "The present exact shared Desktop owner was not recognized.");
            Check(Observe(previous with { StartedAtUtc = exited.UtcDateTime }).Mode == DesktopMode.Unverified,
                "A stale launcher receipt falsely marked a reused PID as shared.");
            File.WriteAllText(status, "{broken");
            Check(Observe(updated).Mode == DesktopMode.Unverified, "Invalid launcher evidence produced a warning.");
        }
        finally
        {
            File.Delete(owner);
            File.Delete(status);
            launcher.Delete();
            fixture.Delete();
        }
        return Task.CompletedTask;
    }

    private static Task CodexQueueWakeRegression()
    {
        const string audited = @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1117.3838.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe";
        var threadId = Guid.NewGuid().ToString();
        string? appId = CodexLauncher.AppId;
        var associationReads = 0;
        string? ReadAppId() { associationReads++; return appId; }
        CodexMobile.Bridge.Process.Reset();
        var launcher = new CodexLauncher(new Discovery([new(8, audited)]), ReadAppId);
        foreach (var invalid in new[] { " " + threadId, threadId + "/other", threadId + "#other", "{" + threadId + "}" })
            Check(!launcher.AvailableQueueWake(invalid) && !launcher.WakeQueue(invalid), "An invalid UUID reached URI activation.");
        Check(associationReads == 0 && CodexMobile.Bridge.Process.Starts == 0, "Invalid input consulted the association or activated Desktop.");

        foreach (var identity in new CodexProcessIdentity[] { new(1, audited), new(8, audited.Replace("26.1117.3838.0", "26.1117.3839.0")),
            new(8, audited + ".other"), new(8, audited.Replace("\\OpenAI.Codex_", "\\other-OpenAI.Codex_")) })
        {
            var other = new CodexLauncher(new Discovery([identity]), ReadAppId);
            Check(!other.AvailableQueueWake(threadId) && !other.WakeQueue(threadId), "Wake accepted a foreign session or unaudited package.");
        }
        foreach (var association in new[] { null, "Other.Codex!App", CodexLauncher.AppId + ".other" })
        {
            appId = association;
            Check(!launcher.AvailableQueueWake(threadId) && !launcher.WakeQueue(threadId), "Wake accepted a missing or foreign association.");
        }
        appId = CodexLauncher.AppId.ToLowerInvariant();
        Check(launcher.AvailableQueueWake(threadId) && CodexMobile.Bridge.Process.Starts == 0, "Availability did not remain read-only.");
        appId = null;
        Check(!launcher.WakeQueue(threadId) && CodexMobile.Bridge.Process.Starts == 0, "Wake reused stale association evidence.");
        appId = CodexLauncher.AppId;
        Check(launcher.WakeQueue(threadId) && CodexMobile.Bridge.Process.Starts == 1, "Wake did not activate the audited Desktop exactly once.");
        var start = CodexMobile.Bridge.Process.LastStart;
        Check(start is not null && start.FileName == $"codex://threads/wake/{threadId}" && start.UseShellExecute
            && start.ArgumentList.Count == 0 && start.Arguments.Length == 0, "Wake passed anything other than the fixed UUID-only URI.");
        return Task.CompletedTask;
    }

    private static Task CodexNativeQueueWakeRegression()
    {
        static string Executable(string version) =>
            $@"C:\Program Files\WindowsApps\OpenAI.Codex_{version}_x64__2p2nqsd0c76g0\app\ChatGPT.exe";

        var threadId = Guid.NewGuid().ToString();
        var associationReads = 0;
        string? ReadAppId() { associationReads++; return null; }

        CodexMobile.Bridge.Process.Reset();
        var builds = new[]
        {
            ("26.1117.4957.0", "26.1117.4958.0"),
            ("26.1120.5083.0", "26.1120.5084.0"),
            ("26.1120.6357.0", "26.1120.6358.0"),
        };
        foreach (var (version, nextVersion) in builds)
        {
            var executable = Executable(version);
            var launcher = new CodexLauncher(new Discovery([new(8, executable), new(8, executable)]), ReadAppId);
            Check(launcher.AvailableQueueWake(threadId) && launcher.WakeQueue(threadId), $"The qualified native queue watcher in {version} was refused.");
            Check(!launcher.AvailableQueueWake(threadId + "/other") && !launcher.WakeQueue(threadId + "/other"), "Native wake accepted an invalid thread ID.");

            var unknown = Executable(nextVersion);
            foreach (var processes in new CodexProcessIdentity[][] { [new(1, executable)], [new(8, unknown)], [new(8, executable), new(8, unknown)] })
            {
                var unqualified = new CodexLauncher(new Discovery(processes), ReadAppId);
                Check(!unqualified.AvailableQueueWake(threadId) && !unqualified.WakeQueue(threadId), "Native wake accepted an unknown or ambiguous owner.");
            }
        }
        Check(associationReads == 0 && CodexMobile.Bridge.Process.Starts == 0, "Native queue wake invoked Windows protocol activation.");
        return Task.CompletedTask;
    }

    private sealed class Discovery(IReadOnlyList<CodexProcessIdentity> identities, IReadOnlyList<CodexProcessIdentity>? launchers = null) : ICodexProcessDiscovery
    {
        public int CurrentSessionId => 8;
        public IReadOnlyList<CodexProcessIdentity> ReadProcesses() => identities;
        public IReadOnlyList<CodexProcessIdentity> ReadSharedLaunchers() => launchers ?? [];
    }
}

namespace CodexMobile.Bridge
{
    // The linked production launcher resolves this test-only platform shim. No
    // Desktop is inspected or launched, including on a machine running Codex.
    internal sealed class Process(int sessionId, string executable) : IDisposable
    {
        private static Process[] processes = [];
        internal static int Starts { get; private set; }
        internal static ProcessStartInfo? LastStart { get; private set; }
        internal bool UnreadableExecutable { get; init; }
        internal bool UnreadableSession { get; init; }
        internal bool Disposed { get; private set; }
        public int Id => 42;
        public DateTime StartTime => DateTime.UnixEpoch;
        public int SessionId => UnreadableSession ? throw new InvalidOperationException("Exited test process.") : sessionId;
        public Module MainModule => UnreadableExecutable ? throw new Win32Exception("Unreadable test process.") : new(executable);
        public static Process GetCurrentProcess() => new(8, "test-host");
        public static Process[] GetProcessesByName(string name)
        {
            if (name != "ChatGPT") throw new InvalidOperationException("Unexpected process discovery.");
            return processes;
        }
        internal static void Reset(params Process[] values) { processes = values; Starts = 0; LastStart = null; }
        public static Process Start(ProcessStartInfo start) { Starts++; LastStart = start; return new(8, "test-launch"); }
        public void Dispose() => Disposed = true;
        internal sealed record Module(string FileName);
    }
}
