using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace CodexMobile.Infrastructure.Persistence;

public static class PrivateDirectory
{
    public static string Normalize(string directory)
    {
        if (!Path.IsPathFullyQualified(directory) || directory.Any(char.IsControl)) throw new InvalidDataException("A private absolute directory is required.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        RejectLinks(root);
        return root;
    }
    public static void RejectLinks(string path)
    {
        for (var node = new DirectoryInfo(path); node is not null; node = node.Parent)
            if (node.Exists && (node.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked private state paths are not allowed.");
    }
    public static string Secure(string directory)
    {
        var root = Normalize(directory);
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(root);
            using var user = WindowsIdentity.GetCurrent();
            var sid = user.User ?? throw new InvalidOperationException("Cannot determine the private state owner.");
            var security = new DirectorySecurity(); security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(root).SetAccessControl(security);
        }
        else if (OperatingSystem.IsLinux())
        {
            Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        else if (OperatingSystem.IsMacOS())
        {
            Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            DarwinFileSystem.SecureDirectory(root);
        }
        else throw new PlatformNotSupportedException("Server private-state policy supports Windows, Linux and macOS.");
        return root;
    }
    public static bool Overlaps(string first, string second)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        static string Boundary(string path)
        {
            var full = Normalize(path);
            if (OperatingSystem.IsMacOS()) full = full.Normalize(NormalizationForm.FormD);
            return Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar;
        }
        var a = Boundary(first); var b = Boundary(second);
        return a.StartsWith(b, comparison) || b.StartsWith(a, comparison);
    }
}
