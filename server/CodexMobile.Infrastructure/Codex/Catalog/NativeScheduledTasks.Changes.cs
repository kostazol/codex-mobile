using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Catalog;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Observation;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public sealed partial class NativeScheduledTasks
{
    private readonly SemaphoreSlim changes = new(1, 1);
    private static ApiFault Unconfirmed() => new(504, "command_outcome_unknown",
        "Desktop did not confirm the action. Refresh tasks and recent chats before another action.");

    private async Task<(string Thread, string Turn)> CallerAsync(NativeReadScope scope, CancellationToken ct)
    {
        // App tools require a real local thread and turn as caller context. A cron target
        // is supplied separately and can never be inferred from this thread's project.
        var result = await context.ReadAsync(scope, "thread/list", new
        {
            limit = 5, sortKey = "updated_at", sortDirection = "desc", useStateDbOnly = true, archived = false,
            sourceKinds = new[] { "cli", "vscode", "appServer" }
        }, ct).ConfigureAwait(false);
        var rows = Field(result, "data");
        if (rows.ValueKind == JsonValueKind.Array)
            foreach (var row in rows.EnumerateArray().Take(5))
            {
                var id = Text(Field(row, "id"));
                if (id is null || !Identifier(id)) continue;
                var turn = await NativeThreadReads.LatestCatalogTurnAsync(context, scope, id, ct).ConfigureAwait(false);
                if (turn is not null) return (id, turn);
            }
        throw new ApiFault(409, "desktop_caller_required", "Open a local chat in Desktop before managing scheduled tasks.");
    }

    private async Task<string> ProjectAsync(NativeReadScope scope, (string Thread, string Turn) caller,
        string id, bool creating, CancellationToken ct)
    {
        // The Desktop caller may be a chat in a completely different project.
        var catalog = await tools.ProjectsAsync(caller.Thread, caller.Turn, ct).ConfigureAwait(false);
        var matches = catalog.Where(p => p.Id == id).ToArray();
        if (creating && matches.Length == 0)
        {
            // The PC's project picker may use the native ID for a legacy local project.
            var saved = await projects.ReadAsync(ct).ConfigureAwait(false);
            var aliases = await NativeProjectIndex.ReadNativeAliasesAsync(context, scope, saved, projects.ProfileHome, ct).ConfigureAwait(false);
            if (aliases is null || aliases.GetValueOrDefault(id) != id) throw Stale();
            matches = catalog.Where(p => aliases.GetValueOrDefault(p.Id) == id).ToArray();
        }
        if (matches is not [{ Kind: "local", HostId: "local" }]) throw Stale();
        return matches[0].Id;
    }

    private static DesktopAutomation Desired(ScheduledTaskRequest request, DesktopAutomation? current)
    {
        if (current is null)
            return new("", request.Name!, "cron", request.Status!, request.Rrule!, request.ProjectId, null, "local",
                request.Model ?? "gpt-5.4", request.ReasoningEffort ?? "low", null, null, 0, 0, request.Prompt);
        if (request.Revision != Revision(current)) throw Stale();
        return request.Action switch
        {
            "pause" when current.Status == "ACTIVE" => current with { Status = "PAUSED" },
            "resume" when current.Status == "PAUSED" => current with { Status = "ACTIVE" },
            "update" when request.Rrule == current.Rrule || ScheduledTaskCommands.SupportedSchedule(request.Rrule!) =>
                current with { Name = request.Name!, Prompt = request.Prompt, Rrule = request.Rrule! },
            "update" => throw ApiFault.InvalidRequest(),
            "run" => current,
            _ => throw Stale()
        };
    }

    internal static object Arguments(DesktopAutomation task, bool run)
    {
        if (run)
        {
            object target = task.ProjectId is null ? new { type = "projectless" }
                : new { type = "project", projectId = task.ProjectId, environment = new { type = "local" } };
            return new { title = task.Name, prompt = task.Prompt, target, model = task.Model, thinking = task.ReasoningEffort };
        }
        var values = new Dictionary<string, object?>
        {
            ["mode"] = task.Id.Length == 0 ? "create" : "update", ["kind"] = task.Kind,
            ["name"] = task.Name, ["prompt"] = task.Prompt, ["rrule"] = task.Rrule, ["status"] = task.Status
        };
        if (task.Id.Length != 0) values["id"] = task.Id;
        if (task.Kind == "heartbeat") values["targetThreadId"] = task.TargetThreadId;
        else
        {
            values["projectId"] = task.ProjectId;
            values["executionEnvironment"] = task.Environment;
            values["model"] = task.Model;
            values["reasoningEffort"] = task.ReasoningEffort;
            if (task.EnvironmentConfigPath is not null) values["localEnvironmentConfigPath"] = task.EnvironmentConfigPath;
        }
        return values;
    }

    public async Task<ThreadSummary?> ChangeAsync(ScheduledTaskRequest request, CommandContext authority, CancellationToken ct)
    {
        if (!await changes.WaitAsync(TimeSpan.FromSeconds(4), ct).ConfigureAwait(false))
            throw new ApiFault(503, "source_busy", "Another schedule change is pending.", true);
        try
        {
            var scope = context.Capture(authority.Epoch);
            var caller = await CallerAsync(scope, ct).ConfigureAwait(false);
            var support = await tools.ScheduleSupportAsync(ct).ConfigureAwait(false);
            var run = request.Action == "run";
            var before = request.Action == "create" ? await store.ListAsync(ct).ConfigureAwait(false) : null;
            if (before is { Length: >= 256 }) throw new ApiFault(409, "automation_limit", "This PC has too many scheduled tasks.");
            var current = request.TaskId is null ? null : await store.FindAsync(request.TaskId, ct).ConfigureAwait(false) ?? throw Missing();
            var target = Desired(request, current);
            var summary = Summary(target, support, 0);
            if (string.IsNullOrEmpty(target.Prompt) || !(run ? summary.CanRun : summary.CanEdit))
                throw new ApiFault(501, "not_supported", "Desktop does not support this scheduled task action.");
            if ((run || before is not null) && target.ProjectId is { } projectId)
                target = target with { ProjectId = await ProjectAsync(scope, caller, projectId, before is not null, ct).ConfigureAwait(false) };
            if (run) await manual.RequireCapacityAsync(scope.Epoch, ct).ConfigureAwait(false);
            async Task Admit()
            {
                if (current is not null && await store.FindAsync(current.Id, ct).ConfigureAwait(false) != current)
                    throw Stale();
                await authority.Admit().ConfigureAwait(false);
                context.Check(scope);
                authority.RequireDispatch();
            }
            var created = await tools.ApplyScheduleAsync(run, caller.Thread, caller.Turn, request.OperationId,
                Arguments(target, run), Admit, ct).ConfigureAwait(false);
            // After dispatch a readback failure cannot safely be retried as a fresh mutation.
            try
            {
                context.Check(scope);
                if (run)
                {
                    if (created is null || !Identifier(created) || created == caller.Thread) throw Unconfirmed();
                    if ((await store.MembershipAsync([created], ct).ConfigureAwait(false)).ContainsKey(created)) throw Unconfirmed();
                    var at = clock.GetUtcNow().ToUnixTimeMilliseconds();
                    await manual.AddAsync(scope.Epoch, target.Id, created, at, request.OperationId, ct).ConfigureAwait(false);
                    return Chat(target, created, target.Name, at);
                }
                var id = target.Id;
                if (before is not null)
                {
                    var prior = before.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
                    var added = (await store.ListAsync(ct).ConfigureAwait(false))
                        .Where(t => !prior.Contains(t.Id) && t.Name == target.Name && t.ProjectId == target.ProjectId).ToArray();
                    if (added.Length != 1) throw Unconfirmed();
                    id = added[0].Id;
                }
                var after = await store.FindAsync(id, ct).ConfigureAwait(false);
                if (after is null || after.Kind != target.Kind || after.Name != target.Name || after.Status != target.Status ||
                    after.Rrule != target.Rrule || after.Prompt != target.Prompt || after.TargetThreadId != target.TargetThreadId ||
                    after.ProjectId != target.ProjectId || after.Environment != target.Environment || after.Model != target.Model ||
                    after.ReasoningEffort != target.ReasoningEffort || after.EnvironmentConfigPath != target.EnvironmentConfigPath)
                    throw Unconfirmed();
                return null;
            }
            catch { throw Unconfirmed(); }
        }
        finally { changes.Release(); }
    }
}
