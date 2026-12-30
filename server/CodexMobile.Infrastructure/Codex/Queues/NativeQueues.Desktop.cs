using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Commands;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;
using static CodexMobile.Infrastructure.Codex.Composer.NativeMessageInput;

namespace CodexMobile.Infrastructure.Codex.Queues;

public sealed partial class NativeQueues
{
    private static JsonObject Options(DesktopOwnerObservation owner, string? model = null, string? effort = null)
    {
        var mode = DesktopStatusProjection.Collaboration(owner.Settings["collaborationModeObservation"])
            ?? throw new ApiFault(409, "composer_settings_unavailable", "Current session settings are not fully available. Refresh before queueing.");
        var settings = (JsonObject)mode["settings"]!; settings["model"] = model ?? owner.Settings["model"]?.DeepClone(); settings["reasoning_effort"] = effort ?? owner.Settings["reasoningEffort"]?.DeepClone();
        var result = new JsonObject { ["collaborationMode"] = mode };
        if (owner.Settings.TryGetPropertyValue("serviceTier", out var tier)) result["serviceTier"] = tier?.DeepClone();
        return result;
    }
    private async Task<CommandAction> EnqueueDesktop(string id, MessageRequest input, ResolvedUpload[] attachments, JsonElement thread, DesktopOwnerObservation owner, NativeReadScope scope, CommandContext authority, CancellationToken ct)
    {
        var snapshot = await ReadSnapshot(id, scope, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(owner.ActiveTurnId) && observations.Observed().FirstOrDefault(value => value.Id == id)?.Phase == "idle" && snapshot.Pending.GetArrayLength() == 0 && Field(snapshot.Source, "data").GetArrayLength() == 0 && !UsageProjection.Truthy(Field(snapshot.Source, "nextCursor")))
            return await messages.SendAsync(id, input, attachments, authority, true, ct).ConfigureAwait(false);
        if (snapshot.Count >= DesktopQueueProjection.MaximumMessages || UsageProjection.Truthy(Field(snapshot.Source, "nextCursor")))
            throw new ApiFault(409, "queue_full", "The shared queue already holds twenty messages.");
        if (input.Permission is not null) throw new ApiFault(409, "permission_requires_idle", "Send after the current turn to change permissions. Nothing was queued.");
        if (input.Mode is not null && input.Mode != owner.Mode) throw new ApiFault(409, "queue_mode_unavailable", "A waiting message inherits the current chat mode.");
        var choices = await catalog.ReadAsync(scope.Epoch, ct).ConfigureAwait(false); var model = input.Model ?? Text(owner.Settings, "model");
        var choice = choices.Models.FirstOrDefault(value => value.Id == model) ?? throw new ApiFault(400, "model_unavailable", "Choose an available model.");
        var effort = input.Effort ?? Text(owner.Settings, "reasoningEffort") ?? choice.DefaultEffort;
        if (!choice.Efforts.Contains(effort, StringComparer.Ordinal)) throw new ApiFault(400, "effort_unavailable", "Choose a supported reasoning level.");
        if (input.PluginIds.Length != 0 && !choices.PluginsAvailable) throw new ApiFault(503, "plugin_catalog_unavailable", "Refresh plugins before queueing.");
        var plugins = input.PluginIds.Select(key => choices.Plugins.FirstOrDefault(plugin => plugin.Id == key) ?? throw new ApiFault(400, "plugin_unavailable", "A selected plugin is unavailable.")).ToArray();
        if (model != Text(owner.Settings, "model") || effort != Text(owner.Settings, "reasoningEffort"))
        {
            await Admit(scope, authority, ct).ConfigureAwait(false);
            var settings = new JsonObject { ["model"] = model, ["effort"] = effort };
            if (input.Mode is null) ApplySpeedFallback(settings, choice, owner.Settings);
            await owners!.UpdateComposerAsync(owner, settings, Text(owner.Settings, "model")!, Text(owner.Settings, "reasoningEffort"), Verify(scope, authority, ct, owner), ct).ConfigureAwait(false);
            var fresh = await RequireOwner(id, scope, ct).ConfigureAwait(false);
            if (fresh.Owner != owner.Owner || Text(fresh.Settings, "model") != model || Text(fresh.Settings, "reasoningEffort") != effort || !SpeedFallbackConfirmed(settings, fresh.Settings)) throw new ApiFault(409, "composer_settings_conflict", "The chat settings changed before queueing.");
            owner = fresh;
        }
        var prompt = string.Join("\n", plugins.Select(plugin => "[@" + plugin.Label.Replace("[", "", StringComparison.Ordinal).Replace("]", "", StringComparison.Ordinal).Replace("\\", "", StringComparison.Ordinal) + "](plugin://" + plugin.Id + ")").Append(input.Text).Where(text => text.Length != 0));
        var files = new JsonArray(); var pictures = new JsonArray(); var imageUploads = new List<ResolvedUpload>(); long encodedBytes = 0;
        foreach (var upload in attachments)
        {
            if (upload.File.MimeType is "image/png" or "image/jpeg" or "image/webp" or "image/gif")
            {
                if (images is null) throw new ApiFault(503, "queue_context_unavailable", "The Desktop image transport is unavailable. Your uploaded file and draft have been kept.", true);
                var size = await images.MeasureAsync(upload, ct).ConfigureAwait(false);
                if (size <= 0 || size > NativeQueueProjection.ContextBytes) throw new ApiFault(409, "attachment_unavailable", "The uploaded image changed. Attach it again.");
                encodedBytes += (size + 2) / 3 * 4;
                pictures.Add(new JsonObject { ["id"] = upload.File.Id, ["filename"] = upload.File.Name, ["src"] = "data:" + upload.File.MimeType + ";base64,", ["localPath"] = upload.Path }); imageUploads.Add(upload);
            }
            else files.Add(new JsonObject { ["label"] = upload.File.Name, ["path"] = upload.Path, ["fsPath"] = upload.Path });
        }
        var row = new JsonObject { ["id"] = input.OperationId, ["text"] = input.Text };
        if (thread.TryGetProperty("cwd", out var cwd)) row["cwd"] = NativeJson.Own(cwd);
        row["createdAt"] = clock.GetUtcNow().ToUnixTimeMilliseconds();
        row["context"] = new JsonObject { ["prompt"] = prompt, ["addedFiles"] = new JsonArray(), ["fileAttachments"] = files, ["imageAttachments"] = pictures, ["ideContext"] = null };
        row["submissionOptions"] = Options(owner, model, effort); row["submission"] = Submission();
        // Measure the complete transport envelope with empty display payloads,
        // then add the exact unescaped base64 lengths before reading any bytes.
        // Individual file measurement preserves changed-file and413 errors.
        var existingBytes = NativeJson.Serialize(snapshot.Pending).LongLength + (snapshot.Pending.GetArrayLength() == 0 ? 0 : 1);
        if (existingBytes + NativeJson.Serialize(row).LongLength + encodedBytes > NativeQueueProjection.ContextBytes) throw ContextFull();
        for (var index = 0; index < imageUploads.Count; index++)
        {
            pictures[index] = await images!.ReadAsync(imageUploads[index], ct).ConfigureAwait(false);
            if (existingBytes + NativeJson.Serialize(row).LongLength > NativeQueueProjection.ContextBytes) throw ContextFull();
        }
        await Stage(id, owner, row, null, scope, authority, ct).ConfigureAwait(false); return CommandAction.Queue;
    }
    private static ApiFault ContextFull() => new(409, "queue_full", "The queue attachment budget is full. Wait for a message to finish before adding more.");
    private static JsonObject Submission() => new() { ["hostId"] = "local", ["status"] = "pending", ["queueModeOverride"] = "queue-only" };
    private async Task Stage(string id, DesktopOwnerObservation owner, JsonObject row, JsonObject? restore, NativeReadScope scope, CommandContext authority, CancellationToken ct)
    {
        var before = await Pending(id, scope, ct).ConfigureAwait(false);
        if (before.GetArrayLength() >= 20 || before.EnumerateArray().Any(item => NativeReadJson.Text(Field(Field(item, "submission"), "status")) is "pending" or "sending")) throw new ApiFault(409, "queue_operation_pending", "Another queue submission is in progress. Wait before changing the queue.");
        await Admit(scope, authority, ct).ConfigureAwait(false);
        if (Revision(before) != Revision(await Pending(id, scope, ct).ConfigureAwait(false))) throw new ApiFault(409, "queue_conflict", "The queue changed. Refresh before trying again.");
        var current = await RequireOwner(id, scope, ct).ConfigureAwait(false);
        if (current.Owner != owner.Owner) throw new ApiFault(409, "queue_conflict", "The session connection changed. Refresh before trying again.");
        var next = (JsonArray)NativeJson.Own(before)!;
        int Find(string? key) => string.IsNullOrEmpty(key) ? -1 : next.Select((value, index) => (value, index)).Where(pair => pair.value is JsonObject entry && Text(entry, "id") == key).Select(pair => pair.index).DefaultIfEmpty(-1).First();
        var following = Find(restore is null ? null : Text(restore, "nextMessageId")); var preceding = Find(restore is null ? null : Text(restore, "previousMessageId"));
        var position = following >= 0 ? following : preceding >= 0 ? preceding + 1 : next.Count;
        var index = restore is null ? default : Element(restore["index"]);
        if (following < 0 && preceding < 0 && index.ValueKind == JsonValueKind.Number && index.TryGetDouble(out var numeric) && double.IsFinite(numeric) && numeric == Math.Truncate(numeric))
            position = (int)Math.Clamp(numeric < 0 ? next.Count + numeric : numeric, 0, next.Count);
        next.Insert(position, row);
        if (NativeJson.Serialize(next).Length > NativeQueueProjection.ContextBytes) throw ContextFull();
        await Admit(scope, authority, ct).ConfigureAwait(false);
        await owners!.SetQueueAsync(current, next, Verify(scope, authority, ct, current), ct).ConfigureAwait(false);
        // Once the coordinator acknowledged admission, failed readback is
        // uncertain delivery, including logout or cancellation during readback.
        try
        {
            for (var attempt = 0; attempt < 30; attempt++)
            {
                await Admit(scope, authority, ct).ConfigureAwait(false); var native = await NativeQueue(id, scope, ct).ConfigureAwait(false);
                if (NativeQueueProjection.Source(native).Any(item => NativeReadJson.Text(Field(item, "clientUserMessageId")) == Text(row, "id"))) return;
                var queued = (await Pending(id, scope, ct).ConfigureAwait(false)).EnumerateArray().FirstOrDefault(item => NativeReadJson.Text(Field(item, "id")) == Text(row, "id"));
                var status = NativeReadJson.Text(Field(Field(queued, "submission"), "status")); var reason = UsageProjection.Truthy(Field(queued, "pausedReason"));
                if (status == "queued" && !reason) return;
                if (status == "outcome-unknown" || reason) break;
                await Task.Delay(TimeSpan.FromMilliseconds(100), clock, ct).ConfigureAwait(false);
            }
        }
        catch { /* An admitted row can still reach storage after readback fails. */ }
        throw Unknown("Queue admission was acknowledged but storage could not be confirmed. Refresh queue and history before another attempt.");
    }
}
