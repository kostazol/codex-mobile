namespace CodexMobile.Infrastructure.Codex.Chats;

/// <summary>Resolve the server-known workspace directory, including supported linked parent components.</summary>
internal static class ProjectDirectories
{
    internal static string Real(string path)
    {
        var links = 40; return Resolve(Path.GetFullPath(path), ref links);
    }
    private static string Resolve(string path, ref int links)
    {
        var current = Path.GetPathRoot(path) ?? throw new IOException("A workspace root is required.");
        foreach (var component in path[current.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = new DirectoryInfo(Path.Combine(current, component)); if (!directory.Exists) throw new DirectoryNotFoundException();
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                if (--links < 0 || directory.ResolveLinkTarget(false) is not { } target) throw new IOException("Workspace link resolution failed.");
                current = Resolve(Path.GetFullPath(target.FullName), ref links);
            }
            else current = directory.FullName;
        }
        if (!Directory.Exists(current)) throw new DirectoryNotFoundException();
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(current));
    }
    internal static bool Same(string left, string right) => string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
