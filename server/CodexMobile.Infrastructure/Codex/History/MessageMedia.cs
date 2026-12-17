using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CodexMobile.Contracts;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.History;

public sealed class NativeMediaSource(string type, string value)
{
    [JsonIgnore] public string Type { get; } = type;
    [JsonIgnore] public string Value { get; } = value;
    public override string ToString() => nameof(NativeMediaSource);
}
public sealed class NativeAttachment(HistoryAttachment descriptor, NativeMediaSource source, bool workspaceLink = false, bool imageView = false)
{
    public HistoryAttachment Descriptor { get; } = descriptor;
    [JsonIgnore] public NativeMediaSource Source { get; } = source;
    [JsonIgnore] public bool WorkspaceLink { get; } = workspaceLink;
    [JsonIgnore] public bool ImageView { get; } = imageView;
    internal NativeAttachment Rename(string name) => new(Descriptor with { Name = name }, Source, WorkspaceLink, ImageView);
    public override string ToString() => nameof(NativeAttachment);
}

/// <summary>Native input structure and published destinations establish metadata; this never reads a file.</summary>
public static class MessageMedia
{
    internal const int LegacyAttachmentLimit = 8;
    private const int AssistantLinkLimit = 16;

    internal static int HistoryAttachmentLimit(string? itemType) =>
        itemType == "agentMessage" ? AssistantLinkLimit : LegacyAttachmentLimit;

