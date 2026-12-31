using System.Text;

namespace CodexMobile.Infrastructure.Codex;

public static class CodexLbKey
{
    internal const string Variable = "CODEXLB_API_KEY";
    private const int MaxEnvBytes = 64 * 1024;

    public static string? Read(string codexHome)
    {
        var environment = Environment.GetEnvironmentVariable(Variable);
        try
        {
            using var file = File.OpenRead(Path.Combine(codexHome, ".env"));
            var bytes = new byte[MaxEnvBytes + 1];
            var length = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            return length > MaxEnvBytes ? null : Select(environment, Encoding.UTF8.GetString(bytes, 0, length));
        }
        catch (FileNotFoundException) { return IsValid(environment) ? environment : null; }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal static string? Select(string? environment, string file)
    {
        using var lines = new StringReader(file.TrimStart('\uFEFF'));
        string? stored = null;
        while (lines.ReadLine() is { } line)
        {
            var assignment = line.Trim();
            if (assignment.StartsWith("export ", StringComparison.Ordinal)) assignment = assignment[7..].TrimStart();
            var equals = assignment.IndexOf('=');
            if (equals < 0 || !assignment.AsSpan(0, equals).Trim().Equals(Variable, OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                continue;
            if (stored is not null) return null;
            var value = assignment[(equals + 1)..].Split('#', 2)[0].Trim();
            if (value.Length >= 2 && value[0] is '\'' or '"' && value[^1] == value[0]) value = value[1..^1];
            if (!IsValid(value)) return null;
            stored = value;
        }
        // The launcher and the managed App Server can inherit different process environments.
        // If both local sources exist, use a key only when they agree.
        var selected = environment ?? stored;
        return IsValid(selected) && (stored is null || stored == selected) ? selected : null;
    }

    internal static bool IsValid(string? value) => value is { Length: > 0 and <= 512 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or '~' or '+' or '/' or '=');
}
