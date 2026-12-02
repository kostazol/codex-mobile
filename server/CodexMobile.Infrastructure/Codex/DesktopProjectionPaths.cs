namespace CodexMobile.Infrastructure.Codex;

// The audited PC-only projection grammar. Keeping unknown permission members is
// deliberate: an unfamiliar policy must not be mistaken for a known preset.
internal static class DesktopProjectionPaths
{
    private static readonly HashSet<string> StatusKeys = new(StringComparer.Ordinal)
    { "resumeState", "threadRuntimeStatus", "requests", "turns", "turnHistory", "latestCollaborationMode", "latestThreadSettings", "currentPermissions", "latestTokenUsageInfo" };
    private static readonly HashSet<string> PermissionKeys = new(StringComparer.Ordinal)
    { "approvalPolicy", "approvalsReviewer", "sandboxPolicy", "permissions", "activePermissionProfile", "runtimeWorkspaceRoots" };
    private static bool Is(object value, params string[] names) => value is string text && names.Contains(text, StringComparer.Ordinal);
    private static bool At(object[] path, int index, params string[] names) => index < path.Length && Is(path[index], names);
    private static object[] Rest(object[] path, int count) => path[count..];
    internal static bool Permission(object[] path) => path.Length == 0 || path.Length <= 8 && path[0] is string key && PermissionKeys.Contains(key);
    internal static bool Collaboration(object[] path) => path.Length == 0 || path.Length == 1 && At(path, 0, "mode", "settings") || path.Length == 2 && At(path, 0, "settings") && At(path, 1, "model", "reasoning_effort", "developer_instructions");
    internal static bool Usage(object[] path) => path.Length == 0 || path.Length == 1 && At(path, 0, "modelContextWindow", "last") || path.Length == 2 && At(path, 0, "last") && At(path, 1, "totalTokens");
    private static bool Pending(object[] path)
    {
        if (!At(path, 0, "requests")) return false;
        if (path.Length <= 2) return true;
        if (path.Length == 3) return At(path, 2, "id", "method", "params");
        if (!At(path, 2, "params")) return false;
        if (path.Length == 4) return At(path, 3, "threadId", "turnId", "serverName", "mode", "message", "requestedSchema", "_meta");
        if (At(path, 3, "requestedSchema")) return path.Length == 5 || path.Length == 6 && At(path, 4, "required");
        if (!At(path, 3, "_meta")) return false;
        if (path.Length == 5) return At(path, 4, "codex_approval_kind", "connector_id", "connector_name", "tool_name", "tool_title", "riskLevel", "tool_params_display", "persist");
        // Keep a third array member so an oversized advertisement stays invalid.
        if (At(path, 4, "persist")) return path.Length == 6 && path[5] is int index && index < 3;
        return At(path, 4, "tool_params_display") && (path.Length == 6 || path.Length == 7 && At(path, 6, "display_name", "name", "value"));
    }
    internal static bool State(object[] path)
    {
        if (path.Length == 0) return true;
        if (path[0] is not string key || !StatusKeys.Contains(key)) return false;
        if (path.Length == 1) return true;
        return key switch
        {
            "latestTokenUsageInfo" => Usage(Rest(path, 1)),
            "threadRuntimeStatus" => path.Length == 2 && At(path, 1, "type"),
            "requests" => Pending(path),
            "turns" => path.Length == 2 || path.Length == 3 && At(path, 2, "turnId", "status"),
            "turnHistory" => At(path, 1, "history") && (path.Length == 2 || At(path, 2, "entitiesByKey") && (path.Length <= 4 || path.Length == 5 && At(path, 4, "turnId", "status"))),
            "latestCollaborationMode" => Collaboration(Rest(path, 1)),
            "latestThreadSettings" => path.Length == 2 && At(path, 1, "serviceTier") || Permission(Rest(path, 1)),
            "currentPermissions" => Permission(Rest(path, 1)),
            _ => false
        };
    }
    internal static bool Allowed(object[] path, bool claim)
    {
        if (path.Any(part => Is(part, "__proto__", "constructor", "prototype") || part is int index && index >= 4096)) return false;
        if (path.Length == 0) return true;
        if (path.Length == 1) return At(path, 0, "type", "requestId", "resultType", "handledByClientId", "sourceClientId", "method", "version", "result", "params", "error");
        if (At(path, 0, "result")) return claim && At(path, 1, "removed") || path.Length == 2 && At(path, 1, "clientId", "settings", "result", "ok", "interruptedTurnId", "goalPauseError", "applied") ||
            path.Length == 3 && At(path, 1, "settings") && At(path, 2, "model", "reasoningEffort", "resumeState", "mode", "threadSource", "modelProvider") ||
            At(path, 1, "result") && (path.Length == 3 && At(path, 2, "turn", "turnId") || path.Length == 4 && At(path, 2, "turn") && At(path, 3, "id", "status"));
        if (!At(path, 0, "params")) return false;
        if (path.Length == 2) return At(path, 1, "hostId", "conversationId", "change", "messages");
        if (At(path, 1, "messages")) return path.Length == 3;
        if (!At(path, 1, "change")) return false;
        if (path.Length == 3) return At(path, 2, "type", "revision", "baseRevision", "conversationState", "patches");
        if (At(path, 2, "conversationState")) return State(Rest(path, 3));
        if (!At(path, 2, "patches")) return false;
        if (path.Length == 4) return true;
        if (path.Length == 5) return At(path, 4, "op", "path", "value");
        if (At(path, 4, "path")) return path.Length == 6;
        if (!At(path, 4, "value")) return false;
        var relative = Rest(path, 5);
        if (relative[0] is int) return relative.Length == 1 || relative.Length == 2 && At(relative, 1, "turnId", "status");
        return relative.Length == 1 && At(relative, 0, "turnId", "status", "type", "serviceTier", "totalTokens") || State(relative) || Permission(relative) || Collaboration(relative) || Usage(relative);
    }
}
