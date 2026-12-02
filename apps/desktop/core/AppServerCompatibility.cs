using System.Text.Json;
using System.Text.RegularExpressions;

namespace CodexMobile.Host;

public sealed record AppServerCompatibility(string Version, string Sha256)
{
    public const string FileName = "app-server-compatibility.json";
    internal const int MaximumBytes = 1024;
    private static readonly Regex VersionFormat = new(@"\A(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static AppServerCompatibility? Parse(JsonElement document)
    {
        if (document.ValueKind != JsonValueKind.Object ||
            !document.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal)
                .SequenceEqual(new[] { "schema", "sha256", "version" }, StringComparer.Ordinal) ||
            document.GetProperty("schema") is not { ValueKind: JsonValueKind.Number } schema ||
            !schema.TryGetInt32(out var revision) || revision != 1 ||
            document.GetProperty("version") is not { ValueKind: JsonValueKind.String } versionNode ||
            versionNode.GetString() is not { Length: <= 17 } version || !VersionFormat.IsMatch(version) ||
            document.GetProperty("sha256") is not { ValueKind: JsonValueKind.String } hashNode ||
            hashNode.GetString() is not { Length: 64 } hash || !hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
            return null;
        return new(version, hash);
    }

    public static AppServerCompatibility? LoadInstalled()
    {
        try
        {
            var file = new FileInfo(Path.Combine(AppContext.BaseDirectory, FileName));
            if (!file.Exists || file.Length is < 1 or > MaximumBytes || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            using var stream = file.OpenRead();
            if (stream.Length is < 1 or > MaximumBytes) return null;
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 4 });
            return Parse(document.RootElement);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
