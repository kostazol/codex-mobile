using System.Text.RegularExpressions;
using System.Text;
using System.Text.Json.Serialization;
using CodexMobile.Infrastructure.Codex.Catalog;

namespace CodexMobile.Infrastructure.Codex.History;

public sealed record AttachmentContext([property: JsonIgnore] string? Cwd = null, [property: JsonIgnore] string? UploadsDirectory = null,
    [property: JsonIgnore] string? CodexHome = null, [property: JsonIgnore] string? DesktopTempDirectory = null,
    [property: JsonIgnore] string? ThreadId = null)
{ public override string ToString() => nameof(AttachmentContext); }

internal static class AttachmentPaths
{
    private const string Uuid = "[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}";
    internal static bool Match(string value, string pattern) => Regex.IsMatch(value, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    internal static bool AbsoluteNative(string value) => value.Length > 1 && (value[0] == '/' && value[1] != '/' || value.Length > 2 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] is '/' or '\\');
    private static bool PlatformAbsolute(string value) => OperatingSystem.IsWindows() ? value.Length > 0 && (value[0] is '/' or '\\' || value.Length > 2 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] is '/' or '\\') : value.StartsWith('/');
    private static bool NetworkPrefix(string value) => value.Length > 1 && value[0] is '/' or '\\' && value[1] is '/' or '\\';
    internal static string Full(string value) => Path.GetFullPath(value);
    private static string Home(AttachmentContext context) => context.CodexHome ?? Environment.GetEnvironmentVariable("CODEX_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    internal static bool ManagedUpload(string value, AttachmentContext context)
    {
        if (context.UploadsDirectory is null || AttachmentText.Controls(value, false) || value.Split(['/', '\\']).Any(part => part is "." or "..")) return false;
        var path = value.Replace('\\', '/'); var root = Full(context.UploadsDirectory).Replace('\\', '/').TrimEnd('/') + '/';
        if (OperatingSystem.IsWindows()) { path = LegacyText.Lower(path); root = LegacyText.Lower(root); }
        return path.StartsWith(root, StringComparison.Ordinal) && Match(path[root.Length..], "^" + Uuid + "-[^/:]+$");
    }
    internal static bool ManagedText(string value, AttachmentContext context)
    {
        if (!AbsoluteNative(value) || AttachmentText.Controls(value, false) || value.Split(['/', '\\']).Any(part => part is "." or "..")) return false;
        if (ManagedUpload(value, context)) return true;
        var normalized = value.Replace('\\', '/'); var home = Home(context).Replace('\\', '/'); var project = context.Cwd?.Replace('\\', '/').TrimEnd('/') + "/.codex-attachments/";
        var lower = LegacyText.Lower(normalized); string? relative = null;
        if (lower.StartsWith(LegacyText.Lower(home) + "/attachments/", StringComparison.Ordinal)) relative = normalized[(home.Length + "/attachments/".Length)..];
        else if (context.Cwd is not null && lower.StartsWith(LegacyText.Lower(project), StringComparison.Ordinal)) relative = normalized[project.Length..];
        return relative is { Length: > 0 } && Match(relative, "^" + Uuid + "/(" + Uuid + "/)?[^/:]+$");
    }
    internal static bool ManagedClipboard(string value, AttachmentContext context)
    {
        if (value.Length > 4096 || !PlatformAbsolute(value) || NetworkPrefix(value) || AttachmentText.Controls(value) || value[(OperatingSystem.IsWindows() ? Math.Min(2, value.Length) : 0)..].Contains(':') || value.Split(['/', '\\']).Contains("..")) return false;
        var temp = context.DesktopTempDirectory ?? (OperatingSystem.IsWindows() ? Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Local"), "Temp") : Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar));
        var canonical = Path.TrimEndingDirectorySeparator(Full(value)); var parent = Path.GetDirectoryName(canonical); var root = Path.TrimEndingDirectorySeparator(Full(temp));
        var same = OperatingSystem.IsWindows() ? LegacyText.Lower(parent ?? "") == LegacyText.Lower(root) : parent == root;
        return same && Match(Path.GetFileName(canonical), "^codex-clipboard-" + Uuid + "\\.(png|jpe?g|gif|webp)$");
    }
    internal static string WindowsBaseName(string value)
    {
        var path = value.Replace('/', '\\').TrimEnd('\\'); var start = path.LastIndexOf('\\') + 1;
        if (start == 0 && path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':') start = 2;
        return path[start..];
    }
    internal static string? Mime(string name)
    {
        var dot = name.LastIndexOf('.'); if (dot <= 0) return null;
        return name[dot..].ToLowerInvariant() switch { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", _ => null };
    }
    internal static string? WorkspaceFile(string target, string? cwd)
    {
        if (cwd is null || !PlatformAbsolute(cwd) || target.Length > 4096 || AttachmentText.Controls(target)) return null;
        string value;
        try
        {
            target = Regex.Replace(target, @"(?:#L[0-9]+(?:C[0-9]+)?|:[0-9]+(?::[0-9]+)?)$", "", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            var decoded = new StringBuilder(target.Length); var utf8 = new UTF8Encoding(false, true);
            for (var index = 0; index < target.Length;)
            {
                if (target[index] != '%') { decoded.Append(target[index++]); continue; }
                var bytes = new List<byte>();
                while (index < target.Length && target[index] == '%')
                {
                    if (index + 2 >= target.Length || !Uri.IsHexDigit(target[index + 1]) || !Uri.IsHexDigit(target[index + 2])) return null;
                    bytes.Add(Convert.ToByte(target.Substring(index + 1, 2), 16)); index += 3;
                }
                decoded.Append(utf8.GetString(bytes.ToArray()));
            }
            value = decoded.ToString();
            if (OperatingSystem.IsWindows() && value.Length > 3 && value[0] == '/' && char.IsAsciiLetter(value[1]) && value[2] == ':' && value[3] == '/')
                value = value[1..];
            if (Match(value, @"^(?![a-z]:[\\/])[a-z][a-z0-9_+.-]*:") || NetworkPrefix(value)) return null;
            var root = Full(cwd); var file = Path.GetFullPath(value, root); var relative = Path.GetRelativePath(root, file);
            if (relative == "." || relative.Length == 0 || relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) || relative.Contains(':')) return null;
            if (relative.Split(['/', '\\']).Any(part => Match(part, @"^\.(git|ssh|aws|codex|local)$|^\.env(?:\.|$)|^(?:auth|credentials|secrets)(?:\.|$)|\.(?:pem|key|p12|pfx)$"))) return null;
            return file;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException or UriFormatException) { return null; }
    }
}
