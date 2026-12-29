using System.Globalization;
using System.Text;
using System.Text.Json;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.History;

internal static class AssistantVisualizations
{
    private const string Marker = "\uE200visualize\uE202";
    private const char EndMarker = '\uE201';
    private const int MaximumPathLength = 4096;
    private const int MaximumDirectiveLength = 8192;

    private sealed record Reference(int Start, int Length, string Path)
    {
        internal string Target { get; } = "codex-visualization:" + Hash(Path);
        internal string Name { get; } = HtmlName(AttachmentPaths.WindowsBaseName(Path)) is { } name ? name : "visualization.html";
    }

    internal static string? Root(string? codexHome)
    {
        if (codexHome is null || !HistoricalMediaReader.SafeLocalPath(codexHome) || !Path.IsPathFullyQualified(codexHome)) return null;
        try { return Path.Combine(Path.GetFullPath(codexHome), "visualizations"); }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    internal static string? ResolvePath(string path, string? codexHome, string? threadId, bool image = false)
    {
        var root = Root(codexHome);
        if (OperatingSystem.IsWindows() && path.Length > 3 && path[0] == '/' && char.IsAsciiLetter(path[1]) && path[2] == ':' && path[3] == '/')
            path = path[1..];
        if (root is null || !Guid.TryParseExact(threadId, "D", out _) || !HistoricalMediaReader.SafeLocalPath(path) ||
            !Path.IsPathFullyQualified(path) || path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Contains(".")) return null;
        try
        {
            var file = Path.GetFullPath(path);
            var parts = Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar);
            if (parts.Length != 5 || parts[3] != threadId || !SafeName(parts[4])) return null;
            if (image ? AttachmentPaths.Mime(parts[4]) is null : HtmlName(parts[4]) is null) return null;
            return DateOnly.TryParseExact(string.Join('/', parts, 0, 3), "yyyy/MM/dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _) ? file : null;
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return null; }
    }

    private static bool SafeName(string name) => name.Length is > 0 and <= 160 &&
        name == name.Trim() && name.IndexOfAny(['<', '>', ':', '"', '/', '\\', '|', '?', '*', '\uE200', '\uE201', '\uE202']) < 0 &&
        !AttachmentText.Controls(name);

    private static string? HtmlName(string name) => SafeName(name) && name.Length > 5 &&
        name.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ? name : null;

    internal static IEnumerable<NativeAttachment> Attachments(string itemId, string text, AttachmentContext context)
    {
        if (itemId.Length is 0 or > 512) yield break;
        foreach (var reference in References(text).DistinctBy(value => value.Target))
        {
            if (ResolvePath(reference.Path, context.CodexHome, context.ThreadId) is not { } path) continue;
            var id = Hash(new[] { itemId, "visualization", reference.Target });
            yield return new(new(id, itemId, reference.Name, "file", null, true, null) { LinkTarget = reference.Target }, new("visualization", path));
        }
    }

    internal static string Render(string text, IReadOnlySet<string> allowed)
    {
        var references = References(text);
        if (references.Count == 0) return text;
        var output = new StringBuilder(text.Length);
        var index = 0;
        foreach (var reference in references)
        {
            output.Append(text, index, reference.Start - index);
            var link = allowed.Contains(reference.Target);
            if (link) output.Append('[');
            foreach (var character in reference.Name)
            {
                if ("\\`*_[]()~&<>|#+!".Contains(character)) output.Append("&#").Append((int)character).Append(';');
                else output.Append(character);
            }
            if (link) output.Append("](<").Append(reference.Target).Append(">)");
            index = reference.Start + reference.Length;
        }
        return output.Append(text, index, text.Length - index).ToString();
    }

    // Marker payloads are never a source of ordinary Markdown workspace links.
    internal static string MaskLiterals(string text)
    {
        var start = text.IndexOf(Marker, StringComparison.Ordinal);
        if (start < 0) return text;
        var output = new StringBuilder(text.Length);
        var index = 0;
        do
        {
            output.Append(text, index, start - index);
            var payloadStart = start + Marker.Length;
            var lineEnd = text.IndexOfAny(['\r', '\n'], payloadStart);
            if (lineEnd < 0) lineEnd = text.Length;
            var close = text.IndexOf(EndMarker, payloadStart, lineEnd - payloadStart);
            var end = close < 0 ? lineEnd : close + 1;
            output.Append(' ', end - start);
            index = end;
            start = text.IndexOf(Marker, index, StringComparison.Ordinal);
        } while (start >= 0);
        return output.Append(text, index, text.Length - index).ToString();
    }

    private static List<Reference> References(string text)
    {
        var found = new List<Reference>();
        if (!text.Contains(Marker, StringComparison.Ordinal)) return found;
        var index = 0;
        var fence = '\0';
        var fenceLength = 0;
        var inlineLength = 0;
        while (index < text.Length)
        {
            var start = index;
            var newline = text.IndexOf('\n', start);
            index = newline < 0 ? text.Length : newline + 1;
            var line = text.AsSpan(start, (newline < 0 ? index : newline) - start).TrimEnd();
            var body = line.TrimStart(' ');
            var indent = line.Length - body.Length;
            if (body.IsEmpty) { inlineLength = 0; continue; }

            var delimiter = body[0];
            var run = delimiter is '`' or '~' ? RunLength(body, delimiter) : 0;
            if (fenceLength > 0)
            {
                if (indent <= 3 && delimiter == fence && run >= fenceLength && body[run..].Trim().IsEmpty) fenceLength = 0;
                continue;
            }
            if (indent <= 3 && run >= 3 && (delimiter == '~' || !body[run..].Contains('`')))
            { fence = delimiter; fenceLength = run; inlineLength = 0; continue; }

            if (indent <= 3 && inlineLength == 0 && body.Length <= MaximumDirectiveLength &&
                body.StartsWith(Marker, StringComparison.Ordinal) && body[^1] == EndMarker && Parse(body[Marker.Length..^1]) is { } path)
            { found.Add(new(start + indent, body.Length, path)); continue; }

            // Inline Markdown code spans can continue across a soft line break.
            for (var offset = 0; offset < body.Length; offset++)
            {
                if (inlineLength == 0 && body[offset] == '\\' && offset + 1 < body.Length && body[offset + 1] is '\\' or '`') { offset++; continue; }
                if (body[offset] != '`') continue;
                run = RunLength(body[offset..], '`');
                if (inlineLength == 0) inlineLength = run;
                else if (inlineLength == run) inlineLength = 0;
                offset += run - 1;
            }
        }
        return found;
    }

    private static int RunLength(ReadOnlySpan<char> text, char character)
    {
        var length = 0;
        while (length < text.Length && text[length] == character) length++;
        return length;
    }

    private static string? Parse(ReadOnlySpan<char> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json.ToString(), new JsonDocumentOptions { MaxDepth = 2 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            string? path = null;
            var wide = false;
            var hasTitle = false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.NameEquals("path") && path is null && property.Value.ValueKind == JsonValueKind.String) path = property.Value.GetString();
                else if (property.NameEquals("mode") && !wide && property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() == "wide") wide = true;
                else if (property.NameEquals("title") && !hasTitle && property.Value.ValueKind == JsonValueKind.String) hasTitle = true;
                else return null;
            }
            return path is { Length: > 0 and <= MaximumPathLength } && !AttachmentText.Controls(path) ? path : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return null; }
    }
}
