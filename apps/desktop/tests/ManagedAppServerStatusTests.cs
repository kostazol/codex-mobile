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
            currentRelease.UntestedVersion(tested) is null, "Exact tested versions changed status.");

        var older = Read("running", executable, "0.172.0", "0.173.0-alpha.1");
        Check(older.UntestedVersion(tested) == "0.172.0" &&
            Read("running", executable, tested, "0.173.0-alpha.1").UntestedVersion(tested) == "0.173.0-alpha.1",
            "An earlier selection or a running prerelease did not produce the compatibility warning.");

        var mixed = Read("running", executable, "0.172.0", "0.174.0-alpha.1");
        Check(mixed.UntestedVersion(tested) == "0.174.0-alpha.1",
            "The compatibility warning did not identify the newer running daemon when the selection was older.");

        var selectedNewer = Read("running", current, "0.174.0", tested);
        var runningNewer = Read("running", current, tested, "0.174.0");
        Check(selectedNewer.UntestedVersion(tested) == "0.174.0" && runningNewer.UntestedVersion(tested) == "0.174.0",
            "The warning did not name the newer selected or running App Server.");

        var unreachable = Read("unreachable", current, "0.172.0", "0.174.0");
        Check(unreachable.InstalledVersion == "0.172.0" && unreachable.RunningVersion is null &&
            unreachable.UntestedVersion(tested) == "0.172.0", "An unconfirmed daemon or unrelated CLI version leaked into status.");

        var foreign = Read("running", Path.Combine(Root, "foreign", "codex.exe"), "0.172.0", "0.174.0");
        Check(foreign == ManagedAppServerStatus.Unknown &&
            foreign.UntestedVersion(tested) is null, "A different or unknown selection was treated as verified.");

        Check(ManagedAppServerStatus.ParseCliVersion("codex-cli 0.172.0\r\n") == "0.172.0" &&
            ManagedAppServerStatus.ParseCliVersion("other-cli 0.172.0") is null &&
            ManagedAppServerStatus.ParseDaemonReport("{", current, executable) == ManagedAppServerStatus.Unknown,
            "An invalid version report was accepted.");

        var matchingPackage = Path.Combine(root, "releases", tested + "-x86_64-pc-windows-msvc", "bin", "codex.exe");
        var wrongArchitecture = Path.Combine(root, "releases", tested + "-aarch64-pc-windows-msvc", "bin", "codex.exe");
        Check(currentRelease.RunningSha256 is null && ManagedAppServerStatus.MatchesSelectedRelease(currentRelease, matchingPackage),
            "A version report must still be bound to the live daemon before a digest can be exposed.");
        Check(!ManagedAppServerStatus.MatchesSelectedRelease(currentRelease, wrongArchitecture) &&
            !ManagedAppServerStatus.MatchesSelectedRelease(runningNewer, matchingPackage) &&
            !ManagedAppServerStatus.MatchesSelectedRelease(unreachable, matchingPackage),
            "A stopped daemon, different running version or different installed architecture admitted a digest.");

        static (int ProcessId, long StartedAt)? Owner(string json)
        {
            using var document = JsonDocument.Parse(json);
            return ManagedAppServerStatus.ParseDaemonProcessRecord(document.RootElement);
        }

        Check(Owner("""{"pid":431,"processStartTime":"134122981723123456"}""") == (431, 134122981723123456L) &&
            Owner("""{"pid":431,"processStartTime":134122981723123456}""") == (431, 134122981723123456L) &&
            Owner("""{"pid":0,"processStartTime":"134122981723123456"}""") is null &&
            Owner("""{"pid":431,"processStartTime":"0"}""") is null &&
            Owner("""{"pid":431,"processStartTime":true}""") is null,
            "The daemon record must provide an exact PID and positive integral creation time.");

        return Task.CompletedTask;
    }
}
