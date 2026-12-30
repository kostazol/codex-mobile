using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Infrastructure.Codex.History;

namespace CodexMobile.Infrastructure.Codex.Composer;

internal static class NativeMessageInput
{
    public static JsonElement Element(JsonNode? value)
    { if (value is null) return default; using var document = JsonDocument.Parse(NativeJson.Serialize(value), new JsonDocumentOptions { MaxDepth = 128 }); return document.RootElement.Clone(); }
    public static string? Text(JsonObject settings, string name) => NativeReadJson.Text(Element(settings[name]));

    // Omission preserves a compatible or unknown speed. An explicit null clears acceleration.
    public static bool ApplySpeedFallback(JsonObject target, ComposerModel model, JsonObject observed)
    {
        if (Text(observed, "model") == model.Id || Text(observed, "serviceTier") is not { } previous) return false;
        if (model.ServiceTiers is not { } tiers) return false;
        if (tiers.Any(tier => tier.Id == previous)) return false;
        var fast = tiers.FirstOrDefault(tier => tier.Id is "priority" or "fast")?.Id;
        if (previous is "priority" or "fast" && fast is not null) return false;
        if (previous is not ("priority" or "fast" or "ultrafast")) return false;
        target["serviceTier"] = fast;
        return true;
    }

    public static bool SpeedFallbackConfirmed(JsonObject requested, JsonObject observed)
    {
        if (!requested.ContainsKey("serviceTier")) return true;
        if (!observed.ContainsKey("serviceTier")) return false;
        static string? Canonical(string? value) => value switch { "fast" => "priority", "default" => null, _ => value };
        return Canonical(Text(requested, "serviceTier")) == Canonical(Text(observed, "serviceTier"));
    }
    public static JsonArray Build(MessageRequest input, ResolvedUpload[] attachments, ComposerCatalog catalog, bool desktop) =>
        Build(input, attachments, catalog, desktop, sharedQueue: false);

    public static JsonArray BuildSharedQueue(MessageRequest input, ResolvedUpload[] attachments, ComposerCatalog catalog) =>
        Build(input, attachments, catalog, desktop: false, sharedQueue: true);

    private static bool Image(ResolvedUpload upload) => upload.File.MimeType is "image/png" or "image/jpeg" or "image/webp" or "image/gif";

    private static JsonArray Build(MessageRequest input, ResolvedUpload[] attachments, ComposerCatalog catalog, bool desktop, bool sharedQueue)
    {
        if (input.PluginIds.Length != 0 && !catalog.PluginsAvailable) throw new ApiFault(503, "plugin_catalog_unavailable", desktop ? "Plugins could not be verified. Retry after refreshing, or remove selected plugins. No message was sent." : "Refresh plugins or remove the selected plugins.", desktop);
        var selected = input.PluginIds.Select(id => catalog.Plugins.FirstOrDefault(plugin => plugin.Id == id) ?? throw new ApiFault(400, "plugin_unavailable", desktop ? "A selected plugin is no longer installed or enabled." : "A selected plugin is unavailable.")).ToArray();
        var mentions = selected.Select(plugin => "[@" + plugin.Label.Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal).Replace("\\", "", StringComparison.Ordinal) + "](plugin://" + plugin.Id + ")");
        var text = string.Join("\n", mentions.Append(input.Text).Where(value => value.Length != 0));
        if (sharedQueue && attachments.Length != 0)
            text = AttachmentText.WithManagedUploads(text, attachments.Select(upload => new AttachmentTextFile(
                MessageMedia.SafeName(upload.File.Name), upload.Path, Image(upload) ? "image" : "file")));
        var result = new JsonArray(TextInput(text));
        foreach (var plugin in selected) result.Add(new JsonObject { ["type"] = "mention", ["name"] = plugin.Label, ["path"] = "plugin://" + plugin.Id });
        foreach (var attachment in attachments)
        {
            if (Image(attachment)) result.Add(new JsonObject { ["type"] = "localImage", ["path"] = attachment.Path });
            else if (!sharedQueue)
            {
                result.Add(new JsonObject { ["type"] = "text", ["text"] = "Attached file: " + attachment.File.Name + "\n" + attachment.Path, ["text_elements"] = new JsonArray() });
                result.Add(new JsonObject { ["type"] = "mention", ["name"] = attachment.File.Name, ["path"] = attachment.Path });
            }
        }
        return result;
    }
    public static JsonObject TextInput(string text) => new() { ["type"] = "text", ["text"] = text, ["text_elements"] = new JsonArray() };
    public static JsonObject Mode(string mode, string model, string? effort) => new() { ["mode"] = mode, ["settings"] = new JsonObject { ["model"] = model, ["reasoning_effort"] = effort, ["developer_instructions"] = null } };
    public static JsonObject InheritedMode(JsonObject mode, string model, string? effort)
    {
        var copy = (JsonObject)mode.DeepClone();
        if (copy["settings"] is not JsonObject settings) { settings = new(); copy["settings"] = settings; }
        settings["model"] = model; settings["reasoning_effort"] = effort; return copy;
    }
}
