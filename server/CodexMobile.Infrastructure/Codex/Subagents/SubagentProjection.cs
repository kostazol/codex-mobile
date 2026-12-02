using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Subagents;

/// <summary>Only audited native direct-parent links establish child-session identity.</summary>
public static class SubagentProjection
{
    private static JsonElement Spawn(JsonElement thread) => Field(Field(Field(thread, "source"), "subAgent"), "thread_spawn");
    private static bool Present(JsonElement value) => value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
    public static string? Parent(JsonElement thread)
    {
        var primary = Field(thread, "parentThreadId"); var fallback = Field(Spawn(thread), "parent_thread_id");
        if (Present(primary) && (Text(primary) is not { } parent || !Identifier(parent)) || Present(fallback) && (Text(fallback) is not { } other || !Identifier(other)) || Present(primary) && Present(fallback) && Text(primary) != Text(fallback))
            throw Invalid("Codex supplied inconsistent subagent relationships.");
        return Text(primary) ?? Text(fallback);
    }
    public static bool IsSubagent(JsonElement thread) => Parent(thread) is not null || Field(thread, "source").ValueKind == JsonValueKind.Object && Field(thread, "source").TryGetProperty("subAgent", out _);
    public static void RequireWritable(JsonElement thread)
    { if (IsSubagent(thread)) throw new ApiFault(409, "subagent_read_only", "Subagent chats are read-only in Mobile. Send instructions in their parent chat."); }
    public static string? Cursor(string id, string? cursor)
    {
        if (string.IsNullOrEmpty(cursor)) return null;
        try
        {
            var decoded = Decode(cursor); var next = Text(Field(decoded, "cursor"));
            if (Text(Field(decoded, "threadId")) != id || next is null || next.Length is 0 or > 2800) throw new InvalidDataException();
            return next;
        }
        catch { throw new ApiFault(400, "invalid_cursor", "This subagent cursor belongs to another chat or is invalid."); }
    }
    private static string RuntimePhase(JsonElement thread)
    {
        var status = Field(thread, "status"); var type = Text(Field(status, "type"));
        if (type == "active")
        {
            var flags = Field(status, "activeFlags");
            return flags.ValueKind == JsonValueKind.Array && flags.EnumerateArray().Any(flag => Text(flag) is "waitingOnApproval" or "waitingOnUserInput") ? "waiting" : "running";
        }
        return type == "idle" ? "idle" : "unknown";
    }
    public static SubagentPage Project(string id, JsonElement parent, JsonElement source, ThreadSummary[] observed, long now)
    {
        var data = Field(source, "data");
        if (Text(Field(parent, "id")) != id || data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > 20 || Bytes(parent) + Bytes(source) > 1048576) throw Budget("Subagent metadata exceeded its source budget.");
        var truncated = UsageProjection.Truthy(Field(source, "nextCursor")); var agents = new List<SubagentSummary>(); var seen = new HashSet<string>(StringComparer.Ordinal);
        string? Bounded(JsonElement value, int limit)
        {
            var text = Text(value); if (text is null || Trim(text).Length == 0) return null;
            truncated |= Encoding.UTF8.GetByteCount(text) > limit; return Clip(text, limit);
        }
        foreach (var thread in data.EnumerateArray())
        {
            var childId = Text(Field(thread, "id")); var spawn = Spawn(thread);
            if (childId is null || !Identifier(childId) || childId == id || Parent(thread) != id || !UsageProjection.Truthy(spawn)) throw Invalid("Codex did not honor the direct-subagent relationship filter.");
            if (!seen.Add(childId)) { truncated = true; continue; }
            var nicknameField = Field(thread, "agentNickname"); if (!Present(nicknameField)) nicknameField = Field(spawn, "agent_nickname");
            var roleField = Field(thread, "agentRole"); if (!Present(roleField)) roleField = Field(spawn, "agent_role");
            var nickname = Bounded(nicknameField, 160); var role = Bounded(roleField, 160);
            var titleField = Field(thread, "name"); if (!UsageProjection.Truthy(titleField)) titleField = nickname is not null && nickname.Length > 0 ? JsonSerializer.SerializeToElement(nickname, ApiJson.Wire) : Field(thread, "preview");
            var title = Bounded(titleField, 200) ?? "Untitled subagent";
            var time = Field(thread, "updatedAt");
            if (time.ValueKind != JsonValueKind.Number || !time.TryGetDouble(out var seconds) || !double.IsFinite(seconds * 1000)) throw Invalid("Codex supplied incomplete subagent metadata.");
            var known = observed.FirstOrDefault(row => row.Id == childId)?.Phase;
            agents.Add(new(childId, id, title, nickname, role, Bounded(Field(spawn, "agent_path"), 512), known is not (null or "" or "unknown") ? known : RuntimePhase(thread), seconds * 1000, true));
        }
        string? next = null; var nativeNext = Field(source, "nextCursor");
        if (Present(nativeNext))
        {
            var value = Text(nativeNext); if (value is null || value.Length is 0 or > 2800) throw Budget("Subagent continuation cursor exceeded its budget.");
            next = Encode(new { threadId = id, cursor = value }); if (next.Length > 4096) throw Budget("Subagent continuation cursor exceeded its mobile budget.");
        }
        var rows = agents.ToArray(); var parentId = Parent(parent);
        var page = new SubagentPage(1, id, parentId, rows, next, truncated, Revision(new { schemaVersion = 1, threadId = id, parentThreadId = parentId, agents = rows, nextCursor = next, truncated }), now);
        if (JsonSerializer.SerializeToUtf8Bytes(page, ApiJson.Wire).Length > 65536) throw Budget("Subagents exceeded their mobile response budget.");
        return page;
    }
    internal static ApiFault Invalid(string message) => new(502, "subagent_source_invalid", message);
    private static ApiFault Budget(string message) => new(502, "source_budget_exceeded", message);
}
