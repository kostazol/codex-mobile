using System.Security.Cryptography;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Catalog;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Chats;

namespace CodexMobile.Infrastructure.Codex.Catalog;

/// <summary>Desktop is the scheduler. Only explicit mobile one-off launches have a Bridge-owned association.</summary>
public sealed partial class NativeScheduledTasks(NativeSourceContext context, DesktopAutomationStore store,
    ManualAutomationRuns manual, IDesktopScheduleTools tools, TimeProvider clock, IProjectStateReader projects) : IScheduledTasks
{
    private static string TimeZone => TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out var zone)
        ? zone : TimeZoneInfo.Local.Id;
    private static ApiFault Stale() => new(409, "automation_changed", "This task changed. Refresh before continuing.");
    private static ApiFault Missing() => new(404, "automation_not_found", "This scheduled task is no longer available.");
    private static string Revision(DesktopAutomation task) => Convert.ToHexStringLower(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(task with { Prompt = null, EnvironmentConfigPath = null }, ApiJson.Wire)));

    private static ScheduledTaskSummary Summary(DesktopAutomation row, DesktopScheduleSupport support, int manualCount)
    {
        bool cron = row.Kind == "cron" && row.Environment is "local" or "worktree" &&
            !string.IsNullOrEmpty(row.Model) && !string.IsNullOrEmpty(row.ReasoningEffort) &&
            (row.ProjectId is null || ScheduledTaskCommands.Identifier(row.ProjectId));
        bool heartbeat = row.Kind == "heartbeat" && Guid.TryParseExact(row.TargetThreadId, "D", out _);
        bool editable = row.SupportedTarget && (cron || heartbeat) && row.Status is "ACTIVE" or "PAUSED";
        return new(row.Id, row.Name, row.Kind, row.Status, row.Rrule, Revision(row), row.ProjectId, row.Model,
            row.ReasoningEffort, row.NextRunAt, row.LastRunAt, checked(row.RunCount + manualCount),
            support.Manage && editable, support.Run && cron && editable && row.Environment == "local");
    }

    private static ThreadSummary Bind(ThreadSummary chat, DesktopAutomation task)
    {
        var fields = chat.Additional?.ToDictionary(StringComparer.Ordinal) ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        fields["automationId"] = JsonSerializer.SerializeToElement(task.Id);
        fields["automationName"] = JsonSerializer.SerializeToElement(task.Name);
        return chat with { Additional = fields };
    }

    // Schedule metadata is optional on ordinary lists. A closed or incompatible
    // Desktop database must never obscure unrelated chats or change pagination.
    internal async Task<ThreadSummary[]> DecorateAsync(string epoch, ThreadSummary[] rows, CancellationToken ct) =>
        (await DecorateForSearchAsync(epoch, rows, ct).ConfigureAwait(false)).Rows;

    internal async Task<(ThreadSummary[] Rows, bool Complete)> DecorateForSearchAsync(string epoch, ThreadSummary[] rows, CancellationToken ct)
    {
        if (rows.Length == 0) return (rows, true);
        try
        {
            var ids = rows.Select(row => row.Id).Distinct(StringComparer.Ordinal).ToArray();
            var index = (await store.MembershipAsync(ids, ct).ConfigureAwait(false)).ToDictionary(StringComparer.Ordinal);
            var expected = ids.ToHashSet(StringComparer.Ordinal);
            var links = (await manual.ReadAsync(epoch, ct).ConfigureAwait(false)).Where(run =>
                expected.Contains(run.ThreadId) && !index.ContainsKey(run.ThreadId)).ToArray();
            if (links.Length > 0)
            {
                var tasks = (await store.ListAsync(ct).ConfigureAwait(false)).ToDictionary(row => row.Id);
                foreach (var run in links)
                    if (tasks.TryGetValue(run.TaskId, out var task)) index[run.ThreadId] = task;
            }
            return (rows.Select(row => index.TryGetValue(row.Id, out var task) ? Bind(row, task) : row).ToArray(), true);
        }
        catch (ApiFault e) when (e.Code is "automations_unavailable" or "automation_runs_unavailable") { return (rows, false); }
    }

    public async Task<ScheduledTaskList> ListAsync(string epoch, CancellationToken ct)
    {
        var scope = context.Capture(epoch);
        var definitions = await store.ListAsync(ct).ConfigureAwait(false);
        var counts = (await manual.ReadAsync(epoch, ct).ConfigureAwait(false)).CountBy(r => r.TaskId).ToDictionary();
        var support = await tools.ScheduleSupportAsync(ct).ConfigureAwait(false);
        await context.RequireAsync(scope, ct).ConfigureAwait(false);
        return new(definitions.Select(task => Summary(task, support, counts.GetValueOrDefault(task.Id))).ToArray(),
            TimeZone, support.Manage);
    }

    public async Task<ScheduledTaskDetailPage> DetailAsync(string epoch, string id, string? cursor, CancellationToken ct)
    {
        var scope = context.Capture(epoch);
        var task = await store.FindAsync(id, ct).ConfigureAwait(false) ?? throw Missing();
        var local = (await manual.ReadAsync(epoch, ct).ConfigureAwait(false)).Where(r => r.TaskId == id)
            .OrderByDescending(r => r.CreatedAt).ThenBy(r => r.ThreadId, StringComparer.Ordinal).ToArray();
        var snapshot = CatalogCodec.Revision(new { epoch, id, task = Revision(task), local.Length, last = local.FirstOrDefault()?.ThreadId });
        var (nativeIndex, localIndex) = Decode(cursor, snapshot, task.RunCount, local.Length);
        var runs = await store.RunsAsync(id, nativeIndex, 21, ct).ConfigureAwait(false);
        var page = new List<ScheduledRun>();
        var consumed = 0;
        while (page.Count < 20 && (consumed < runs.Length || localIndex < local.Length))
        {
            var oneOff = localIndex < local.Length && (consumed == runs.Length || local[localIndex].CreatedAt >= runs[consumed].CreatedAt);
            if (oneOff)
            {
                var run = local[localIndex++];
                page.Add(new(Chat(task, run.ThreadId, task.Name, run.CreatedAt), "MANUAL", run.CreatedAt, true));
            }
            else
            {
                var run = runs[consumed++];
                page.Add(new(Chat(task, run.ThreadId, string.IsNullOrWhiteSpace(run.Title) ? task.Name : run.Title, run.CreatedAt),
                    run.Status, run.CreatedAt));
            }
        }
        if (Revision(await store.FindAsync(id, ct).ConfigureAwait(false) ?? throw Missing()) != Revision(task)) throw Stale();
        var support = await tools.ScheduleSupportAsync(ct).ConfigureAwait(false);
        await context.RequireAsync(scope, ct).ConfigureAwait(false);
        var next = consumed < runs.Length || localIndex < local.Length
            ? FormattableString.Invariant($"{snapshot}.{nativeIndex + consumed}.{localIndex}") : null;
        return new(Summary(task, support, local.Length), task.Prompt ?? "", page.ToArray(), TimeZone, next);
    }

    private static ThreadSummary Chat(DesktopAutomation task, string id, string title, long createdAt) =>
        Bind(new ThreadSummary(id, title, createdAt, "unknown", false, null) { ProjectId = task.ProjectId }, task);

    private static (int, int) Decode(string? cursor, string snapshot, int total, int manualTotal)
    {
        if (cursor is null) return (0, 0);
        var parts = cursor.Split('.');
        if (parts.Length != 3 || !int.TryParse(parts[1], out var offset) || !int.TryParse(parts[2], out var local) ||
            offset < 0 || local < 0 || (long)offset + local == 0 || ((long)offset + local) % 20 != 0) throw ApiFault.InvalidRequest();
        if (parts[0] != snapshot || offset > total || local > manualTotal) throw Stale();
        return (offset, local);
    }
}
