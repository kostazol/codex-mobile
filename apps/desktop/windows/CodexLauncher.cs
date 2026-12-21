using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using CodexMobile.Host;
using Microsoft.Win32.SafeHandles;

namespace CodexMobile.Bridge;

public sealed record CodexProcessIdentity(int SessionId, string Executable, int ProcessId = 0, DateTime StartedAtUtc = default);

public interface ICodexProcessDiscovery
{
    int CurrentSessionId { get; }
    IReadOnlyList<CodexProcessIdentity> ReadProcesses();
    IReadOnlyList<CodexProcessIdentity> ReadSharedLaunchers();
}

internal sealed class SharedDesktopLauncherUnavailableException(Exception? cause = null)
    : InvalidOperationException("The installed shared Desktop launcher is unavailable.", cause);

/// <summary>Read only the current Windows session; unreadable/exited processes are not evidence of Desktop availability.</summary>
public sealed class WindowsCodexProcessDiscovery : ICodexProcessDiscovery
{
    public int CurrentSessionId { get { using var current = Process.GetCurrentProcess(); return current.SessionId; } }

    public IReadOnlyList<CodexProcessIdentity> ReadProcesses() => ReadProcesses("ChatGPT");
    public IReadOnlyList<CodexProcessIdentity> ReadSharedLaunchers() => ReadProcesses("SharedDesktopLauncher");

    private IReadOnlyList<CodexProcessIdentity> ReadProcesses(string processName)
    {
        var session = CurrentSessionId;
        var processes = Process.GetProcessesByName(processName);
        var result = new List<CodexProcessIdentity>();
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (process.SessionId != session) continue;
                    var file = process.MainModule?.FileName;
                    if (file is not null) result.Add(ReadIdentity(process, session, file));
                }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
            }
        }
        finally { foreach (var process in processes) process.Dispose(); }
        return result;
    }

    private static CodexProcessIdentity ReadIdentity(Process process, int session, string executable)
    {
        try { return new(session, executable, process.Id, process.StartTime.ToUniversalTime()); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            // Existing launch controls still recognize the image when the start time is unavailable.
            return new(session, executable);
        }
    }
}

public sealed class CodexLauncher : IBridgeApplication
{
    public const string AppId = "OpenAI.Codex_2p2nqsd0c76g0!App";
    private const string InstalledProfile = "windows-install";
    private const string ProtocolQueueWakeExecutable = @"\OpenAI.Codex_26.1117.3838.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe";
    private static readonly string[] NativeQueueWakeExecutables =
    [
        @"\OpenAI.Codex_26.1117.4957.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe",
        @"\OpenAI.Codex_26.1120.5083.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe",
        @"\OpenAI.Codex_26.1120.6357.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe",
    ];
    private const string Protocol = "codex";
    private const uint AssociationIsProtocol = 0x1000;
    private const uint AssociationAppId = 21;
    private readonly ICodexProcessDiscovery discovery;
    private readonly Func<string?> protocolAppId;

    public CodexLauncher(ICodexProcessDiscovery? discovery = null)
        : this(discovery ?? new WindowsCodexProcessDiscovery(), ReadProtocolAppId) { }

    internal CodexLauncher(ICodexProcessDiscovery discovery, Func<string?> protocolAppId)
    {
        this.discovery = discovery;
        this.protocolAppId = protocolAppId;
    }

    private IEnumerable<string> RunningExecutables()
    {
        var session = discovery.CurrentSessionId;
        foreach (var process in discovery.ReadProcesses())
        {
            if (process.SessionId == session
                && process.Executable.Contains("\\OpenAI.Codex_", StringComparison.OrdinalIgnoreCase)
                && process.Executable.EndsWith("\\app\\ChatGPT.exe", StringComparison.OrdinalIgnoreCase)) yield return process.Executable;
        }
    }

    public bool IsRunning() => RunningExecutables().Any();
    public Task<bool> StartAsync()
    {
        if (IsRunning()) return Task.FromResult(false);
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Process.Start(new ProcessStartInfo(explorer) { UseShellExecute = true, ArgumentList = { "shell:AppsFolder\\" + AppId } })?.Dispose();
        return Task.FromResult(true);
    }

