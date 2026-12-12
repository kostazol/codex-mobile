using System.Text;
using System.Text.RegularExpressions;

namespace CodexMobile.Infrastructure.Codex.History;

/// <summary>Projects explicit assistant file directives through the existing workspace-link authority.</summary>
internal static class AssistantFileCitations
{
    internal const string Marker = ":codex-file-citation{";
    private const string Directive = "\\G:codex-file-citation\\{(?<attributes>(?:[ \\t\\r\\n]*[a-z_]+=\"[^\"]{0,4096}\"){1,3})[ \\t\\r\\n]*\\}";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(1);
    private static readonly Regex DirectivePattern = new(Directive, RegexOptions.CultureInvariant, Timeout);

    internal static string Render(string text, string? cwd, IReadOnlySet<string>? allowed = null, bool maskCode = false)
    {
        if (!text.Contains(Marker, StringComparison.Ordinal) && !(maskCode && (text.Contains('`') || text.Contains("~~~", StringComparison.Ordinal)))) return text;
        var output = new StringBuilder(text.Length);
        var limit = Math.Min(text.Length, 262144);
        var index = 0;
        while (index < limit)
        {
            // Literal code never establishes a published download. Keep complete
            // fenced/inline spans byte-for-byte, including an unfinished fence.
            if (text[index] is '`' or '~')
            {
                var count = 1;
                while (index + count < limit && text[index + count] == text[index]) count++;
                if (count >= 3 && FenceStart(text, index))
                {
                    var line = text.IndexOf('\n', index + count);
                    var closing = new Regex("(?m)^ {0,3}" + Regex.Escape(new string(text[index], count)) + Regex.Escape(text[index].ToString()) + "*[ \\t]*\\r?$", RegexOptions.CultureInvariant, Timeout);
                    var close = line >= 0 && line < limit ? closing.Match(text, line + 1, limit - line - 1) : Match.Empty;
                    var end = close.Success ? close.Index + close.Length : text.Length;
                    if (maskCode) output.Append(' ', end - index);
                    else output.Append(text, index, end - index);
                    index = end; continue;
                }
                if (text[index] == '~')
                {
                    output.Append(text, index, count); index += count; continue;
                }
                if (text[index] == '`')
                {
                    var marker = new string(text[index], count);
                    var close = text.IndexOf(marker, index + count, StringComparison.Ordinal);
                    var end = close >= 0 && close + count <= limit ? close + count : count >= 3 ? text.Length : index + count;
                    if (maskCode) output.Append(' ', end - index);
                    else output.Append(text, index, end - index);
                    index = end; continue;
                }
            }
            if (text.AsSpan(index).StartsWith(Marker, StringComparison.Ordinal))
            {
                var match = DirectivePattern.Match(text, index, limit - index);
                if (match.Success && match.Length <= 8192 && Target(match.Groups["attributes"].Value, cwd) is { } target)
                {
                    if (allowed is null || allowed.Contains(target.Target)) output.Append('[').Append(Label(target.Name)).Append("](<").Append(target.Target).Append(">)");
                    else output.Append(match.Value);
                    index += match.Length; continue;
                }
            }
            output.Append(text[index++]);
        }
        if (index < text.Length) output.Append(text, index, text.Length - index);
        return output.ToString();
    }

    private static bool FenceStart(string text, int index)
    {
        for (var spaces = 0; index > 0; spaces++)
        {
            var previous = text[--index];
            if (previous is '\r' or '\n') return true;
            if (previous != ' ' || spaces >= 3) return false;
        }
        return true;
    }

    internal static string MaskLiterals(string text)
    {
        var output = new StringBuilder(text.Length);
        var index = 0;
        while (text.IndexOf(Marker, index, StringComparison.Ordinal) is var start && start >= 0)
        {
            output.Append(text, index, start - index);
            var end = start + Marker.Length; var quoted = false;
            var limit = Math.Min(text.Length, start + 8192);
            while (end < limit)
            {
                var character = text[end++];
                if (character == '"') quoted = !quoted;
                else if (character == '}' && !quoted) break;
            }
            output.Append(' ', end - start); index = end;
        }
        return output.Append(text, index, text.Length - index).ToString();
    }

    private static (string Target, string Name)? Target(string attributes, string? cwd)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match attribute in Regex.Matches(attributes, "([a-z_]+)=\"([^\"]*)\"", RegexOptions.CultureInvariant, Timeout))
        {
            var key = attribute.Groups[1].Value;
            if (key is not ("path" or "artifact_kind" or "purpose") || !values.TryAdd(key, attribute.Groups[2].Value)) return null;
        }
        if (!values.TryGetValue("path", out var path) || path.Length is 0 or > 4096 || !AttachmentPaths.AbsoluteNative(path) || AttachmentText.Controls(path)) return null;
        // Citation paths are literal filesystem paths, unlike Markdown URI
        // destinations: encode percent, fragment and punctuation before sharing
        // the canonical workspace resolver and exact source-read checks.
        var target = Uri.EscapeDataString(path.Replace('\\', '/'));
        var file = AttachmentPaths.WorkspaceFile(target, cwd);
        return file is null ? null : (target, MessageMedia.SafeName(AttachmentPaths.WindowsBaseName(file)));
    }

    private static string Label(string name)
    {
        var output = new StringBuilder(name.Length);
        foreach (var character in name)
        {
            if ("\\`*_[]()~&<>|".Contains(character)) output.Append("&#").Append((int)character).Append(';');
            else output.Append(character);
        }
        return output.ToString();
    }
}
