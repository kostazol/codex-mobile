using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Authorization;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.History;

/// <summary>Native history provenance and observation retention, shared by history and media reads.</summary>
public sealed class NativeHistoryAttachments(NativeSourceContext context, MediaRoots roots, IObservedAttachmentRetention uploads, DeviceAuthorization authorization, TimeProvider clock)
{
    private readonly object gate = new();
    private readonly Dictionary<string, (AttachmentContext Context, long At)> contexts = new(StringComparer.Ordinal);
    private long version = -1;
    private void Select(NativeReadScope scope)
    {
        context.Check(scope);
        if (scope.Version < version) throw ApiFault.SourceChanged();
        if (version != scope.Version) { version = scope.Version; contexts.Clear(); }
    }
    private AttachmentContext Base(string id, string? cwd = null) => new(cwd, roots.UploadsDirectory, roots.CodexHome, roots.DesktopTempDirectory, id);
    private static bool NeedsMetadata(JsonElement[] rows)
    {
        foreach (var row in rows)
        {
            var item = Field(row, "item"); if (!UsageProjection.Truthy(item)) item = row;
            if (Text(Field(item, "type")) == "agentMessage" && Text(Field(item, "text")) is { } authored &&
                (authored.Contains("](", StringComparison.Ordinal) || authored.Contains(AssistantFileCitations.Marker, StringComparison.Ordinal))) return true;
            var content = Field(item, "content"); if (!UsageProjection.Truthy(content)) content = Field(item, "input");
            if (content.ValueKind == JsonValueKind.Array && content.EnumerateArray().Any(part => Text(Field(part, "type")) == "text" && Text(Field(part, "text")) is { } text && text.Contains("# Files mentioned by the user:", StringComparison.Ordinal) && text.Contains(".codex-attachments", StringComparison.Ordinal))) return true;
        }
        return false;
    }
    public async Task<AttachmentContext> ContextAsync(string id, JsonElement[] rows, NativeReadScope scope, CancellationToken ct, bool force = false)
    {
        lock (gate)
        {
            Select(scope); if (!force && !NeedsMetadata(rows)) return Base(id);
            if (!force && contexts.TryGetValue(id, out var old) && clock.GetElapsedTime(old.At) < TimeSpan.FromSeconds(30)) return old.Context;
        }
        AttachmentContext value;
        try
        {
            var source = await context.ReadAsync(scope, "thread/read", new { threadId = id, includeTurns = false }, ct).ConfigureAwait(false); var thread = Field(source, "thread");
            if (Text(Field(thread, "id")) != id || Bytes(thread) > 1048576) throw new ApiFault(502, "subagent_source_invalid", "Codex supplied unavailable or oversized thread metadata.");
            value = Base(id, Text(Field(thread, "cwd")));
        }
        catch (Exception error) when (!force && error is not OperationCanceledException && error is not ApiFault { Code: "source_changed" })
        { context.Check(scope); value = Base(id); }
        lock (gate)
        {
            Select(scope);
            if (!force) { if (contexts.Count >= 32) contexts.Remove(contexts.Keys.First()); contexts[id] = (value, clock.GetTimestamp()); }
        }
        return value;
    }
    public async Task RetainAsync(JsonElement[] rows, AttachmentContext mediaContext, NativeReadScope scope, CancellationToken ct)
    {
        context.Check(scope);
        var paths = rows.SelectMany(row =>
        {
            var item = Field(row, "item"); return MessageMedia.SourceAttachments(UsageProjection.Truthy(item) ? item : row, mediaContext);
        }).Where(value => value.Source.Type == "file").Select(value => value.Source.Value).Distinct(StringComparer.Ordinal).ToArray();
        for (var offset = 0; offset < paths.Length; offset += 256)
        {
            await context.RequireAsync(scope, ct).ConfigureAwait(false);
            await uploads.RetainObservedAsync(authorization.Identity.AccountEpoch, paths.Skip(offset).Take(256).ToArray()).ConfigureAwait(false);
            context.Check(scope);
        }
    }
}
