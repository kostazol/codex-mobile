using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Composer;

/// <summary>Private native policy observation. Unknown fields never become an inferred permission grant.</summary>
public static class NativePermissions
{
    private sealed record Preset(string Id, string Approval, string Reviewer, string Sandbox);
    private static readonly Preset[] Presets = [new("default", "on-request", "user", "workspace-write"), new("auto-review", "on-request", "auto_review", "workspace-write"), new("read-only", "on-request", "user", "read-only"), new("full-access", "never", "user", "danger-full-access")];
    private static readonly HashSet<string> Keys = new(StringComparer.Ordinal) { "approvalPolicy", "approvalsReviewer", "sandboxPolicy", "permissions", "activePermissionProfile", "runtimeWorkspaceRoots" };
    private static readonly HashSet<string> SandboxKeys = new(StringComparer.Ordinal) { "type", "writableRoots", "networkAccess", "excludeTmpdirEnvVar", "excludeSlashTmp", "readOnlyAccess" };
    private static bool Has(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out _);
    private static bool Present(JsonElement value) => value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
    private static bool Label(JsonElement value) => Text(value) is { Length: > 0 and <= 200 };
    private static bool Roots(JsonElement value) => value.ValueKind == JsonValueKind.Array && value.GetArrayLength() <= 64 && value.EnumerateArray().All(item => Text(item) is { Length: <= 2048 });
    private static string? Current(JsonElement current, JsonElement latest)
    {
        if (current.ValueKind != JsonValueKind.Object || UsageProjection.Truthy(Field(current, "permissionObservationInvalid")) || UsageProjection.Truthy(Field(latest, "permissionObservationInvalid"))) return null;
        var selected = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var pair in current.EnumerateObject()) selected[pair.Name] = pair.Value;
        if (latest.ValueKind == JsonValueKind.Object)
        {
            var projected = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var pair in latest.EnumerateObject()) if (Keys.Contains(pair.Name)) projected[pair.Name] = pair.Value;
            if (NativeJson.Serialize(projected).Length > 16384) return null;
            foreach (var pair in projected) selected[pair.Key] = pair.Value;
        }
        JsonElement Get(string key) => selected.GetValueOrDefault(key);
        if (!selected.ContainsKey("activePermissionProfile") && !selected.ContainsKey("permissions")) return null;
        var profile = Get("activePermissionProfile"); var permission = Get("permissions"); var approval = Get("approvalPolicy"); var reviewer = Get("approvalsReviewer"); var policy = Get("sandboxPolicy");
        if (Present(profile) && (profile.ValueKind != JsonValueKind.Object || !Label(Field(profile, "id"))) || Present(permission) && !Label(permission)) return null;
        if (!(Label(approval) || approval.ValueKind == JsonValueKind.Object && approval.EnumerateObject().Any()) || !Label(reviewer) || policy.ValueKind != JsonValueKind.Object || Text(Field(policy, "type")) is not { Length: > 0 }) return null;
        if (selected.ContainsKey("runtimeWorkspaceRoots") && !Roots(Get("runtimeWorkspaceRoots"))) return null;
        // An explicit new profile/permissions field takes precedence, including null clearing.
        if (Has(latest, "activePermissionProfile")) permission = default;
        else if (Has(latest, "permissions")) profile = default;
        if (Present(profile) || Present(permission)) return "custom";
        if (policy.EnumerateObject().Any(pair => !SandboxKeys.Contains(pair.Name))) return "custom";
        if (Has(policy, "writableRoots") && !Roots(Field(policy, "writableRoots"))) return null;
        foreach (var key in new[] { "networkAccess", "excludeTmpdirEnvVar", "excludeSlashTmp" }) if (Has(policy, key) && Field(policy, key).ValueKind != JsonValueKind.False) return "custom";
        if (Has(policy, "readOnlyAccess"))
        {
            var readOnly = Field(policy, "readOnlyAccess");
            if (readOnly.ValueKind != JsonValueKind.Object || Text(Field(readOnly, "type")) != "fullAccess" || readOnly.EnumerateObject().Count() != 1) return "custom";
        }
        var selectedReviewer = Text(reviewer) == "guardian_subagent" ? "auto_review" : Text(reviewer);
        return (Text(approval), selectedReviewer, Text(Field(policy, "type"))) switch
        {
            ("on-request", "user", "workspaceWrite") => "default", ("on-request", "auto_review", "workspaceWrite") => "auto-review",
            ("on-request", "user", "readOnly") => "read-only", ("never", "user", "dangerFullAccess") => "full-access", _ => "custom"
        };
    }
    private static string[]? Available(JsonElement response)
    {
        if (!Has(response, "requirements")) return null;
        var requirements = Field(response, "requirements"); if (requirements.ValueKind == JsonValueKind.Null) return Presets.Select(value => value.Id).ToArray();
        if (requirements.ValueKind != JsonValueKind.Object) return null;
        foreach (var key in new[] { "allowedApprovalPolicies", "allowedApprovalsReviewers", "allowedSandboxModes" })
        { var list = Field(requirements, key); if (Present(list) && (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > 64 || list.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))) return null; }
        if (Present(Field(requirements, "allowedPermissionProfiles"))) return [];
        bool Allows(string key, string value)
        {
            var list = Field(requirements, key); return !Present(list) || list.EnumerateArray().Any(item => (key == "allowedApprovalsReviewers" && Text(item) == "guardian_subagent" ? "auto_review" : Text(item)) == value);
        }
        return Presets.Where(value => Allows("allowedApprovalPolicies", value.Approval) && Allows("allowedApprovalsReviewers", value.Reviewer) && Allows("allowedSandboxModes", value.Sandbox) && !(value.Id == "auto-review" && Present(Field(requirements, "autoReview")))).Select(value => value.Id).ToArray();
    }
    public static ComposerPermissions NewChat(JsonElement requirements)
    {
        var available = Available(requirements);
        return new(available is not null, null, available ?? [], available is { Length: > 0 },
            available is null ? "Host permission requirements could not be verified." :
            available.Length == 0 ? "Host requirements do not allow these permission presets." : null);
    }

    public static ComposerPermissions Observe(JsonElement current, JsonElement latest, JsonElement requirements)
    {
        var selected = Current(current, latest); var available = Available(requirements); var known = selected is not null && available is not null;
        return new(known, selected, available ?? [], false, !known ? "Current permissions could not be verified. Refresh this chat." : available!.Length == 0 ? "Host requirements do not allow these permission presets." : "Permission selection is unavailable for this conversation.");
    }
    public static JsonObject Overrides(string preset, JsonElement cwd, JsonElement current, JsonElement latest, JsonElement requirements)
    {
        var options = Observe(current, latest, requirements);
        if (!options.Known || !options.Available.Contains(preset, StringComparer.Ordinal)) throw new ApiFault(409, "permission_unavailable", "The selected permissions are no longer available. Refresh or keep the current permissions. No message was sent.");
        if (preset == options.Current) return [];
        var choice = Presets.Single(value => value.Id == preset);
        if (preset is "default" or "auto-review" && Present(cwd) && Text(cwd) is not { Length: > 0 and <= 2048 }) throw new ApiFault(409, "permission_unavailable", "The chat workspace is unavailable. No message was sent.");
        JsonObject sandbox = preset switch
        {
            "read-only" => new() { ["type"] = "readOnly" }, "full-access" => new() { ["type"] = "dangerFullAccess" },
            _ => new() { ["type"] = "workspaceWrite", ["writableRoots"] = Text(cwd) is { Length: > 0 } path ? new JsonArray(JsonValue.Create(path)) : new JsonArray(), ["networkAccess"] = false, ["excludeTmpdirEnvVar"] = false, ["excludeSlashTmp"] = false }
        };
        return new() { ["approvalPolicy"] = choice.Approval, ["approvalsReviewer"] = choice.Reviewer, ["permissions"] = null, ["sandboxPolicy"] = sandbox };
    }
}
