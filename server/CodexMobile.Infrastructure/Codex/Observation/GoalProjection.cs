using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using System.Text.Json.Nodes;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Observation;

public sealed record GoalObservation(bool GoalKnown, ThreadGoal? Goal);
public static class GoalProjection
{
    public static GoalPage Page(string id, JsonElement source, string? unavailable = null, ApiFault? activationUnavailable = null)
    {
        var observation = Project(id, source, 16000);
        if (!observation.GoalKnown) throw new ApiFault(503, "goal_unavailable", "The current goal could not be read. Refresh before changing it.", true);
        var raw = Field(source, "goal"); JsonObject? controls = null;
        if (raw.ValueKind == JsonValueKind.Object)
        {
            controls = new() { ["objective"] = NativeJson.Own(Field(raw, "objective")), ["status"] = NativeJson.Own(Field(raw, "status")), ["tokenBudget"] = NativeJson.Own(Field(raw, "tokenBudget")) };
            if (raw.TryGetProperty("createdAt", out var created)) controls["createdAt"] = NativeJson.Own(created);
        }
        var version = Revision(new JsonObject { ["threadId"] = id, ["goal"] = controls });
        var goal = observation.Goal; var editUnavailable = goal?.Objective.StartsWith("Read the Codex goal objective file at ", StringComparison.Ordinal) == true ? "File-backed goals must be edited on the PC." : goal?.Truncated == true ? "The objective is too long to edit here." : null;
        var actions = new List<string>();
        var canActivate = unavailable is null && activationUnavailable is null;
        if (goal is not null && unavailable is null)
        {
            actions.Add("remove");
            if (canActivate && editUnavailable is null) actions.Add("edit");
            if (goal.Status == "active") actions.Add("pause");
            else if (canActivate && goal.Status is "paused" or "blocked" or "usageLimited") actions.Add("resume");
        }
        return new(id, version, goal, actions.ToArray(), goal is null && canActivate,
            unavailable ?? activationUnavailable?.Message, editUnavailable) { UnavailableCode = activationUnavailable?.Code };
    }
    private static long? Nonnegative(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number) && number is >= 0 and <= 9007199254740991 && number == Math.Truncate(number) ? (long)number : null;
    public static GoalObservation Project(string id, JsonElement source, int limit = 2048)
    {
        var goal = Field(source, "goal"); if (goal.ValueKind == JsonValueKind.Null) return new(true, null);
        var status = Text(Field(goal, "status")); var objective = Text(Field(goal, "objective")); var used = Nonnegative(Field(goal, "tokensUsed")); var elapsed = Nonnegative(Field(goal, "timeUsedSeconds")); var budget = Field(goal, "tokenBudget");
        if (Text(Field(goal, "threadId")) != id || objective is null || status is not ("active" or "paused" or "blocked" or "usageLimited" or "budgetLimited" or "complete") || used is null || elapsed is null || budget.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) && Nonnegative(budget) is null) return new(false, null);
        return new(true, new(Clip(objective, limit), Encoding.UTF8.GetByteCount(objective) > limit, status, used.Value, Nonnegative(budget), elapsed.Value));
    }
}
