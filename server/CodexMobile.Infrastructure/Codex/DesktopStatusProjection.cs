using System.Text;
using System.Text.Json.Nodes;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Private native status observations, never a transcript or API DTO.</summary>
public static class DesktopStatusProjection
{
    private static readonly string[] PermissionKeys = ["approvalPolicy", "approvalsReviewer", "sandboxPolicy", "permissions", "activePermissionProfile", "runtimeWorkspaceRoots"];
    internal static string? Text(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<string>(out var result) ? result : null;
    internal static double? Number(JsonNode? value)
    {
        if (value is not JsonValue scalar || scalar.GetValueKind() != System.Text.Json.JsonValueKind.Number) return null;
        if (scalar.TryGetValue<double>(out var result)) return result;
        return double.TryParse(scalar.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out result) ? result : null;
    }
    internal static bool? Boolean(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<bool>(out var result) ? result : null;
    internal static JsonNode? Field(JsonNode? value, string name) => value is JsonObject obj ? obj[name] : null;
    private static bool Falsy(JsonNode? value) => value is null || Boolean(value) == false || Text(value) == "" || Number(value) == 0;
    private static int Bytes(JsonNode? value) => Encoding.UTF8.GetByteCount(LegacyJson.Stringify(value));
    private static JsonObject Fields(JsonNode? source, params string[] names)
    {
        var result = new JsonObject();
        if (source is JsonObject obj) foreach (var name in names) if (obj.TryGetPropertyValue(name, out var value)) result[name] = value?.DeepClone();
        return result;
    }
    private static JsonArray Array(JsonNode? value) => Falsy(value) ? [] : value as JsonArray ?? throw new InvalidDataException("Native status array is invalid.");
    internal static JsonObject Speed(JsonNode? source)
    {
        if (source is not JsonObject obj || !obj.TryGetPropertyValue("serviceTier", out var tier)) return new();
        if (tier is null || Text(tier) is { Length: <= 200 }) return new() { ["serviceTier"] = Text(tier) == "default" ? null : tier?.DeepClone() };
        return new();
    }
    internal static JsonObject Permissions(JsonNode? source)
    {
        if (Boolean(Field(source, "permissionObservationInvalid")) == true) return new() { ["permissionObservationInvalid"] = true };
        var fields = new JsonObject();
        if (source is JsonObject obj) foreach (var pair in obj) if (PermissionKeys.Contains(pair.Key, StringComparer.Ordinal)) fields[pair.Key] = pair.Value?.DeepClone();
        return Bytes(fields) > 16384 ? new() { ["permissionObservationInvalid"] = true } : fields;
    }
    internal static JsonObject? Collaboration(JsonNode? source)
    {
        if (source is not JsonObject obj || Text(obj["mode"]) is null || obj["settings"] is not JsonObject settings || Text(settings["model"]) is null ||
            !settings.TryGetPropertyValue("reasoning_effort", out var effort) || effort is not null && Text(effort) is null ||
            !settings.TryGetPropertyValue("developer_instructions", out var instructions) || instructions is not null && Text(instructions) is null || Bytes(source) > 65536) return null;
        return new() { ["mode"] = obj["mode"]!.DeepClone(), ["settings"] = Fields(settings, "model", "reasoning_effort", "developer_instructions") };
    }
    private static double? Counter(JsonNode? value) => Number(value) is { } number && double.IsFinite(number) && number == Math.Truncate(number) && number is >= 0 and <= 9007199254740991 ? number : null;
    public static JsonObject? TokenUsage(JsonNode? source) => source is JsonObject or JsonArray ? new()
    {
        ["modelContextWindow"] = Counter(Field(source, "modelContextWindow")), ["last"] = new JsonObject { ["totalTokens"] = Counter(Field(Field(source, "last"), "totalTokens")) }
    } : null;
    private static JsonObject Pending(JsonNode? source)
    {
        if (source is not JsonObject obj || Text(obj["method"]) is not { Length: <= 200 } method ||
            !(Text(obj["id"]) is { Length: <= 256 } || Number(obj["id"]) is { } id && double.IsFinite(id) && id == Math.Truncate(id) && Math.Abs(id) <= 9007199254740991)) return new();
        if (method != "mcpServer/elicitation/request") return Fields(obj, "method", "id");
        var result = Fields(obj, "id", "method");
        var input = obj["params"]; var parameters = new JsonObject();
        foreach (var name in new[] { "threadId", "turnId", "serverName", "mode", "message" }) if (Text(Field(input, name)) is { Length: <= 2048 }) parameters[name] = Field(input, name)!.DeepClone();
        if (Field(input, "requestedSchema") is JsonObject schema)
        {
            var projected = new JsonObject();
            foreach (var pair in schema)
            {
                var value = pair.Value;
                if (pair.Key == "properties" && value is JsonObject properties) { var presence = new JsonObject(); foreach (var key in properties.Select(item => item.Key)) presence[key] = new JsonObject(); projected[pair.Key] = presence; }
                else if (pair.Key == "properties" && value is JsonArray) projected[pair.Key] = new JsonArray();
                else if (pair.Key == "required" && value is JsonArray required) projected[pair.Key] = required.All(item => Text(item) is not null) ? new JsonArray(required.Take(32).Select(item => item?.DeepClone()).ToArray()) : new JsonArray("unsupported");
                else projected[pair.Key] = value is JsonObject or JsonArray ? new JsonObject() : value?.DeepClone();
            }
            parameters["requestedSchema"] = projected;
        }
        if (Field(input, "_meta") is JsonObject meta)
        {
            var projected = new JsonObject();
            foreach (var name in new[] { "codex_approval_kind", "connector_id", "connector_name", "tool_name", "tool_title", "riskLevel" }) if (Text(meta[name]) is { Length: <= 2048 }) projected[name] = meta[name]!.DeepClone();
            if (Text(meta["persist"]) is "session" or "always") projected["persist"] = meta["persist"]!.DeepClone();
            else if (meta["persist"] is JsonArray scopes && scopes.Count is > 0 and <= 2 && scopes.All(scope => Text(scope) is "session" or "always") && scopes.Select(Text).Distinct(StringComparer.Ordinal).Count() == scopes.Count) projected["persist"] = scopes.DeepClone();
            if (meta["tool_params_display"] is JsonArray display) projected["tool_params_display"] = new JsonArray(display.Take(9).Select(row =>
            {
                var fields = new JsonObject(); foreach (var name in new[] { "name", "display_name", "value" }) if (Text(Field(row, name)) is { Length: <= 2048 }) fields[name] = Field(row, name)!.DeepClone(); return (JsonNode)fields;
            }).ToArray());
            parameters["_meta"] = projected;
        }
        result["params"] = parameters; return result;
    }
    private static JsonObject ThreadSettings(JsonNode? value)
    { var result = Speed(value); foreach (var pair in Permissions(value)) result[pair.Key] = pair.Value?.DeepClone(); return result; }
    public static JsonObject Summary(JsonObject state)
    {
        var history = new JsonObject();
        if (Field(Field(state["turnHistory"], "history"), "entitiesByKey") is JsonObject entities) foreach (var pair in entities) history[pair.Key] = Fields(pair.Value, "turnId", "status");
        var result = new JsonObject { ["latestTokenUsageInfo"] = TokenUsage(state["latestTokenUsageInfo"]) };
        if (state.TryGetPropertyValue("resumeState", out var resume)) result["resumeState"] = resume?.DeepClone();
        result["threadRuntimeStatus"] = Fields(state["threadRuntimeStatus"], "type");
        result["turnHistory"] = new JsonObject { ["history"] = new JsonObject { ["entitiesByKey"] = history } };
        result["requests"] = new JsonArray(Array(state["requests"]).Select(value => (JsonNode)Pending(value)).ToArray());
        result["turns"] = new JsonArray(Array(state["turns"]).Select(value => (JsonNode)Fields(value, "turnId", "status")).ToArray());
        result["latestCollaborationMode"] = Collaboration(state["latestCollaborationMode"]) ?? Fields(state["latestCollaborationMode"], "mode");
        result["latestThreadSettings"] = ThreadSettings(state["latestThreadSettings"]); result["currentPermissions"] = Permissions(state["currentPermissions"]);
        return result;
    }
    public static string Phase(JsonObject? state)
    {
        if (state is null || Text(state["resumeState"]) != "resumed") return "unknown";
        var turns = Array(state["turns"]); var runtime = Text(Field(state["threadRuntimeStatus"], "type"));
        if (Array(state["requests"]).Count > 0 || runtime is "waiting" or "systemError" || Text(Field(turns.LastOrDefault(), "status")) == "failed") return "waiting";
        if (runtime == "active" || turns.Any(turn => Text(Field(turn, "status")) == "inProgress")) return "running";
        return runtime == "idle" || Text(Field(turns.LastOrDefault(), "status")) == "completed" ? "idle" : "unknown";
    }
    public static JsonObject Patch(JsonObject state, JsonArray patches)
    {
        var next = (JsonObject)state.DeepClone();
        foreach (var node in patches)
        {
            if (node is not JsonObject patch || patch["path"] is not JsonArray path || path.Count == 0) throw new InvalidDataException("A native root replacement requires a snapshot.");
            var parts = path.Select(value => Text(value) ?? (Number(value) is { } number && number == Math.Truncate(number) && number is >= 0 and <= int.MaxValue ? number.ToString(System.Globalization.CultureInfo.InvariantCulture) : throw new InvalidDataException("Invalid native status path."))).ToArray();
            if (parts.Any(part => part is "__proto__" or "prototype" or "constructor")) throw new InvalidDataException("Unsafe native status path.");
            object[] relative = parts.Skip(1).Cast<object>().ToArray();
            var key = parts[0];
            if (key is not ("resumeState" or "threadRuntimeStatus" or "requests" or "turns" or "turnHistory" or "latestCollaborationMode" or "latestThreadSettings" or "currentPermissions" or "latestTokenUsageInfo")) continue;
            if (key == "latestTokenUsageInfo" && !DesktopProjectionPaths.Usage(relative)) continue;
            if (key == "turnHistory")
            {
                if (parts.Length <= 3) throw new InvalidDataException("Native history replacement requires a snapshot.");
                if (parts[1] != "history" || parts[2] != "entitiesByKey" || parts.Length > 4 && !(parts.Length == 5 && parts[4] is "turnId" or "status")) continue;
            }
            if (key == "turns" && parts.Length > 2 && parts[2] is not ("status" or "turnId")) continue;
            if (key == "requests" && parts.Length > 2)
            {
                if (next["requests"] is JsonArray requests && int.TryParse(parts[1], out var index) && index >= 0 && index < requests.Count && !Falsy(requests[index])) requests[index] = new JsonObject();
                continue;
            }
            if (key == "threadRuntimeStatus" && parts.Length > 1 && parts[1] != "type") continue;
            if (key == "latestCollaborationMode" && !DesktopProjectionPaths.Collaboration(relative)) continue;
            if (key == "latestThreadSettings" && !(parts.Length == 1 || parts.Length == 2 && parts[1] == "serviceTier" || DesktopProjectionPaths.Permission(relative))) continue;
            if (key == "currentPermissions" && !DesktopProjectionPaths.Permission(relative)) continue;
            var operation = Text(patch["op"]); var value = patch["value"];
            if (operation is not ("add" or "replace" or "remove") || operation != "remove" && !patch.ContainsKey("value")) throw new InvalidDataException("Invalid native status patch.");
            if (parts.Length > 1 && value is JsonObject or JsonArray && (key == "currentPermissions" || key == "latestThreadSettings" && DesktopProjectionPaths.Permission(relative))) throw new InvalidDataException("A native permission fragment requires a snapshot.");
            if (key == "turnHistory" && parts.Length == 4 && !Falsy(value)) value = Fields(value, "turnId", "status");
            if (key == "turns" && parts.Length == 1) value = new JsonArray(Array(value).Select(item => (JsonNode)Fields(item, "turnId", "status")).ToArray());
            if (key == "turns" && parts.Length == 2 && !Falsy(value)) value = Fields(value, "turnId", "status");
            if (key == "requests" && parts.Length == 1) value = new JsonArray(Array(value).Select(_ => (JsonNode)new JsonObject()).ToArray());
            if (key == "requests" && parts.Length == 2) value = new JsonObject();
            if (key == "threadRuntimeStatus" && parts.Length == 1) value = Fields(value, "type");
            if (key == "latestCollaborationMode" && parts.Length > 1 && value is JsonObject or JsonArray) throw new InvalidDataException("A native collaboration fragment requires a snapshot.");
            if (key == "latestCollaborationMode" && parts.Length == 1) value = Collaboration(value) ?? Fields(value, "mode");
            if (key == "latestThreadSettings" && parts.Length == 1) value = ThreadSettings(value);
            if (key == "currentPermissions" && parts.Length == 1) value = Permissions(value);
            if (key == "latestThreadSettings" && parts.Length == 2 && parts[1] == "serviceTier" && operation != "remove" && value is not null && Text(value) is not { Length: <= 200 }) throw new InvalidDataException("Invalid native service tier.");
            JsonNode? target = next;
            foreach (var part in parts.SkipLast(1)) target = target is JsonObject obj ? obj[part] : target is JsonArray array && int.TryParse(part, out var index) && index >= 0 && index < array.Count ? array[index] : throw new InvalidDataException("Missing native status parent.");
            var last = parts[^1];
            if (target is JsonArray items)
            {
                if (last == "length" && operation != "remove" && Falsy(value)) { items.Clear(); continue; }
                if (!int.TryParse(last, out var index) || index < 0 || index > items.Count) throw new InvalidDataException("Invalid native status index.");
                if (operation == "remove") { if (index < items.Count) items.RemoveAt(index); }
                else if (operation == "add") items.Insert(index, value?.DeepClone());
                else if (index == items.Count) items.Add(value?.DeepClone()); else items[index] = value?.DeepClone();
            }
            else if (target is JsonObject obj) { if (operation == "remove") obj.Remove(last); else obj[last] = value?.DeepClone(); }
            else throw new InvalidDataException("Missing native status parent.");
        }
        next["latestTokenUsageInfo"] = TokenUsage(next["latestTokenUsageInfo"]);
        if (!Falsy(next["currentPermissions"])) next["currentPermissions"] = Permissions(next["currentPermissions"]);
        if (!Falsy(next["latestThreadSettings"])) next["latestThreadSettings"] = ThreadSettings(next["latestThreadSettings"]);
        return next;
    }
}
