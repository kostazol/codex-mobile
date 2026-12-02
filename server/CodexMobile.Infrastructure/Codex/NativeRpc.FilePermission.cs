using System.Text;
using System.Text.Json;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex;

internal sealed record NativePendingFilePermission(
    long Generation, JsonElement RequestId, string ThreadId, string TurnId, string Prompt, string PayloadHash, JsonElement Permissions)
    : NativePendingConsent(Generation, RequestId, ThreadId, TurnId, Prompt, PayloadHash)
{
    internal static NativePendingFilePermission? Read(long generation, JsonElement id, string threadId, string turnId, JsonElement input)
    {
        var permissions = Field(input, "permissions");
        var fileSystem = Field(permissions, "fileSystem");
        if (input.GetRawText().Length > 16384 ||
            !Fields(input, "threadId", "turnId", "itemId", "cwd", "startedAtMs", "environmentId", "reason", "permissions") ||
            Text(Field(input, "itemId")) is not { } itemId || !Identifier(itemId) ||
            !Fields(permissions, "fileSystem", "network") || !Missing(Field(permissions, "network")) ||
            !Fields(fileSystem, "read", "write", "entries", "globScanMaxDepth") ||
            !Missing(Field(fileSystem, "globScanMaxDepth"))) return null;

        var paths = new List<string>();
        if (!AddLegacyPaths(paths, Field(fileSystem, "read"), "Read") ||
            !AddLegacyPaths(paths, Field(fileSystem, "write"), "Write") ||
            !AddPathEntries(paths, Field(fileSystem, "entries")) || paths.Count == 0) return null;
        var prompt = "Codex requests filesystem access for this turn.\n\n" + string.Join("\n", paths.Distinct(StringComparer.Ordinal));
        if (Encoding.UTF8.GetByteCount(prompt) > 2048) return null;
        return new(generation, id.Clone(), threadId, turnId, prompt, Hash(input.GetRawText()), permissions.Clone());
    }

    private static bool AddLegacyPaths(List<string> paths, JsonElement values, string access) =>
        Missing(values) || values.ValueKind == JsonValueKind.Array &&
            values.EnumerateArray().All(value => AddPath(paths, access, value));

    private static bool AddPathEntries(List<string> paths, JsonElement entries)
    {
        if (Missing(entries)) return true;
        if (entries.ValueKind != JsonValueKind.Array) return false;
        foreach (var entry in entries.EnumerateArray())
        {
            var path = Field(entry, "path");
            var access = Text(Field(entry, "access")) switch { "read" => "Read", "write" => "Write", _ => null };
            if (access is null || !Fields(entry, "access", "path") ||
                !Fields(path, "type", "path") || Text(Field(path, "type")) != "path" ||
                !AddPath(paths, access, Field(path, "path"))) return false;
        }
        return true;
    }

    private static bool AddPath(List<string> paths, string access, JsonElement value)
    {
        if (paths.Count >= 24 || Text(value) is not { Length: > 0 and <= 1024 } path ||
            !AbsolutePath(path))
            return false;
        paths.Add(access + "  " + path);
        return true;
    }
}

public sealed partial class NativeRpc
{
    private const string FilePermissionMethod = "item/permissions/requestApproval";

    internal Task ReplyFilePermissionAsync(NativePendingFilePermission request, bool accept,
        Action verify, CancellationToken cancellationToken) => ReplyPendingQuestionAsync(request,
            new { permissions = accept ? (object)request.Permissions : new { }, scope = "turn" }, verify, cancellationToken);
}