    private static string InstalledRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexMobile", "Windows");

    internal SharedDesktopUpdateMonitor WatchForUnsharedUpdate() => new(discovery, InstalledRoot);

    private static (bool App, bool Settings) MatchInstalledLayout(string settingsFile, string root, string appDirectory) =>
        (Path.TrimEndingDirectorySeparator(appDirectory).Equals(Path.Combine(root, "app"), StringComparison.OrdinalIgnoreCase),
         Path.GetFullPath(settingsFile).Equals(Path.Combine(root, "bridge.settings.json"), StringComparison.OrdinalIgnoreCase));

    private static bool SupportsSharedLauncher(HostSettings settings) =>
        !settings.Preview && settings.ProfileId == InstalledProfile && settings.NativeObservationMode == "shared" &&
        settings.NativeEnabled && settings.StartDaemon;

    internal static bool IsInstalledBridge(HostSettings settings, string settingsFile) =>
        !settings.Preview && settings.ProfileId == InstalledProfile &&
        MatchInstalledLayout(settingsFile, InstalledRoot, AppContext.BaseDirectory) == (true, true);

    internal static bool CanRestartInSharedMode(HostSettings settings, string settingsFile) =>
        SupportsSharedLauncher(settings) && MatchInstalledLayout(settingsFile, InstalledRoot, AppContext.BaseDirectory) == (true, true);

    internal Task<bool> StartFromBridgeAsync(HostSettings settings, string settingsFile) =>
        StartFromBridgeAsync(settings, settingsFile, InstalledRoot, AppContext.BaseDirectory);

    internal Task<bool> StartFromBridgeAsync(HostSettings settings, string settingsFile, string root, string appDirectory)
    {
        var (installedApp, installedSettings) = MatchInstalledLayout(settingsFile, root, appDirectory);
        var installedProfile = settings.ProfileId == InstalledProfile;
        if (!installedProfile && !installedApp && !installedSettings) return StartAsync();
        if (IsRunning()) return Task.FromResult(false);
        if (!installedApp || !installedSettings || !SupportsSharedLauncher(settings))
            throw new SharedDesktopLauncherUnavailableException();
        return OpenSharedLauncher(root);
    }

    internal Task<bool> RestartInSharedModeAsync(HostSettings settings, string settingsFile) =>
        RestartInSharedModeAsync(settings, settingsFile, InstalledRoot, AppContext.BaseDirectory);

    internal Task<bool> RestartInSharedModeAsync(HostSettings settings, string settingsFile, string root, string appDirectory)
    {
        if (!SupportsSharedLauncher(settings) || MatchInstalledLayout(settingsFile, root, appDirectory) != (true, true))
            throw new SharedDesktopLauncherUnavailableException();
        return OpenSharedLauncher(root, "--switch-to-shared");
    }

    internal Task<bool> RestartSharedAsync(HostSettings settings, string settingsFile) =>
        RestartSharedAsync(settings, settingsFile, InstalledRoot, AppContext.BaseDirectory);

