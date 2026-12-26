using System.Text.Json;
using System.Security.Cryptography;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Catalog;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Chats;

public sealed record DesktopProjectTarget(string NativeProjectId, string? DesktopProjectId, string? DesktopOwner = null);

internal static class DesktopProjectIdentity
{
    internal static ApiFault Unavailable() => new(409, "desktop_project_changed", "The project's Desktop identity is unavailable or changed. Refresh the projects before creating a chat.", true);

    internal static DesktopProjectTarget Resolve(JsonElement saved, string profileHome, string nativeProjectId, string? accountId)
    {
        var projects = Field(saved, "local-projects");
        if (!Identifier(nativeProjectId) || projects.ValueKind != JsonValueKind.Object || projects.EnumerateObject().Count() > 10000) throw Unavailable();
        if (!TryOwner(saved, accountId, out var owner)) return new(nativeProjectId, null);
        static string Host(string value) => OperatingSystem.IsWindows() ? CatalogCodec.Lower(value.Replace('\\', '/')) : value;
        var host = Host("local:" + Path.TrimEndingDirectorySeparator(profileHome));
        var matches = new HashSet<string>(StringComparer.Ordinal);
        if (projects.TryGetProperty(nativeProjectId, out _)) matches.Add(nativeProjectId);
        var maps = Field(saved, "app-server-project-id-by-legacy-project-id-by-host");
        if (maps.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object)) throw Unavailable();
        if (maps.ValueKind == JsonValueKind.Object) foreach (var map in maps.EnumerateObject())
        {
            if (Host(map.Name) != host) continue;
            if (map.Value.ValueKind != JsonValueKind.Object || map.Value.EnumerateObject().Count() > 10000) throw Unavailable();
            foreach (var item in map.Value.EnumerateObject())
                if (Text(item.Value) == nativeProjectId && projects.TryGetProperty(item.Name, out _)) matches.Add(item.Name);
        }
        if (matches.Count != 1) return new(nativeProjectId, null);
        if (!Identifier(matches.Single())) throw Unavailable();
        return new(nativeProjectId, matches.Single(), owner);
    }

    internal static DesktopProjectTarget? ResolveAlias(JsonElement saved, string nativeProjectId, string desktopProjectId,
        IReadOnlyDictionary<string, string>? aliases, NativeReadScope scope) =>
        saved.ValueKind == JsonValueKind.Object && Identifier(nativeProjectId) && Identifier(desktopProjectId) &&
        aliases?.GetValueOrDefault(desktopProjectId) == nativeProjectId &&
        TryAliasOwner(saved, scope, out var owner) ? new(nativeProjectId, desktopProjectId, owner) : null;

    internal static bool MatchesCurrentOwner(JsonElement saved, string? accountId, string? expectedOwner) =>
        TryOwner(saved, accountId, out var currentOwner) && (expectedOwner is null || expectedOwner == currentOwner);

    internal static bool MatchesAliasProfile(JsonElement earlier, JsonElement current, NativeReadScope scope, string? expectedOwner)
    {
        const string aliasMap = "app-server-project-id-by-legacy-project-id-by-host";
        var previousMap = Field(earlier, aliasMap);
        var currentMap = Field(current, aliasMap);
        return current.ValueKind == JsonValueKind.Object && TryAliasOwner(current, scope, out var owner) && owner == expectedOwner &&
            previousMap.ValueKind == currentMap.ValueKind &&
            (previousMap.ValueKind == JsonValueKind.Undefined || previousMap.GetRawText() == currentMap.GetRawText());
    }

    internal static bool TryAliasOwner(JsonElement saved, NativeReadScope scope, out string? owner)
    {
        var currentMarker = Field(saved, "electron-renderer-content-owner");
        if (!scope.VerifiedLocalCodexLb || currentMarker.ValueKind == JsonValueKind.Undefined)
            return TryOwner(saved, scope.AccountId, out owner);
        owner = null;
        const string signedOut = "signed-out";
        if (scope.AccountId is not null || Text(currentMarker) != signedOut) return false;

        var legacy = Field(saved, "electron-account-renderer-state-v1");
        var legacyAtoms = Field(saved, "electron-persisted-atom-state");
        if (legacy.ValueKind != JsonValueKind.Undefined ||
            legacyAtoms.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object) ||
            Field(legacyAtoms, "local-document-identity").ValueKind != JsonValueKind.Undefined) return false;

        var currentAtoms = Field(saved, "electron-owner-atoms:" + signedOut);
        if (currentAtoms.ValueKind != JsonValueKind.Object ||
            Field(currentAtoms, "local-document-identity").ValueKind != JsonValueKind.Undefined) return false;

        // A qualified local source has no cloud account to compare. Keep the
        // renderer continuity token private and distinct from a cloud owner hash.
        owner = Convert.ToHexStringLower(SHA256.HashData("codex-mobile/local-codex-lb-renderer/v1\0signed-out"u8));
        return true;
    }

    private static bool TryOwner(JsonElement saved, string? accountId, out string? owner)
    {
        var legacyOwner = Text(Field(Field(saved, "electron-account-renderer-state-v1"), "owner"));
        owner = legacyOwner;
        if (legacyOwner is not null && !MatchesOwner(Field(Field(saved, "electron-persisted-atom-state"), "local-document-identity"), legacyOwner, accountId)) return false;
        var currentMarker = Field(saved, "electron-renderer-content-owner");
        if (currentMarker.ValueKind == JsonValueKind.Undefined) return true;
        var currentOwner = Text(currentMarker);
        var identity = Field(Field(saved, "electron-owner-atoms:" + currentOwner), "local-document-identity");
        if (!MatchesOwner(identity, currentOwner, accountId) || legacyOwner is not null && legacyOwner != currentOwner) return false;
        owner = currentOwner;
        return true;
    }

    private static bool MatchesOwner(JsonElement identity, string? owner, string? accountId)
    {
        var user = Text(Field(identity, "userId")); var account = Text(Field(identity, "accountId"));
        return owner is not null && user is not null && account is not null && account == accountId &&
            Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[] { user, account }, ApiJson.Wire))) == owner;
    }

    internal static bool HasAssignment(JsonElement saved, string threadId, string desktopProjectId, out bool matches, bool allowMissing = false)
    {
        matches = false;
        var assignments = Field(saved, "thread-project-assignments");
        if (assignments.ValueKind != JsonValueKind.Object && !(allowMissing && assignments.ValueKind == JsonValueKind.Undefined))
            throw new InvalidDataException("Desktop memberships are unavailable.");
        if (assignments.ValueKind == JsonValueKind.Object && assignments.TryGetProperty(threadId, out var assignment))
        { matches = Text(Field(assignment, "projectKind")) == "local" && Text(Field(assignment, "projectId")) == desktopProjectId; return true; }
        var projectless = Field(saved, "projectless-thread-ids");
        if (projectless.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Array)) throw new InvalidDataException("Desktop memberships are unavailable.");
        return projectless.ValueKind == JsonValueKind.Array && projectless.EnumerateArray().Any(value => Text(value) == threadId);
    }
}
