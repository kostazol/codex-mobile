using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexMobile.Host;

public sealed partial record ManagedAppServerStatus(string? InstalledVersion, string? RunningVersion)
{
    private const int OutputLimit = 4096;
    private const string ExecutableName = "codex.exe";
    public static ManagedAppServerStatus Unknown { get; } = new(null, null);

    public string? UntestedVersion(string testedVersion)
    {
        if (CompareToTested(InstalledVersion, testedVersion) is > 0) return InstalledVersion;
        if (CompareToTested(RunningVersion, testedVersion) is > 0) return RunningVersion;
        if (InstalledVersion != testedVersion && InstalledVersion is not null) return InstalledVersion;
        return RunningVersion != testedVersion ? RunningVersion : null;
    }

    internal bool CanUpdateTo(string testedVersion) =>
        CompareToTested(InstalledVersion, testedVersion) is < 0 &&
        (RunningVersion is null || CompareToTested(RunningVersion, testedVersion) is <= 0);

    public (bool Bridge, bool AppServer, bool Both) AvailableUpdates(BridgeReleaseCandidate release,
        string? installedBridge, AppServerCompatibility? installedCompatibility)
    {
        var newerBridge = installedBridge is not null &&
            BridgeReleaseClient.TryCompareVersions(release.Version, installedBridge, out var comparison) && comparison > 0;
        var newerAppServer = release.AppServer is { } tested && CanUpdateTo(tested.Version);
        return (newerBridge, newerAppServer && release.AppServer == installedCompatibility, newerBridge && newerAppServer);
    }

    public static async Task<ManagedAppServerStatus> ReadAsync(HostSettings settings, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows() || !settings.NativeEnabled) return Unknown;
        try
        {
            var selected = ResolveSelection(settings);
            if (selected is null) return Unknown;
            var (current, executable) = selected.Value;
            var report = await RunAsync(executable, settings.CodexHome, ["app-server", "daemon", "version"], ct).ConfigureAwait(false);
            var result = ParseDaemonReport(report, current, executable);
            if (result.InstalledVersion is null)
            {
                var cli = await RunAsync(executable, settings.CodexHome, ["--version"], ct).ConfigureAwait(false);
                result = result with { InstalledVersion = ParseCliVersion(cli) };
            }
            return ResolveSelection(settings) == selected ? result : Unknown;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return Unknown;
        }
    }

    private static (string Current, string Executable)? ResolveSelection(HostSettings settings)
    {
        var root = Path.Combine(settings.CodexHome, "packages", "app-server-daemon");
        var releases = new DirectoryInfo(Path.Combine(root, "releases"));
        var current = new DirectoryInfo(Path.Combine(root, "current"));
        var currentExecutable = Path.Combine(current.FullName, "bin", ExecutableName);
        var configured = Path.GetFullPath(settings.CodexExecutable);
        var configuredBin = Path.GetDirectoryName(configured);
        var configuredRelease = configuredBin is null ? null : Directory.GetParent(configuredBin);
        if (!SamePath(configured, currentExecutable) &&
            !(SamePath(configuredRelease?.Parent?.FullName, releases.FullName) &&
              SamePath(configured, Path.Combine(configuredRelease!.FullName, "bin", ExecutableName)))) return null;

        HostSettings.RejectLinkedAncestors(releases.FullName);
        if (!releases.Exists || current.ResolveLinkTarget(false) is not DirectoryInfo release ||
            !SamePath(release.Parent?.FullName, releases.FullName)) return null;

        var bin = Path.Combine(release.FullName, "bin");
        HostSettings.RejectLinkedAncestors(bin);
        var executable = new FileInfo(Path.Combine(bin, ExecutableName));
        return executable.Exists && !executable.Attributes.HasFlag(FileAttributes.ReparsePoint)
            ? (currentExecutable, executable.FullName) : null;
    }

    internal static ManagedAppServerStatus ParseDaemonReport(string? output, string current, string executable)
    {
        if (output is not { Length: > 0 and <= OutputLimit }) return Unknown;
        try
        {
            using var document = JsonDocument.Parse(output);
            var root = document.RootElement;
            var reportedPath = ReadString(root, "managedCodexPath");
            if (reportedPath is null || !Path.IsPathFullyQualified(reportedPath)) return Unknown;
            var fullPath = Path.GetFullPath(reportedPath);
            if (!SamePath(fullPath, current) && !SamePath(fullPath, executable)) return Unknown;

            return new(ValidVersion(ReadString(root, "managedCodexVersion")),
                ReadString(root, "status") == "running" ? ValidVersion(ReadString(root, "appServerVersion")) : null);
        }
        catch (Exception error) when (error is JsonException or ArgumentException or IOException)
        {
            return Unknown;
        }
    }

    internal static string? ParseCliVersion(string? output)
    {
        const string prefix = "codex-cli ";
        var line = output?.TrimEnd('\r', '\n');
        return line?.StartsWith(prefix, StringComparison.Ordinal) == true ? ValidVersion(line[prefix.Length..]) : null;
    }

    private static async Task<string?> RunAsync(string executable, string codexHome, string[] arguments, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        startInfo.Environment["CODEX_HOME"] = codexHome;
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(startInfo);
            if (process is null) return null;
            var standardError = process.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
            try
            {
                var output = new char[OutputLimit + 1];
                var count = await process.StandardOutput.ReadBlockAsync(output, deadline.Token).ConfigureAwait(false);
                if (count > OutputLimit) return null;
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                return process.ExitCode == 0 ? new string(output, 0, count) : null;
            }
            finally
            {
                deadline.Cancel();
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                try { await standardError.ConfigureAwait(false); }
                catch (Exception error) when (error is IOException or OperationCanceledException) { }
            }
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception ||
            error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static string? ReadString(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    private static bool SamePath(string? left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\A(?<base>(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))(?:-(?<pre>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex NativeVersion();

    private static string? ValidVersion(string? value) => value is { Length: > 0 and <= 64 } && NativeVersion().IsMatch(value) ? value : null;

    private static int? CompareToTested(string? observed, string tested)
    {
        if (observed is not { Length: > 0 and <= 64 }) return null;
        var match = NativeVersion().Match(observed);
        if (!match.Success || !Version.TryParse(match.Groups["base"].Value, out var actual) ||
            !Version.TryParse(tested, out var expected)) return null;
        var order = actual.CompareTo(expected);
        // A release pin is stable. A prerelease with the same core version precedes it.
        return order == 0 && match.Groups["pre"].Success ? -1 : order;
    }
}