    internal async Task<bool> RestartSharedAsync(HostSettings settings, string settingsFile, string root, string appDirectory)
    {
        if (!SupportsSharedLauncher(settings) || MatchInstalledLayout(settingsFile, root, appDirectory) != (true, true))
            throw new SharedDesktopLauncherUnavailableException();

        // Only the owner holding the live Desktop process handle can confirm this request.
        // A missing endpoint (including older launchers) never falls back to switching or launching.
        var monitor = new SharedDesktopUpdateMonitor(discovery, root);
        if (monitor.ReadState(out var observed).Mode != DesktopMode.Shared || observed is not { } target ||
            !OperatingSystem.IsWindows()) throw new SharedDesktopLauncherUnavailableException();
        try
        {
            _ = RequireLauncherFiles(Path.Combine(root, "shared-launcher"));
            var name = FormattableString.Invariant($"CodexMobile.SharedRestart.{target.ProcessId}.{target.StartedAtUtc.Ticks}");
            await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid) || pid != target.LauncherPid ||
                monitor.ReadState(out var current).Mode != DesktopMode.Shared || current != target)
                throw new SharedDesktopLauncherUnavailableException();
            await pipe.WriteAsync(new byte[] { 1 }, timeout.Token).ConfigureAwait(false);
            var response = new byte[1];
            await pipe.ReadExactlyAsync(response, timeout.Token).ConfigureAwait(false);
            if (response[0] != 1) throw new SharedDesktopLauncherUnavailableException();
            return true; // Accepted for user confirmation. The launcher reports the actual outcome.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException or TimeoutException)
        {
            throw new SharedDesktopLauncherUnavailableException(error);
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    private static Task<bool> OpenSharedLauncher(string root, string? action = null)
    {
        // Use the installed launcher and its working directory for shared mode.
        var launcherDirectory = Path.Combine(root, "shared-launcher");
        try
        {
            var launcher = RequireLauncherFiles(launcherDirectory);
            var start = new ProcessStartInfo(launcher)
            {
                UseShellExecute = false,
                WorkingDirectory = launcherDirectory,
            };
            if (action is not null) start.ArgumentList.Add(action);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows did not start the managed launcher.");
            return Task.FromResult(true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            throw new SharedDesktopLauncherUnavailableException(error);
        }
    }

    internal static string RequireLauncherFiles(string launcherDirectory)
    {
        var launcher = Path.Combine(launcherDirectory, "SharedDesktopLauncher.exe");
        if ((File.GetAttributes(launcherDirectory) & FileAttributes.ReparsePoint) != 0 ||
            !IsPlainFile(launcher) || !IsPlainFile(Path.Combine(launcherDirectory, "launcher.json")))
            throw new IOException("The managed launcher uses an invalid file or directory.");
        return launcher;
    }

    private static bool IsPlainFile(string file) =>
        (File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;

    private enum QueueWakeMode { Unavailable, Native, Protocol }

    private QueueWakeMode ResolveQueueWake(string threadId)
    {
        if (threadId?.Length != 36 || !Guid.TryParseExact(threadId, "D", out _)) return QueueWakeMode.Unavailable;

        var executables = RunningExecutables().Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        if (executables.Length != 1) return QueueWakeMode.Unavailable;

        var executable = executables[0];
        // The audited app-server watches external writes to the shared native queue.
        if (NativeQueueWakeExecutables.Any(path => executable.EndsWith(path, StringComparison.OrdinalIgnoreCase))) return QueueWakeMode.Native;
        return executable.EndsWith(ProtocolQueueWakeExecutable, StringComparison.OrdinalIgnoreCase)
            && string.Equals(protocolAppId(), AppId, StringComparison.OrdinalIgnoreCase)
            ? QueueWakeMode.Protocol : QueueWakeMode.Unavailable;
    }

    public bool AvailableQueueWake(string threadId) => ResolveQueueWake(threadId) != QueueWakeMode.Unavailable;

    public bool WakeQueue(string threadId)
    {
        var mode = ResolveQueueWake(threadId);
        if (mode == QueueWakeMode.Unavailable) return false;
        if (mode == QueueWakeMode.Native) return true;
        // The exact thread UUID is the only variable component of the URI.
        using var process = Process.Start(new ProcessStartInfo($"{Protocol}://threads/wake/{threadId}") { UseShellExecute = true });
        return true;
    }

    private static string? ReadProtocolAppId()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var association = new StringBuilder(512);
        var size = (uint)association.Capacity;
        return AssocQueryString(AssociationIsProtocol, AssociationAppId, Protocol, null, association, ref size) == 0
            ? association.ToString() : null;
    }

    [DllImport("shlwapi.dll", EntryPoint = "AssocQueryStringW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int AssocQueryString(uint flags, uint kind, string association, string? verb,
        StringBuilder output, ref uint length);
}
