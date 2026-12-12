using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Chats;

public sealed record DesktopScheduleSupport(bool Manage, bool Run);

public interface IDesktopScheduleTools
{
    Task<DesktopProject[]> ProjectsAsync(string threadId, string turnId, CancellationToken ct);
    Task<DesktopScheduleSupport> ScheduleSupportAsync(CancellationToken ct);
    Task<string?> ApplyScheduleAsync(bool run, string threadId, string turnId, string operationId,
        object arguments, Func<Task> admit, CancellationToken ct);
}

public sealed partial class DesktopProjectTools : IDesktopScheduleTools
{
    public async Task<DesktopScheduleSupport> ScheduleSupportAsync(CancellationToken ct)
    {
        try
        {
            var result = await ExchangeAsync("tools/list", new { threadStartKind = "all" }, null, ct).ConfigureAwait(false);
            var tools = Field(result, "tools");
            if (tools.ValueKind == JsonValueKind.Array)
            {
                bool Available(string name) => tools.EnumerateArray().Count(t =>
                    Text(Field(t, "namespace")) == "codex_app" && Text(Field(t, "name")) == name &&
                    Field(t, "inputSchema").ValueKind == JsonValueKind.Object) == 1;
                return new(Available("automation_update"), Available("create_thread"));
            }
        }
        catch (ApiFault e) when (e.Code == "desktop_projects_unavailable") { }
        return new(false, false);
    }

    public async Task<string?> ApplyScheduleAsync(bool run, string threadId, string turnId, string operationId,
        object arguments, Func<Task> admit, CancellationToken ct)
    {
        var tool = run ? "create_thread" : "automation_update";
        string? projectId = null;
        if (run)
        {
            // Validate against the same target sent on the wire, independent of the caller chat.
            var input = JsonSerializer.SerializeToElement(arguments, ApiJson.Wire);
            var target = Field(input, "target");
            projectId = Text(Field(target, "type")) switch
            {
                "project" when Text(Field(target, "projectId")) is { } id && Identifier(id) => id,
                "projectless" when Field(target, "projectId").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null => null,
                _ => throw ApiFault.InvalidRequest()
            };
            arguments = input;
        }
        JsonElement response;
        try { response = await CallAsync(tool, threadId, turnId, operationId, arguments, admit, ct).ConfigureAwait(false); }
        catch (ApiFault ex) when (ex.Code == "desktop_projects_unavailable")
        { throw new ApiFault(503, "automations_unavailable", "Open Desktop to manage scheduled tasks.", true); }
        catch (ApiFault ex) when (ex.Code == "desktop_project_outcome_unknown") { throw Uncertain(); }
        if (Field(response, "success").ValueKind != JsonValueKind.True)
        {
            if (Field(response, "success").ValueKind == JsonValueKind.False &&
                Message(response) == "Unsupported dynamic tool: " + tool)
                throw new ApiFault(501, "not_supported", "Update Desktop to manage scheduled tasks.");
            throw Uncertain();
        }
        if (!run) return null; // Only the subsequent exact catalog readback acknowledges an edit.
        try
        {
            if (Message(response) is not { } text) throw Uncertain();
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
            var body = document.RootElement;
            var id = Text(Field(body, "threadId"));
            if (id is null || !Identifier(id) || id == threadId || !MatchesRunLocation(body, projectId)) throw Uncertain();
            var target = Field(body, "target");
            if (target.ValueKind != JsonValueKind.Undefined &&
                (!MatchesRunLocation(target, projectId) ||
                 !MatchesIfPresent(target, "type", projectId is null ? "projectless" : "project"))) throw Uncertain();
            return id;
        }
        catch { throw Uncertain(); }
    }

    private static bool MatchesRunLocation(JsonElement value, string? projectId) =>
        value.ValueKind == JsonValueKind.Object && MatchesIfPresent(value, "hostId", "local") &&
        MatchesIfPresent(value, "source", "codex") && MatchesIfPresent(value, "projectId", projectId);

    private static bool MatchesIfPresent(JsonElement value, string key, string? expected)
    {
        var field = Field(value, key);
        if (field.ValueKind == JsonValueKind.Undefined) return true;
        return expected is null ? field.ValueKind == JsonValueKind.Null :
            field.ValueKind == JsonValueKind.String && field.GetString() == expected;
    }

    private static ApiFault Uncertain() => new(504, "command_outcome_unknown",
        "Desktop did not confirm the action. Check the task and recent chats before starting another run.");
}