    public static string SafeName(string name)
    {
        var value = new string(name.Where(character => character > 31 && character != 127).Select(character => character is '/' or '\\' or ':' ? '_' : character).ToArray());
        return value.Length == 0 ? "attachment" : value[..Math.Min(value.Length, 160)];
    }
    private static bool Inline(JsonElement part) => Text(Field(part, "type")) == "image" && Text(Field(part, "url")) is { } url && AttachmentPaths.Match(url, @"^data:image/(png|jpeg|gif|webp);base64,");
    internal static JsonElement[] Content(JsonElement item)
    {
        var type = Text(Field(item, "type"));
        var value = type == "userMessage" ? Field(item, "content") : type == "steeringUserMessage" && Text(Field(item, "status")) == "accepted" ? Field(item, "input") : default;
        return value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : [];
    }
    private static bool PluginMention(JsonElement part) => Text(Field(part, "type")) == "mention" &&
        Text(Field(part, "path"))?.StartsWith("plugin://", StringComparison.Ordinal) == true;
    internal static InlineImageEvidence Evidence(JsonElement[] content, AttachmentContext context) => new(content.Count(Inline),
        content.Count(part => Text(Field(part, "type")) != "text" && !Inline(part) && !PluginMention(part)),
        path => AttachmentPaths.ManagedClipboard(path, context), path => AttachmentPaths.ManagedUpload(path, context));
    public static bool ManagedTextAttachment(string path, AttachmentContext? context = null) => AttachmentPaths.ManagedText(path, context ?? new());
    private static string Id(object[] input) => Hash(input);
    private static object SourceValue(NativeMediaSource source) => new { type = source.Type, value = source.Value };
    private static string BaseName(string value) => SafeName(AttachmentPaths.WindowsBaseName(value));
    public static NativeAttachment[] SourceAttachments(JsonElement item, AttachmentContext? context = null)
    {
        context ??= new(); var type = Text(Field(item, "type")); var itemId = Text(Field(item, "id"));
        if (type == "imageView" && itemId is { Length: > 0 and <= 512 })
        {
            var value = Text(Field(item, "path")) ?? ""; var local = AttachmentPaths.AbsoluteNative(value) && value.Length <= 4096 && !AttachmentText.Controls(value);
            var media = new NativeMediaSource(local ? "file" : "unavailable", value); var name = local ? BaseName(value) : "Image";
            return [new(new(Id([itemId, "imageView", SourceValue(media)]), itemId, name, "image", AttachmentPaths.Mime(name), local, local ? null : "This viewed image has no supported local source.") { Size = null }, media, imageView: true)];
        }
        if (type == "agentMessage" && itemId is { Length: > 0 and <= 512 } && Text(Field(item, "text")) is { } authored)
            // One extra descriptor records whether even the extended projection has omissions.
            return AssistantVisualizations.Attachments(itemId, authored, context).Concat(PublishedLinks(itemId, authored, context))
                .Take(AssistantLinkLimit + 1).ToArray();
        if (type != "userMessage" && !(type == "steeringUserMessage" && Text(Field(item, "status")) == "accepted") || itemId is null || itemId.Length is 0 or > 512) return [];
        var content = Content(item); var result = new List<NativeAttachment>();
        for (var index = 0; index < content.Length; index++)
        {
            var part = content[index]; var partType = Text(Field(part, "type")); NativeMediaSource media; string name; var kind = "image"; string? mime = null;
            if (partType == "localImage" && Text(Field(part, "path")) is { } path)
            {
                var absolute = AttachmentPaths.AbsoluteNative(path) && !AttachmentText.Controls(path, false);
                media = new(absolute ? "file" : "unavailable", path); name = absolute ? BaseName(path) : "Image"; mime = AttachmentPaths.Mime(name);
            }
            else if (partType == "image")
            {
                var value = Text(Field(part, "url")) ?? Text(Field(part, "fileId")) ?? "";
                var match = Regex.Match(value, @"^data:(image/(?:png|jpeg|gif|webp));base64,", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                media = new(match.Success ? "data" : "unavailable", value); mime = match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
                name = "Image " + (result.Count + 1) + (mime is null ? "" : "." + (mime == "image/jpeg" ? "jpg" : mime[6..]));
            }
            else if (partType == "mention" && Text(Field(part, "path")) is { } mentionPath && Text(Field(part, "name")) is { } mentionName && content.Any(text => Text(Field(text, "type")) == "text" && Text(Field(text, "text")) == "Attached file: " + mentionName + "\n" + mentionPath))
            { media = new("file", mentionPath); name = SafeName(mentionName); kind = "file"; }
            else continue;
            var available = media.Type != "unavailable";
            result.Add(new(new(Id([itemId, index, kind, SourceValue(media)]), itemId, name, kind, mime, available, available ? null : "This image source cannot be opened by Mobile.") { Size = null }, media));
        }
        var candidates = result.Where(value => value.Source.Type == "file").Select(value => new AttachmentCandidate(value.Source.Value, value.Descriptor.Kind)).ToArray(); var evidence = Evidence(content, context);
        for (var index = 0; index < content.Length; index++) if (Text(Field(content[index], "type")) == "text" && Text(Field(content[index], "text")) is { } text)
        {
            var parsed = AttachmentText.Parse(text, candidates, value => AttachmentPaths.ManagedText(value, context), evidence);
            for (var fileIndex = 0; fileIndex < parsed.Files.Length; fileIndex++)
            {
                var file = parsed.Files[fileIndex]; var existing = result.FindIndex(value => value.Source.Value == file.Path && value.Descriptor.Kind == file.Kind);
                if (existing >= 0) { result[existing] = result[existing].Rename(SafeName(file.Name)); continue; }
                if (file.Kind == "image")
                {
                    var imageIndex = parsed.Files.Take(fileIndex).Count(value => value.Kind == "image"); var inline = result.Where(value => value.Source.Type == "data").ElementAtOrDefault(imageIndex);
                    if (inline is not null) { var position = result.IndexOf(inline); result[position] = inline.Rename(SafeName(file.Name)); }
                }
                if (file.Kind != "file") continue;
                var media = new NativeMediaSource("file", file.Path);
                result.Add(new(new(Id([itemId, "desktop:" + index + ":" + fileIndex, SourceValue(media)]), itemId, SafeName(file.Name), "file", null, true, null) { Size = null }, media));
            }
        }
        return result.ToArray();
    }
    public static (string Text, string Prefix) PrimaryInputText(JsonElement[] content, AttachmentContext? context = null)
    {
        context ??= new(); if (content.Length == 0 || Text(Field(content[0], "text")) is not { } raw) return ("", "");
        using var document = JsonDocument.Parse(NativeJson.Serialize(new { id = "queue-edit", type = "userMessage", content }), new JsonDocumentOptions { MaxDepth = 128 });
        var media = SourceAttachments(document.RootElement, context);
        var parsed = AttachmentText.Parse(raw, media.Where(value => value.Source.Type == "file").Select(value => new AttachmentCandidate(value.Source.Value, value.Descriptor.Kind)).ToArray(), value => AttachmentPaths.ManagedText(value, context), Evidence(content, context));
        return (parsed.Text, parsed.Stripped ? raw[..(raw.Length - parsed.Text.Length)] : "");
    }
    private static IEnumerable<NativeAttachment> PublishedLinks(string itemId, string text, AttachmentContext context)
    {
        var cwd = context.Cwd;
        text = AssistantFileCitations.Render(AssistantVisualizations.MaskLiterals(text), cwd, maskCode: true);
        var visible = text[..Math.Min(text.Length, 262144)];
        // Unsupported/literal directives are not Markdown containers. A path
        // containing [x](y) must never invent a second, unrelated file source.
        visible = AssistantFileCitations.MaskLiterals(visible);
        const string space = @"\u0009-\u000d\u0020\u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff";
        var pattern = @"\[[^\]\n]+\]\((?:<([^>\n]+)>|((?:[^()" + space + @"]|\([^()\n]*\))+))\)";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(visible, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
        {
            var target = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            if (target.Length > 4096 || AttachmentText.Controls(target) || target.StartsWith('#') ||
                AttachmentPaths.Match(target, @"^[a-z][a-z0-9_+.-]*://") || !seen.Add(target)) continue;
            var id = Id([itemId, "workspace-link", target]);
            if (AttachmentPaths.Mime(target) is { } mime &&
                AssistantVisualizations.ResolvePath(target, context.CodexHome, context.ThreadId, image: true) is { } screenshot)
            {
                yield return new(new(id, itemId, Path.GetFileName(screenshot), "image", mime, true, null) { LinkTarget = target },
                    new("visualization", screenshot));
                continue;
            }
            var file = AttachmentPaths.WorkspaceFile(target, cwd);
            var path = file ?? target;
            var name = OperatingSystem.IsWindows() ? AttachmentPaths.WindowsBaseName(path) : Path.GetFileName(path);
            name = string.IsNullOrWhiteSpace(name) ? "attachment" : name[..Math.Min(name.Length, 160)];
            yield return new(new(id, itemId, name, "file", null, file is not null,
                file is not null ? null : "This link is outside the session workspace or references protected local state.") { LinkTarget = target },
                new(file is not null ? "file" : "unavailable", file ?? ""), workspaceLink: true);
        }
    }
}
