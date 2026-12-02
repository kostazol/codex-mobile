using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Observation;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Goals;

public interface IGoalSource
{
    Task<GoalPage> GoalAsync(string id, string epoch, CancellationToken ct);
    Task MutateGoalAsync(string id, GoalMutation request, CommandContext authority, CancellationToken ct);
}

public static class GoalText
{
    // String.trim in the established API follows ECMAScript whitespace, including
    // BOM and excluding NEXT LINE. Do not change an objective during migration.
    public static string Trim(string value) => value.Trim('\u0009', '\u000a', '\u000b', '\u000c', '\u000d', '\u0020', '\u00a0', '\u1680', '\u2000', '\u2001', '\u2002', '\u2003', '\u2004', '\u2005', '\u2006', '\u2007', '\u2008', '\u2009', '\u200a', '\u2028', '\u2029', '\u202f', '\u205f', '\u3000', '\ufeff');
    public static void Validate(GoalMutation input)
    {
        OperationIdentifier.Validate(input.OperationId);
        if (input.ExpectedRevision is null || input.ExpectedRevision.EnumerateRunes().Count() is < 1 or > 128 || input.Action is not ("create" or "edit" or "pause" or "resume" or "remove")) throw ApiFault.InvalidRequest();
        if (input.Action is "create" or "edit")
        {
            if (input.Objective is null || Trim(input.Objective).Length == 0 || Encoding.UTF8.GetByteCount(input.Objective) > 16000) throw new ApiFault(400, "invalid_goal", "Enter a goal of at most 16000 UTF-8 bytes.");
        }
        else if (input.Objective is not null) throw new ApiFault(400, "invalid_goal", "Unexpected goal fields.");
    }
}

public sealed class GoalQuery(ICodexSource source)
{
    public async Task<GoalPage> ReadAsync(string id, string epoch, CancellationToken ct)
    {
        QuestionQuery.Validate(id);
        var page = await Require(source).GoalAsync(id, epoch, ct).ConfigureAwait(false);
        if (Encoding.UTF8.GetByteCount(LegacyJson.Stringify(JsonSerializer.SerializeToElement(page, ApiJson.Wire))) > 65536) throw new ApiFault(502, "source_budget_exceeded", "Goal exceeds the response budget.");
        return page;
    }
    internal static IGoalSource Require(ICodexSource source) => source as IGoalSource ?? throw new ApiFault(501, "not_supported", "Update the backend to manage goals.");
}

public sealed class GoalCommands(ICodexSource source, CommandJournal journal)
{
    public Task<CommandResult> ExecuteAsync(string id, JsonElement request, CommandContext authority, CancellationToken ct)
    {
        QuestionQuery.Validate(id); var raw = request.Clone(); var input = raw.Deserialize<GoalMutation>(ApiJson.Wire) ?? throw ApiFault.InvalidRequest(); GoalText.Validate(input);
        var goals = GoalQuery.Require(source); var payload = new System.Text.Json.Nodes.JsonObject { ["thread"] = id, ["kind"] = "goal" };
        foreach (var field in raw.EnumerateObject()) payload[field.Name] = LegacyJson.Own(field.Value);
        using var document = JsonDocument.Parse(LegacyJson.Stringify(payload));
        return journal.ExecuteAsync(authority.Scope, input.OperationId, document.RootElement.Clone(), CommandAction.Settings, async () =>
        {
            await authority.Admit().ConfigureAwait(false); await goals.MutateGoalAsync(id, input, authority, CancellationToken.None).ConfigureAwait(false); return new(CommandAction.Settings);
        }, authority.Admit, ct);
    }
}
