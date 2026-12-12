using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CodexMobile.Core;
using CodexMobile.Core.History;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Media;

namespace CodexMobile.Infrastructure.Codex.History;

public sealed record MediaRoots([property: JsonIgnore] string UploadsDirectory, [property: JsonIgnore] string? CodexHome = null,
    [property: JsonIgnore] string? DesktopTempDirectory = null)
{ public override string ToString() => nameof(MediaRoots); }
public sealed record MediaContent([property: JsonIgnore] byte[] Data, string Name, string MimeType)
{ public override string ToString() => nameof(MediaContent); }

/// <summary>Consumes server-resolved native provenance, never a path from an HTTP request.</summary>
public static class HistoricalMediaReader
{
    public const int MaximumBytes = 8 * 1024 * 1024;
    private const string Uuid = "[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}";
    internal static ApiFault Unavailable() => new(404, "attachment_unavailable", "The original attachment is missing or is outside supported attachment storage.");
    private static ApiFault TooLarge() => new(413, "attachment_too_large", "This attachment exceeds the 8 MiB viewing limit.");
    private static bool Match(string value, string pattern) => Regex.IsMatch(value, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    internal static string Normalize(string value) => OperatingSystem.IsWindows() ? LegacyText.Lower(value) : value;
    private static string Root(string value) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
    internal static bool Inside(string root, string file) => Normalize(file).StartsWith(Normalize(root) + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    public static bool SafeLocalPath(string value) => value.Length is > 0 and <= 4096
        && (OperatingSystem.IsWindows() ? value[0] is '/' or '\\' || value.Length > 2 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] is '/' or '\\' : value[0] == '/')
        && !(value.Length > 1 && value[0] is '/' or '\\' && value[1] is '/' or '\\')
        && !AttachmentText.Controls(value) && !value[(OperatingSystem.IsWindows() ? Math.Min(2, value.Length) : 0)..].Contains(':')
        && !value.Split(['/', '\\']).Contains("..");

    public static Task<MediaContent> ReadAsync(NativeAttachment attachment, MediaRoots roots, string? cwd = null, CancellationToken cancellationToken = default)
        => ReadAsync(attachment, roots, cwd, null, cancellationToken);

    internal static async Task<MediaContent> ReadAsync(NativeAttachment attachment, MediaRoots roots, string? cwd, string? threadId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var descriptor = attachment.Descriptor; var source = attachment.Source;
        if (!descriptor.CanOpen || source.Type == "unavailable") throw Unavailable();
        byte[] data;
        if (source.Type == "data")
        {
            var prefix = Regex.Match(source.Value, descriptor.Kind == "image" ? @"^data:image/(?:png|jpeg|gif|webp);base64," : @"^data:application/octet-stream;base64,", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            if (!prefix.Success) throw Unavailable();
            var encoded = source.Value.AsSpan(prefix.Length);
            if (encoded.Length > ((MaximumBytes + 2) / 3) * 4) throw TooLarge();
            // Convert.FromBase64String tolerates whitespace; the legacy wire contract does not.
            if (encoded.Length == 0 || encoded.Length % 4 != 0 || encoded.ContainsAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789+/=")) throw Unavailable();
            try { data = Convert.FromBase64String(encoded.ToString()); } catch (FormatException) { throw Unavailable(); }
            if (!encoded.SequenceEqual(Convert.ToBase64String(data))) throw Unavailable();
        }
        else
        {
            try
            {
                using var opened = Open(attachment, roots, cwd, threadId);
                if (opened.Length > MaximumBytes) throw TooLarge();
                data = await opened.ReadAsync(MaximumBytes, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (FileFailure(error)) { throw Unavailable(); }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (data.Length > MaximumBytes) throw TooLarge();
        if (source.Type == "visualization" && descriptor.Kind == "file") return new(data, descriptor.Name, "text/html");
        var image = ImageMime(data);
        if (descriptor.Kind == "image" && image is null) throw new ApiFault(415, "attachment_format_unsupported", "This image is not a supported PNG, JPEG, GIF or WebP file.");
        var mime = descriptor.Kind == "image" ? image! : data.AsSpan().StartsWith("%PDF-"u8) ? "application/pdf" : "application/octet-stream";
        if (descriptor.Kind == "file" && Match(descriptor.Name, @"\.(txt|log|md|json|csv|yaml|yml|ts|tsx|js|jsx|cjs|mjs|kt|java|cs|py|xml|toml|sh|ps1)$") && !data.Contains((byte)0))
        {
            try { _ = new UTF8Encoding(false, true).GetCharCount(data); mime = "text/plain; charset=utf-8"; } catch (DecoderFallbackException) { }
        }
        return new(data, descriptor.Name, mime);
    }

    internal static async Task UseDownloadAsync(NativeAttachment attachment, MediaRoots roots, string? cwd, string threadId,
        Func<Task> verify, Func<Task> verifyTransfer, Action checkScope, Func<AttachmentDownload, CancellationToken, Task> use, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var descriptor = attachment.Descriptor;
        if (!descriptor.CanOpen || attachment.Source.Type == "unavailable") throw Unavailable();
        if (attachment.Source.Type == "data")
        {
            var content = await ReadAsync(attachment, roots, cwd, ct).ConfigureAwait(false);
            await verify().ConfigureAwait(false);
            await use(new(new(content.Name, content.Data.LongLength), destination => destination.WriteAsync(content.Data.AsMemory(), ct).AsTask()), ct).ConfigureAwait(false);
            return;
        }

        try
        {
            using var opened = Open(attachment, roots, cwd, threadId);
            if (descriptor.Kind == "image")
            {
                var signature = new byte[(int)Math.Min(24, opened.Length)];
                var offset = 0;
                while (offset < signature.Length)
                {
                    var count = await opened.ReadAtAsync(signature.AsMemory(offset), offset, ct).ConfigureAwait(false);
                    if (count == 0) throw Unavailable();
                    offset += count;
                }
                if (ImageMime(signature) is null) throw new ApiFault(415, "attachment_format_unsupported", "This image is not a supported PNG, JPEG, GIF or WebP file.");
            }
            await verify().ConfigureAwait(false);
            opened.RequireUnchanged();
            await use(new(new(descriptor.Name, opened.Length), destination => opened.CopyToAsync(destination, verifyTransfer, checkScope, ct)), ct).ConfigureAwait(false);
        }
        catch (Exception error) when (FileFailure(error)) { throw Unavailable(); }
    }

    private static bool FileFailure(Exception error) => error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception;

    private static StableMediaFile Open(NativeAttachment attachment, MediaRoots roots, string? cwd, string? threadId)
    {
        var descriptor = attachment.Descriptor;
        var source = attachment.Source;
        if (source.Type == "visualization")
        {
            if (descriptor.Kind is not ("file" or "image") || AssistantVisualizations.Root(roots.CodexHome) is not { } visualizationRoot ||
                AssistantVisualizations.ResolvePath(source.Value, roots.CodexHome, threadId, image: descriptor.Kind == "image") is not { } visualizationFile)
                throw Unavailable();
            return StableMediaFile.Open(visualizationRoot, visualizationFile, requireSingleLink: true);
        }
        if (source.Type != "file" || !SafeLocalPath(source.Value)) throw Unavailable();
        var file = Path.GetFullPath(source.Value); var candidates = new List<string> { Root(roots.UploadsDirectory) };
        if (attachment.ImageView && descriptor.Kind == "image" && cwd is not null && SafeLocalPath(cwd)) candidates.Add(Root(cwd));
        if (attachment.WorkspaceLink && cwd is not null && descriptor.LinkTarget is not null && AttachmentPaths.WorkspaceFile(descriptor.LinkTarget, cwd) == file) candidates.Add(Root(cwd));
        var home = roots.CodexHome ?? Environment.GetEnvironmentVariable("CODEX_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        var managed = new List<string> { Path.Combine(home, "attachments") };
        if (cwd is not null && SafeLocalPath(cwd)) managed.Add(Path.Combine(cwd, ".codex-attachments"));
        foreach (var directory in managed)
        {
            var candidate = Root(directory);
            if (Inside(candidate, file) && Match(Path.GetRelativePath(candidate, file), "^" + Uuid + @"[\\/](" + Uuid + @"[\\/])?[^\\/]+$")) candidates.Add(candidate);
        }
        var context = new AttachmentContext(DesktopTempDirectory: roots.DesktopTempDirectory);
        if (descriptor.Kind == "image" && AttachmentPaths.ManagedClipboard(file, context)) candidates.Add(Path.GetDirectoryName(file)!);
        var root = candidates.Find(candidate => Inside(candidate, file)) ?? throw Unavailable();
        return StableMediaFile.Open(root, file);
    }

    public static string? ImageMime(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 24 && data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) && Ascii(data.Slice(12, 4), "IHDR"u8)) return "image/png";
        if (data.Length >= 4 && data[0] == 255 && data[1] == 216 && data[2] == 255) return "image/jpeg";
        if (data.Length >= 13 && (Ascii(data[..6], "GIF87a"u8) || Ascii(data[..6], "GIF89a"u8))) return "image/gif";
        if (data.Length >= 16 && Ascii(data[..4], "RIFF"u8) && Ascii(data.Slice(8, 4), "WEBP"u8) && Ascii(data.Slice(12, 3), "VP8"u8) && (data[15] & 127) is 32 or 76 or 88) return "image/webp";
        return null;
    }
    // Node Buffer.toString('ascii') masks the high bit; preserve the exact legacy
    // signature predicate without changing any bytes returned to the client.
    private static bool Ascii(ReadOnlySpan<byte> value, ReadOnlySpan<byte> expected)
    {
        for (var index = 0; index < value.Length; index++) if ((value[index] & 127) != expected[index]) return false;
        return true;
    }
}
