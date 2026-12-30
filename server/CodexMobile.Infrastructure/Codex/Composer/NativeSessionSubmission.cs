using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;
using static CodexMobile.Infrastructure.Codex.Composer.NativeMessageInput;

namespace CodexMobile.Infrastructure.Codex.Composer;

/// <summary>Shared original input/settings preparation for immediate and queued session messages.</summary>
internal static class NativeSessionSubmission
{
    internal static async Task<JsonElement> Requirements(NativeSourceContext source, NativeReadScope scope, CancellationToken ct)
    {
        try { return await source.ReadAsync(scope, "configRequirements/read", new { }, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (ApiFault error) when (error.Code == "source_changed") { throw; }
        catch { return default; }
    }
    internal static async Task<JsonObject> BuildAsync(string id, MessageRequest input, ResolvedUpload[] attachments, ComposerCatalog choices,
        NativeSessionReading session, NativeSourceContext source, NativeReadScope scope, bool forQueue, bool inheritSettings, CancellationToken ct)
    {
        var native = Build(input, attachments, choices, false);
        var overrides = input.Permission is null ? new JsonObject() : NativePermissions.Overrides(input.Permission, Field(session.Thread, "cwd"), Element(session.Settings), default, await Requirements(source, scope, ct).ConfigureAwait(false));
        if (!forQueue && overrides.Count != 0 && session.TurnId is not null) throw new ApiFault(409, "permission_requires_idle", "Queue this message to apply the selected permissions after the current turn.");
        // Let the shared writer resolve the current pair at dispatch, even for permission-only changes.
        if (inheritSettings)
        {
            var inheritedRequest = new JsonObject { ["threadId"] = id, ["input"] = native, ["clientUserMessageId"] = input.OperationId };
            foreach (var pair in overrides) inheritedRequest[pair.Key] = pair.Value?.DeepClone();
            return inheritedRequest;
        }
        var model = input.Model ?? Text(session.Settings, "model"); var choice = choices.Models.FirstOrDefault(value => value.Id == model) ?? throw new ApiFault(400, "model_unavailable", "Choose an available model.");
        var previousEffort = Text(session.Settings, "effort"); var effort = input.Effort ?? (previousEffort is not null && choice.Efforts.Contains(previousEffort, StringComparer.Ordinal) ? previousEffort : choice.DefaultEffort);
        if (effort is not null && !choice.Efforts.Contains(effort, StringComparer.Ordinal) || effort is null && choice.Efforts.Length != 0) throw new ApiFault(400, "effort_unavailable", "Choose a supported reasoning level.");
        var request = new JsonObject { ["threadId"] = id, ["input"] = native, ["model"] = model, ["effort"] = effort };
        if (input.Mode is null) ApplySpeedFallback(request, choice, session.Settings);
        foreach (var pair in overrides) request[pair.Key] = pair.Value?.DeepClone(); request["clientUserMessageId"] = input.OperationId;
        var mode = input.Mode is not null ? Mode(input.Mode, model!, effort) : session.Settings["collaborationMode"] is JsonObject inherited ? InheritedMode(inherited, model!, effort) : null;
        if (mode is not null) request["collaborationMode"] = mode;
        return request;
    }
}
