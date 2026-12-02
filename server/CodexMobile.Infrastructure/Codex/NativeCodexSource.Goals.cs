using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Goals;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeCodexSource : IGoalSource
{
    public Task<GoalPage> GoalAsync(string id, string epoch, CancellationToken ct) => goals?.GoalAsync(id, epoch, ct) ?? Task.FromException<GoalPage>(new ApiFault(501, "not_supported", "Update the backend to manage goals."));
    public Task MutateGoalAsync(string id, GoalMutation request, CommandContext authority, CancellationToken ct) => goals?.MutateGoalAsync(id, request, authority, ct) ?? Task.FromException(new ApiFault(501, "not_supported", "Goal controls are unavailable."));
}
