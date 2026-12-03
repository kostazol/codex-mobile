using System.ComponentModel;
using System.Diagnostics;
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
            async Task ExpectManagedRefusal(Func<Task<bool>> launch)
            {
                try { await launch(); }
                catch (SharedDesktopLauncherUnavailableException)
                {
                    Check(CodexMobile.Bridge.Process.Starts == 0, "A broken managed launch fell back to ordinary Desktop.");
                    return;
                }
                throw new Exception("A broken managed launch did not report the installation problem.");
            }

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

    private sealed class Discovery(IReadOnlyList<CodexProcessIdentity> identities) : ICodexProcessDiscovery
    {
        public int CurrentSessionId => 8;
        public IReadOnlyList<CodexProcessIdentity> ReadProcesses() => identities;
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
