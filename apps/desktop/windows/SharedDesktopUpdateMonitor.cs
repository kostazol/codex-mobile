using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexMobile.Bridge;

internal enum DesktopMode { Unverified, Shared, Ordinary }
internal readonly record struct DesktopConnectionState(DesktopMode Mode, Version? Version = null, bool Updated = false, bool Running = false);
internal readonly record struct SharedDesktopTarget(int ProcessId, DateTime StartedAtUtc, int LauncherPid);

internal sealed class SharedDesktopUpdateMonitor(ICodexProcessDiscovery discovery, string installedRoot)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Regex DesktopImage = new(
        @"\A[A-Z]:\\(?:[^\\]+\\)*WindowsApps\\OpenAI\.Codex_(?<version>[0-9]+(?:\.[0-9]+){3})_x64__2p2nqsd0c76g0\\app\\ChatGPT\.exe\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private sealed record Receipt<T>(DateTimeOffset Time, T Status);
    private sealed record LauncherStatus(string Phase, int DesktopPid, string DesktopVersion, bool SupportsSharedRestart = false);
    private sealed record DesktopOwner(int DesktopPid, DateTimeOffset StartedAtUtc, int SessionId);

    internal DesktopConnectionState ReadState() => ReadState(out _);

    internal DesktopConnectionState ReadState(out SharedDesktopTarget? target)
    {
        target = null;
        var session = discovery.CurrentSessionId;
        var processes = discovery.ReadProcesses();
        var desktops = processes.Where(process => process.SessionId == session)
            .Select(process => (Process: process, Version: PackageVersion(process.Executable)))
            .Where(item => item.Version is not null).ToArray();
        var unverified = new DesktopConnectionState(DesktopMode.Unverified, Running: desktops.Length > 0);
        // Take launcher evidence after the process observation. A newer shared launch
        // writes its preflight status and a reservation before it creates Desktop.
        var launch = ReadReceipt<LauncherStatus>(Path.Combine(installedRoot, "shared-launcher", "status.json"));
        var previous = ReadReceipt<DesktopOwner>(Path.Combine(installedRoot, "desktop-owner.json"));
        if (launch?.Status is not { DesktopPid: > 0 } reported || previous?.Status is not { } owner ||
            owner.SessionId != session || owner.DesktopPid != reported.DesktopPid ||
            owner.StartedAtUtc == default || previous.Time < owner.StartedAtUtc || launch.Time < previous.Time ||
            !Version.TryParse(reported.DesktopVersion, out var sharedVersion) || sharedVersion.Revision < 0)
            return unverified;

        var versions = desktops.Select(item => item.Version!).Distinct().Take(2).ToArray();
        if (versions.Length != 1) return unverified;

        var version = versions[0];
        var sharedOwnerRunning = desktops.Any(item => item.Process.ProcessId == owner.DesktopPid &&
            item.Process.StartedAtUtc == owner.StartedAtUtc.UtcDateTime);
        if (reported.Phase == "connected" && sharedOwnerRunning && version == sharedVersion &&
            LiveSharedLauncher(session, owner.StartedAtUtc.UtcDateTime) is { } launcher)
        {
            if (reported.SupportsSharedRestart) target = new(owner.DesktopPid, owner.StartedAtUtc.UtcDateTime, launcher.ProcessId);
            return new(DesktopMode.Shared, version, Running: true);
        }
        if (reported.Phase == "desktop-exited" && !sharedOwnerRunning &&
            desktops.Any(item => item.Process.ProcessId > 0 && item.Process.StartedAtUtc > owner.StartedAtUtc.UtcDateTime))
            return new(DesktopMode.Ordinary, version, Updated: version > sharedVersion, Running: true);
        return unverified;
    }

    private CodexProcessIdentity? LiveSharedLauncher(int session, DateTime desktopStartedAtUtc)
    {
        var image = Path.Combine(installedRoot, "shared-launcher", "SharedDesktopLauncher.exe");
        var launchers = discovery.ReadSharedLaunchers().Where(process => process.SessionId == session &&
            process.Executable.Equals(image, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return launchers is [var launcher] && launcher.ProcessId > 0 && launcher.StartedAtUtc != default &&
            launcher.StartedAtUtc <= desktopStartedAtUtc ? launcher : null;
    }

    private static Version? PackageVersion(string executable)
    {
        var match = DesktopImage.Match(executable);
        return match.Success && Version.TryParse(match.Groups["version"].Value, out var version) ? version : null;
    }

    private static Receipt<T>? ReadReceipt<T>(string file)
    {
        try
        {
            using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return stream.Length is > 0 and <= 32768 ? JsonSerializer.Deserialize<Receipt<T>>(stream, JsonOptions) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
