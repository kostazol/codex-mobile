using System.Text.Json;
using System.Text.RegularExpressions;
using CodexMobile.Contracts;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;

namespace CodexMobile.Core.Catalog;

public interface IScheduledTaskHost
{
    IScheduledTasks? Scheduler { get; }
}

public interface IScheduledTasks
{
    Task<ScheduledTaskList> ListAsync(string epoch, CancellationToken ct);
    Task<ScheduledTaskDetailPage> DetailAsync(string epoch, string id, string? cursor, CancellationToken ct);
    Task<ThreadSummary?> ChangeAsync(ScheduledTaskRequest request, CommandContext authority, CancellationToken ct);
}

public sealed class ScheduledTaskCommands(ICodexSource source, CommandJournal journal)
{
    public IScheduledTasks Scheduler => (source as IScheduledTaskHost)?.Scheduler ??
        throw new ApiFault(501, "not_supported", "Update the PC backend and open Desktop to use scheduled tasks.");

    public static bool Identifier(string? id) => id is { Length: > 0 and <= 128 } &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    public static bool SupportedSchedule(string rule)
    {
        if (rule.Length is 0 or > 160) return false;
        if (rule.StartsWith("RRULE:", StringComparison.Ordinal)) rule = rule[6..];
        var parts = rule.Split(';');
        if (parts.Length == 2 && parts[0] == "FREQ=HOURLY")
            return Regex.IsMatch(parts[1], @"\AINTERVAL=(?:[1-9]|1[0-9]|2[0-4])\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (parts.Length != 4 || parts[0] != "FREQ=WEEKLY") return false;
        var days = parts.FirstOrDefault(p => p.StartsWith("BYDAY=", StringComparison.Ordinal))?[6..].Split(',');
        if (days is not { Length: > 0 and <= 7 } || days.Distinct().Count() != days.Length ||
            days.Any(day => day is not ("MO" or "TU" or "WE" or "TH" or "FR" or "SA" or "SU"))) return false;
        bool TimePart(string key, int max)
        {
            var text = parts.FirstOrDefault(p => p.StartsWith(key, StringComparison.Ordinal))?[key.Length..];
            return text is { Length: 1 or 2 } && text.All(char.IsAsciiDigit) && int.TryParse(text, out var n) && n <= max;
        }
        return TimePart("BYHOUR=", 23) && TimePart("BYMINUTE=", 59);
    }

    public static void Validate(ScheduledTaskRequest request)
    {
        OperationIdentifier.Validate(request.OperationId);
        bool create = request.Action == "create";
        if (!create && request.Action is not ("pause" or "resume" or "update" or "run")) throw ApiFault.InvalidRequest();
        if (create)
        {
            if (request.TaskId is not null || request.Revision is not null ||
                request.ProjectId is not null && !Identifier(request.ProjectId) ||
                request.Status is not ("ACTIVE" or "PAUSED") ||
                request.Model is not null && (request.Model.Length is 0 or > 100 ||
                    request.Model.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_'))) ||
                request.ReasoningEffort is not (null or "none" or "minimal" or "low" or "medium" or "high" or "xhigh" or "max" or "ultra"))
                throw ApiFault.InvalidRequest();
        }
        else if (!Identifier(request.TaskId) || request.Revision is not { Length: 64 } ||
            !request.Revision.All(char.IsAsciiHexDigit) || request.ProjectId is not null || request.Model is not null ||
            request.ReasoningEffort is not null || request.Status is not null) throw ApiFault.InvalidRequest();
        if (create || request.Action == "update")
        {
            if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 120 || request.Name.Any(char.IsControl) ||
                string.IsNullOrWhiteSpace(request.Prompt) || request.Prompt.Length > 10000 || request.Prompt.Contains('\0') ||
                string.IsNullOrWhiteSpace(request.Rrule) || request.Rrule.Length > 2048 ||
                create && !SupportedSchedule(request.Rrule)) throw ApiFault.InvalidRequest();
        }
        else if (request.Name is not null || request.Prompt is not null || request.Rrule is not null)
            throw ApiFault.InvalidRequest();
    }

    public Task<CommandResult> ChangeAsync(ScheduledTaskRequest request, CommandContext authority, CancellationToken ct)
    {
        Validate(request);
        var target = Scheduler;
        var action = request.Action == "run" ? CommandAction.Create : CommandAction.Settings;
        var intent = JsonSerializer.SerializeToElement(new { kind = "scheduled-task", epoch = authority.Epoch, request }, ApiJson.Wire);
        return journal.ExecuteAsync(authority.Scope, request.OperationId, intent, action, async () =>
        {
            await authority.Admit().ConfigureAwait(false);
            var thread = await target.ChangeAsync(request, authority, CancellationToken.None).ConfigureAwait(false);
            if (request.Action == "run" && !Identifier(thread?.Id))
                throw new ApiFault(504, "command_outcome_unknown", "Check Scheduled before trying again.");
            return new CommandEffect(action, thread);
        }, authority.Admit, ct);
    }
}
