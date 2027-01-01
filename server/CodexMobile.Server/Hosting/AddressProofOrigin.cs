using System.Text.Json;
using CodexMobile.Infrastructure.Persistence;

namespace CodexMobile.Server.Hosting;

internal static class AddressProofOrigin
{
    public static string? Read(ServerSettings settings)
    {
        if (settings.PublicOrigin is { } configured)
            return Normalize(configured, allowLoopbackHttp: settings.DeploymentMode == ServerDeploymentMode.Preview);
        if (!OperatingSystem.IsWindows() || settings.DeploymentMode != ServerDeploymentMode.Production || !settings.HostControlEnabled)
            return null;

        // Setup changes launch.json in place without restarting the Bridge.
        // Read it at the time of the proof and require this server's saved state.
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(local)) return null;
        var root = Path.Combine(local, "CodexMobile", "Windows");
        var path = Path.Combine(root, "launch.json");
        try
        {
            PrivateDirectory.RejectLinks(root);
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return null;
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length is < 2 or > 32768) return null;
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1) return null;
            var json = bytes.AsMemory(bytes.AsSpan().StartsWith("\ufeff"u8) ? 3 : 0);
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
            var descriptor = document.RootElement;
            if (descriptor.ValueKind != JsonValueKind.Object || !descriptor.TryGetProperty("schema", out var schema) ||
                schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) || version != 1 ||
                !SameWindowsPath(Text(descriptor, "settings"), Path.Combine(root, "bridge.settings.json")) ||
                !SameWindowsPath(Text(descriptor, "stateDirectory"), settings.StateDirectory)) return null;
            return Text(descriptor, "origin") is { } origin ? Normalize(origin, allowLoopbackHttp: false) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static string? Normalize(string value, bool allowLoopbackHttp)
    {
        value = value.Trim();
        var schemeSeparator = value.IndexOf("://", StringComparison.Ordinal);
        if (value.Length is < 8 or > 2048 || schemeSeparator < 0 || value.Any(char.IsWhiteSpace) || value.IndexOfAny(['?', '#', '@', '\\', '%']) >= 0 ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || !uri.IsWellFormedOriginalString() ||
            uri.Host.Length == 0 || uri.Port <= 0 || uri.AbsolutePath != "/") return null;
        var path = value.IndexOf('/', schemeSeparator + 3);
        if (path >= 0 && path != value.Length - 1) return null;
        if (uri.Scheme != Uri.UriSchemeHttps && !(allowLoopbackHttp && uri.Scheme == Uri.UriSchemeHttp &&
            uri.Host is ("localhost" or "127.0.0.1" or "10.0.2.2"))) return null;
        var host = uri.IdnHost.ToLowerInvariant();
        if (uri.HostNameType == UriHostNameType.IPv6) host = "[" + host.Trim('[', ']') + "]";
        var port = uri.IsDefaultPort ? "" : FormattableString.Invariant($":{uri.Port}");
        return uri.Scheme + "://" + host + port;
    }

    private static string? Text(JsonElement value, string name) =>
        value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static bool SameWindowsPath(string? candidate, string expected) => candidate is not null &&
        Path.IsPathFullyQualified(candidate) && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(expected)), StringComparison.OrdinalIgnoreCase);
}
