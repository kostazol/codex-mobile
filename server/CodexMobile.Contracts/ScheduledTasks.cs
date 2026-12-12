namespace CodexMobile.Contracts;

public sealed record ScheduledTaskSummary(string Id, string Name, string Kind, string Status, string Rrule, string Revision,
    string? ProjectId, string? Model, string? ReasoningEffort, long? NextRunAt, long? LastRunAt,
    int RunCount, bool CanEdit, bool CanRun);
public sealed record ScheduledTaskList(ScheduledTaskSummary[] Tasks, string TimeZone, bool CanCreate);
public sealed record ScheduledRun(ThreadSummary Chat, string Status, long CreatedAt, bool Manual = false);
public sealed record ScheduledTaskDetailPage(ScheduledTaskSummary Task, string Prompt, ScheduledRun[] Runs, string TimeZone, string? NextCursor)
{
    public override string ToString() => nameof(ScheduledTaskDetailPage);
}
public sealed record ScheduledTaskRequest(string OperationId, string Action, string? TaskId = null, string? Revision = null,
    string? Name = null, string? Prompt = null, string? Rrule = null, string? ProjectId = null, string? Model = null,
    string? ReasoningEffort = null, string? Status = null)
{
    public override string ToString() => nameof(ScheduledTaskRequest);
}
