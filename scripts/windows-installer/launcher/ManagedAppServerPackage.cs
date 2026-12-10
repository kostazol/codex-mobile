using System.Security.Cryptography;
using System.Text.RegularExpressions;

internal sealed record AppServerSelection(string Executable, Version Version, long Size, DateTime LastWriteUtc);

internal sealed record ManagedAppServerPackage(AppServerSelection Selection, string Sha256)
{
    private const string ReleaseSuffix = "-x86_64-pc-windows-msvc";
    private const uint MountPointTag = 0xA0000003;
    private const string LegacySha256 = "3f42b12274b353ecb3ec555e6c8d0a43f6c6cb29c3a546179bc12dee4855deb6";
    private static readonly Regex StableVersion = new(@"\A(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal string Executable => Selection.Executable;
    internal Version Version => Selection.Version;

    internal static ManagedAppServerPackage Read(string home) => Read(Resolve(home));

    private static AppServerSelection Resolve(string home)
    {
        var root = new DirectoryInfo(Path.Combine(home, "packages", "app-server-daemon"));
        var releases = new DirectoryInfo(Path.Combine(root.FullName, "releases"));
        var selected = new DirectoryInfo(Path.Combine(root.FullName, "current"));
        if (!OrdinaryDirectory(root.Parent!) || !OrdinaryDirectory(root) || !OrdinaryDirectory(releases) || !IsJunction(selected) ||
            selected.ResolveLinkTarget(false) is not DirectoryInfo release ||
            !string.Equals(release.Parent?.FullName, releases.FullName, StringComparison.OrdinalIgnoreCase) ||
            !OrdinaryDirectory(release) || !release.Name.EndsWith(ReleaseSuffix, StringComparison.Ordinal) ||
            ParseVersion(release.Name[..^ReleaseSuffix.Length]) is not { } version)
            throw new InvalidDataException("The selected App Server release or architecture could not be verified.");

        var bin = new DirectoryInfo(Path.Combine(release.FullName, "bin"));
        var executable = new FileInfo(Path.Combine(bin.FullName, "codex.exe"));
        if (!OrdinaryDirectory(bin) || !executable.Exists || (executable.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("The selected App Server executable is unavailable.");
        return new AppServerSelection(executable.FullName, version, executable.Length, executable.LastWriteTimeUtc);
    }

    private static ManagedAppServerPackage Read(AppServerSelection selected)
    {
        using var bytes = File.OpenRead(selected.Executable);
        return new ManagedAppServerPackage(selected, Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    internal Func<string> CreateProxyExecutableResolver(string home, Version? testedVersion, string testedSha256)
    {
        var cached = this;
        var sync = new object();
        return () =>
        {
            lock (sync)
            {
                var selection = Resolve(home);
                if (selection != cached.Selection)
                {
                    var selected = Read(selection);
                    selected.IsUntested(testedVersion, testedSha256, requireTestedPackage: false);
                    cached = selected;
                }
                return cached.Executable;
            }
        };
    }

    internal bool IsUntested(Version? testedVersion, string testedSha256, bool requireTestedPackage)
    {
        if (!ValidSha256(testedSha256))
            throw new InvalidDataException("The tested App Server identity is invalid.");
        var sameDigest = SameDigest(Sha256, testedSha256);
        if (sameDigest && (testedVersion is null || Version == testedVersion)) return false;
        if (!sameDigest && !requireTestedPackage && testedVersion is not null && Version > testedVersion) return true;
        throw new InvalidDataException("The selected App Server does not match the tested identity or a newer managed release.");
    }

    internal static Version? ParseVersion(string? text) =>
        text is not null && StableVersion.IsMatch(text) ? System.Version.Parse(text) : null;

    internal static Version? LegacyTestedVersion(string sha256) =>
        SameDigest(sha256, LegacySha256) ? new Version(0, 172, 0) : null;

    internal static bool ValidSha256(string? value) => value is { Length: 64 } &&
        value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');

    internal static bool SameDigest(string first, string second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private static bool OrdinaryDirectory(DirectoryInfo directory) =>
        directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) == 0;

    private static bool IsJunction(DirectoryInfo directory)
    {
        const FileAttributes junction = FileAttributes.Directory | FileAttributes.ReparsePoint;
        var (attributes, tag) = WindowsFileReparsePoint.Read(directory.FullName);
        return (attributes & junction) == junction && tag == MountPointTag;
    }
}
