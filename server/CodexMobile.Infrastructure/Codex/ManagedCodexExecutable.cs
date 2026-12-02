using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Resolves the package's current release without retaining its mutable junction.</summary>
public sealed class ManagedCodexExecutable(string configured, string codexHome)
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly string FileName = OperatingSystem.IsWindows() ? "codex.exe" : "codex";
    private readonly string? package = UsesManagedPackage(configured, codexHome) ? PackagePath(codexHome) : null;

    public static bool UsesManagedPackage(string executable, string codexHome)
    {
        if (!Path.IsPathFullyQualified(executable) || !Path.IsPathFullyQualified(codexHome) ||
            executable.Any(char.IsControl) || codexHome.Any(char.IsControl)) return false;
        var parts = Path.GetRelativePath(PackagePath(codexHome), executable).Split(Path.DirectorySeparatorChar);
        return parts.Length >= 3 && Same(parts[^2], "bin") && Same(parts[^1], FileName) &&
            (parts.Length == 3 && Same(parts[0], "current") || parts.Length == 4 && Same(parts[0], "releases"));
    }

    public string Resolve()
    {
        if (package is null) return configured;
        try
        {
            var root = new DirectoryInfo(package);
            var releases = new DirectoryInfo(Path.Combine(package, "releases"));
            if (!OrdinaryDirectory(root.Parent!) || !OrdinaryDirectory(root) || !OrdinaryDirectory(releases) ||
                new DirectoryInfo(Path.Combine(package, "current")).ResolveLinkTarget(false) is not DirectoryInfo release ||
                !Same(release.Parent?.FullName, releases.FullName) || !OrdinaryDirectory(release))
                throw Unavailable();
            var bin = new DirectoryInfo(Path.Combine(release.FullName, "bin"));
            var executable = new FileInfo(Path.Combine(bin.FullName, FileName));
            if (!OrdinaryDirectory(bin) || !executable.Exists || (executable.Attributes & FileAttributes.ReparsePoint) != 0)
                throw Unavailable();
            return executable.FullName;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw Unavailable();
        }
    }

    private static string PackagePath(string home) => Path.GetFullPath(Path.Combine(home, "packages", "app-server-daemon"));
    private static bool Same(string? first, string second) => string.Equals(first, second, PathComparison);
    private static bool OrdinaryDirectory(DirectoryInfo directory) => directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) == 0;
    private static ApiFault Unavailable() => new(503, "codex_unavailable", "The current managed Codex executable is unavailable. Reconnection will retry.", true);
}
