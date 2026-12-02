using System.Text.Json;
using CodexMobile.Contracts;

namespace CodexMobile.Host;

public sealed record HostSettings
{
    public const int DefaultPort = 8787;
    public int Schema { get; init; } = 2;
    public bool Preview { get; init; } = true;
    public int Port { get; init; } = 8792;
    public string StateDirectory { get; init; } = "";
    public string RuntimeDirectory { get; init; } = "";
    public string CodexExecutable { get; init; } = "";
    public string CodexHome { get; init; } = "";
    public string ProtectedStateDirectory { get; init; } = "";
    public string[] ProtectedStateDirectories { get; init; } = [];
    public int ProtectedPort { get; init; } = 8787;
    public bool NativeEnabled { get; init; } = true;
    public bool StartDaemon { get; init; } = true;
    public string NativeObservationMode { get; init; } = "desktop";
    public string? PushRelay { get; init; }
    public string ProfileId { get; init; } = "preview";
    public MobileListenerOptions? MobileListener { get; init; }
    public string Address => $"http://127.0.0.1:{Port}";
    public string LogDirectory => Path.Combine(StateDirectory, "host-logs");

    public void Validate()
    {
        if (Schema != 2 || Port < 1024 || Port > 65535 || string.IsNullOrWhiteSpace(ProfileId) || ProfileId.Length > 64)
            throw new InvalidOperationException("Invalid bridge configuration.");
        if (NativeObservationMode is not ("desktop" or "shared") || NativeEnabled && NativeObservationMode == "shared" && !StartDaemon)
            throw new InvalidOperationException("Shared Desktop mode requires a managed App Server.");
        if (ProtectedStateDirectories.Length < 1) throw new InvalidOperationException("Explicit current tray state exclusion is required.");
        foreach (var value in new[] { StateDirectory, RuntimeDirectory, CodexExecutable, CodexHome, ProtectedStateDirectory }.Concat(ProtectedStateDirectories))
            if (!Path.IsPathFullyQualified(value) || value.Any(char.IsControl)) throw new InvalidOperationException("Bridge paths must be absolute.");
        foreach (var value in new[] { StateDirectory, LogDirectory, RuntimeDirectory, ProtectedStateDirectory }.Concat(ProtectedStateDirectories)) RejectLinkedAncestors(value);
        if (Preview && (Port is 8787 or 8789 or 8790 or 8791 || Port == ProtectedPort || new[] { ProtectedStateDirectory }.Concat(ProtectedStateDirectories).Any(directory => Overlap(StateDirectory, directory))))
            throw new InvalidOperationException("Preview cannot use the production port or state directory.");
        if (!Preview && (Port != ProtectedPort || !Same(StateDirectory, ProtectedStateDirectory)
            || ProtectedStateDirectories.Any(directory => Overlap(StateDirectory, directory))))
            throw new InvalidOperationException("Production must use its exact declared target and preserve other deployments.");
        if (Overlap(StateDirectory, RuntimeDirectory)) throw new InvalidOperationException("Runtime and private state directories must be separate.");
        MobileListener?.Validate();
    }

    internal static void RejectLinkedAncestors(string value)
    {
        for (var directory = new DirectoryInfo(Path.GetFullPath(value)); directory is not null; directory = directory.Parent)
            if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Bridge paths must not contain junctions or symbolic links.");
    }

    private static bool Overlap(string first, string second)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var a = Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var b = Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return a.StartsWith(b, comparison) || b.StartsWith(a, comparison);
    }
    private static bool Same(string first, string second) => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static HostSettings Load(string path)
    {
        if (new FileInfo(path).Length > 32768) throw new InvalidOperationException("Bridge configuration exceeds its size budget.");
        var settings = JsonSerializer.Deserialize<HostSettings>(File.ReadAllText(path), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Bridge configuration is missing.");
        settings.Validate(); return settings;
    }
}
