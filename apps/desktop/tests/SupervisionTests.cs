using CodexMobile.Host;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;

internal static partial class Program
{
    private static async Task SupervisionStatusRegression()
    {
        var settings = ControlSettings();
        var factory = new Factory();
        var launcher = new LaunchApplication();
        await using var host = new BackendSupervisor(settings, factory, new Probe(), new Steps().Delay);
        await using var control = new BridgeControlServer(settings, host, launcher, () => { });
        await control.Ready;
        var status = (await ControlRead(new(settings.StateDirectory))).Status!;
        var executable = Path.Combine(Root, "synthetic-package", "CodexMobileBridge.exe");
        var platform = new SupervisionPlatform(executable);
        var reader = new BridgeSupervisionClient(settings, executable, platform);
        var observed = new BridgeSupervisionObservation(1, Guid.NewGuid().ToString(), int.MaxValue, 8, null);
        Func<BridgeSupervisionObservation> snapshot = () => observed;
        await using var observation = new BridgeSupervisionServer(settings.StateDirectory, 8, () => snapshot());
        await observation.Ready;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        platform.Present = false;
        var result = await reader.ReadAsync(deadline.Token);
        Check(result == new BridgeSupervisionStatus("notRunning") && platform.Opened == 0,
            "A direct unsupervised host borrowed supervision from startup registration.");
        var registration = new BridgeStartupStatus(true, "startup-folder", true);
        var combined = JsonSerializer.SerializeToElement(new { startup = registration, supervision = result }, BridgeControlWire.Json);
        Check(combined.GetProperty("startup").GetProperty("autoRecovery").GetBoolean()
            && combined.GetProperty("supervision").GetProperty("state").GetString() == "notRunning",
            "Configured recovery was confused with effective protection.");

        platform.Present = true;
        result = await reader.ReadAsync(deadline.Token);
        Check(result.State == "waiting" && result.SupervisorPid == observed.SupervisorPid && result.HostPid is null,
            "A live supervisor without an attached host reported protection.");

        observed = observed with { Host = new(status.HostPid, status.HostInstance) };
        result = await reader.ReadAsync(deadline.Token);
        Check(result.State == "protected" && result.HostPid == status.HostPid && result.HostInstance == status.HostInstance
            && result.SessionId == 8 && result.SupervisorInstance == observed.SupervisorInstance,
            "Fresh exact supervisor/host/session observations did not establish protection.");
        registration = new(false, "disabled", false);
        combined = JsonSerializer.SerializeToElement(new { startup = registration, supervision = result }, BridgeControlWire.Json);
        Check(!combined.GetProperty("startup").GetProperty("enabled").GetBoolean()
            && combined.GetProperty("supervision").GetProperty("state").GetString() == "protected",
            "Disabled startup hid an already live supervisor.");

        var attached = observed;
        foreach (var stale in new[] { attached with { Host = new(status.HostPid, Guid.NewGuid().ToString()) },
            attached with { Host = new(status.HostPid + 1, status.HostInstance) } })
        {
            observed = stale;
            Check((await reader.ReadAsync(deadline.Token)).State == "stale", "A stale host attachment reported protection.");
        }
        observed = attached with { SessionId = 1 };
        Check((await reader.ReadAsync(deadline.Token)).State == "unverified", "A foreign supervisor session reported protection.");
        observed = attached;
        platform.Verification = pid => pid == status.HostPid ? BridgeProcessVerification.Mismatch : BridgeProcessVerification.Verified;
        Check((await reader.ReadAsync(deadline.Token)).State == "stale", "A different host executable/session reported protection.");
        platform.Verification = _ => BridgeProcessVerification.Unavailable;
        Check((await reader.ReadAsync(deadline.Token)).State == "unverified", "An unreadable supervisor was reported as protected.");
        platform.Verification = pid => pid == status.HostPid ? BridgeProcessVerification.Unavailable : BridgeProcessVerification.Verified;
        Check((await reader.ReadAsync(deadline.Token)).State == "unverified", "An unreadable host was reported as protected.");
        platform.Verification = _ => BridgeProcessVerification.Verified;
        var reads = 0;
        var replacement = attached with { SupervisorInstance = Guid.NewGuid().ToString() };
        snapshot = () => ++reads == 1 ? attached : replacement;
        Check((await reader.ReadAsync(deadline.Token)).State == "stale", "A replacement supervisor inherited a previous controller's protection.");
        snapshot = () => attached;
        Check(platform.Opened == platform.Disposed, "Supervision readback leaked a pinned process peer.");
        Check(factory.Starts == 0 && launcher.Starts == 0 && host.Snapshot.Phase == BridgePhase.Stopped,
            "Supervision observation launched the backend or Desktop.");

        // An old/failed controller may still hold its per-session mutex without
        // serving the new observation. That is unverified, never notRunning.
        var absent = settings with { StateDirectory = settings.StateDirectory + "-no-observation" };
        Check((await new BridgeSupervisionClient(absent, executable, platform).ReadAsync(deadline.Token)).State == "unverified",
            "A live marker without fresh observation was reported as absent or protected.");
        if (OperatingSystem.IsWindows()) await SupervisionWindowsPeerIdentity(deadline.Token);
    }

    private static async Task SupervisionWindowsPeerIdentity(CancellationToken ct)
    {
        var settings = ControlSettings();
        using var process = Process.GetCurrentProcess();
        using var marker = new Mutex(false, BridgeSupervisionNames.Mutex(settings.StateDirectory));
        var observed = new BridgeSupervisionObservation(1, Guid.NewGuid().ToString(), Environment.ProcessId, process.SessionId, null);
        await using var server = new BridgeSupervisionServer(settings.StateDirectory, process.SessionId, () => observed);
        await server.Ready;
        Check((await new BridgeSupervisionClient(settings, Environment.ProcessPath!).ReadAsync(ct)).State == "waiting",
            "Actual Windows pipe peer identity did not verify its exact executable/session.");
        Check((await new BridgeSupervisionClient(settings, Path.Combine(Root, "other.exe")).ReadAsync(ct)).State == "unverified",
            "Actual Windows pipe peer accepted another executable.");
        observed = observed with { SupervisorPid = Environment.ProcessId + 1 };
        Check((await new BridgeSupervisionClient(settings, Environment.ProcessPath!).ReadAsync(ct)).State == "unverified",
            "A claimed PID overrode the pinned Windows pipe owner.");
        observed = observed with { SupervisorPid = Environment.ProcessId, SessionId = process.SessionId + 1 };
        Check((await new BridgeSupervisionClient(settings, Environment.ProcessPath!).ReadAsync(ct)).State == "unverified",
            "A claimed foreign session overrode the actual Windows session.");
    }

    private sealed class SupervisionPlatform(string executable) : IBridgeSupervisionPlatform
    {
        public int CurrentSessionId => 8;
        public bool Present = true;
        public int Opened, Disposed;
        public Func<int, BridgeProcessVerification> Verification = _ => BridgeProcessVerification.Verified;
        public bool SupervisorExists(string mutexName) => Present;
        public IBridgeSupervisionPeer OpenPeer(NamedPipeClientStream pipe) { Opened++; return new Peer(this, executable); }
        private sealed class Peer(SupervisionPlatform owner, string executable) : IBridgeSupervisionPeer
        {
            public BridgeProcessVerification Verify(int pid, string path, int sessionId)
            {
                Check(path == executable && sessionId == 8, "Readback lost exact executable/session identity.");
                return owner.Verification(pid);
            }
            public void Dispose() => owner.Disposed++;
        }
    }
}
