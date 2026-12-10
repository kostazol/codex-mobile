using System.Text.Json;
using CodexMobile.Host;

internal static partial class Program
{
    private static Task AppServerStatusRegression()
    {
        const string tested = "0.173.0";
        var root = Path.Combine(Root, "managed-package");
        var current = Path.Combine(root, "current", "bin", "codex.exe");
        var executable = Path.Combine(root, "releases", "selected", "bin", "codex.exe");
        ManagedAppServerStatus Read(string status, string path, string installed, string? running) =>
            ManagedAppServerStatus.ParseDaemonReport(JsonSerializer.Serialize(new
            {
                status,
                managedCodexPath = path,
                managedCodexVersion = installed,
                appServerVersion = running,
                cliVersion = "0.174.0"
            }), current, executable);

        var currentRelease = Read("running", current, tested, tested);
        Check(currentRelease == new ManagedAppServerStatus(tested, tested) &&
            currentRelease.UntestedVersion(tested) is null && !currentRelease.CanUpdateTo(tested), "Exact tested versions changed status.");

        var older = Read("running", executable, "0.172.0", "0.173.0-alpha.1");
        Check(older.UntestedVersion(tested) == "0.172.0" && older.CanUpdateTo(tested),
            "An older version or same-core prerelease did not offer the tested upgrade.");

        var mixed = Read("running", executable, "0.172.0", "0.174.0-alpha.1");
        Check(mixed.UntestedVersion(tested) == "0.174.0-alpha.1" && !mixed.CanUpdateTo(tested),
            "The newer running daemon was not reported or allowed a downgrade.");

        var selectedNewer = Read("running", current, "0.174.0", tested);
        var runningNewer = Read("running", current, tested, "0.174.0");
        Check(selectedNewer.UntestedVersion(tested) == "0.174.0" && runningNewer.UntestedVersion(tested) == "0.174.0",
            "The warning did not name the newer selected or running App Server.");

        var unreachable = Read("unreachable", current, "0.172.0", "0.174.0");
        Check(unreachable.InstalledVersion == "0.172.0" && unreachable.RunningVersion is null &&
            unreachable.UntestedVersion(tested) == "0.172.0", "An unconfirmed daemon or unrelated CLI version leaked into status.");

        var foreign = Read("running", Path.Combine(Root, "foreign", "codex.exe"), "0.172.0", "0.174.0");
        Check(foreign == ManagedAppServerStatus.Unknown && !foreign.CanUpdateTo(tested) &&
            foreign.UntestedVersion(tested) is null, "A different or unknown selection was treated as verified.");

        Check(ManagedAppServerStatus.ParseCliVersion("codex-cli 0.172.0\r\n") == "0.172.0" &&
            ManagedAppServerStatus.ParseCliVersion("other-cli 0.172.0") is null &&
            ManagedAppServerStatus.ParseDaemonReport("{", current, executable) == ManagedAppServerStatus.Unknown,
            "An invalid version report was accepted.");

        var verifiedPin = new AppServerCompatibility(tested, new string('a', 64));
        var currentPin = new AppServerCompatibility("0.172.0", new string('b', 64));
        const string installedBridge = "0.11.104";
        var candidate = new BridgeReleaseCandidate("0.11.105", "v0.11.105", new string('c', 40),
            BridgeReleaseClient.SetupFileName, new string('d', 64), 100, 1, verifiedPin);

        Check(older.AvailableUpdates(candidate, installedBridge, currentPin) == (true, false, true),
            "A new App Server pin available only with a newer Bridge did not require a paired update.");
        Check(older.AvailableUpdates(candidate with { Version = installedBridge, Tag = "v" + installedBridge }, installedBridge, verifiedPin) == (false, true, false),
            "The installed Bridge could not independently install its exact tested pin.");
        Check(older.AvailableUpdates(candidate, installedBridge, verifiedPin with { Sha256 = new string('e', 64) }) == (true, false, true),
            "Matching version text alone authorized an App Server-only update.");
        Check(currentRelease.AvailableUpdates(candidate, installedBridge, verifiedPin) == (true, false, false) &&
            mixed.AvailableUpdates(candidate, installedBridge, verifiedPin) == (true, false, false) &&
            selectedNewer.AvailableUpdates(candidate, installedBridge, verifiedPin) == (true, false, false) &&
            runningNewer.AvailableUpdates(candidate, installedBridge, verifiedPin) == (true, false, false) &&
            foreign.AvailableUpdates(candidate, installedBridge, verifiedPin) == (true, false, false),
            "An already selected, newer running, or unknown App Server exposed an install action.");
        Check(older.AvailableUpdates(candidate with { AppServer = null }, installedBridge, verifiedPin) == (true, false, false),
            "A legacy release acquired an unverified App Server option.");
        return Task.CompletedTask;
    }
}
