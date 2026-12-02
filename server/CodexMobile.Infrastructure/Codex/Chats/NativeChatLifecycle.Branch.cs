using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Chats;

public sealed partial class NativeChatLifecycle
{
    public Task<ThreadSummary> BranchThreadAsync(string id, BranchRequest request, BranchCheckpoints checkpoints, ThreadSummary? known, CommandContext authority, CancellationToken ct) => actions.Run(async owned =>
    {
        authority = Guarded(authority); var scope = source.Capture(authority.Epoch); await Admit(scope, authority, owned).ConfigureAwait(false);
        var thread = await NativeThreadReads.Metadata(source, scope, id, owned).ConfigureAwait(false); SubagentProjection.RequireWritable(thread); var cwd = Text(Field(thread, "cwd"));
        if (UsageProjection.Truthy(Field(thread, "ephemeral")) || UsageProjection.Truthy(Field(thread, "archived")) || string.IsNullOrEmpty(cwd)) throw new ApiFault(409, "branch_unavailable", "This conversation does not support a persistent branch.");
        // The fork inherits stored native context. Its acknowledgement does
        // not prove that Desktop copied the parent chat's project membership.
        var decorated = await catalog.DecorateAsync(scope, new(id, "", 0, "unknown", false, null), thread, owned,
            includeDesktopAssignments: false).ConfigureAwait(false); var destination = known;
        IDisposable? hold = null;
        try
        {
            if (destination is null)
            {
                await ValidateBoundary(id, request, scope, owned).ConfigureAwait(false); await Admit(scope, authority, owned).ConfigureAwait(false); await checkpoints.Dispatch().ConfigureAwait(false);
                var result = await source.CommandAsync(scope, NativeCommand.ForkThread, new { threadId = id, lastTurnId = request.TurnId, excludeTurns = true }, Verify(scope, authority, owned), owned, BranchNotDispatched.From).ConfigureAwait(false);
                var created = Field(result, "thread"); var targetId = Text(Field(created, "id"));
                if (Bytes(result) > 1048576 || targetId is null || !Identifier(targetId) || targetId == id) throw new ApiFault(504, "command_outcome_unknown", "The server did not confirm the branch identity.");
                var title = Field(created, "name"); if (!UsageProjection.Truthy(title)) title = Field(thread, "name"); if (!UsageProjection.Truthy(title)) title = Field(thread, "preview");
                var updated = Field(created, "updatedAt");
                destination = new(targetId, Clip(UsageProjection.Truthy(title) ? String(title) : "Branch", 160), updated.ValueKind == JsonValueKind.Number && updated.GetDouble() != 0 ? updated.GetDouble() * 1000 : clock.GetUtcNow().ToUnixTimeMilliseconds(), "idle", false, decorated.Project) { ProjectId = decorated.ProjectId };
                // A valid fork acknowledgement must leave a recoverable ID
                // even if its source changes while acquiring the session hold.
                try { hold = await sessions.HoldCreatedAsync(targetId, scope, owned).ConfigureAwait(false); }
                finally { await checkpoints.Created(destination).ConfigureAwait(false); }
                sessions.Remember(targetId, scope, result);
            }
            await source.RequireAsync(scope, owned).ConfigureAwait(false); var target = await NativeThreadReads.Metadata(source, scope, destination.Id, owned).ConfigureAwait(false);
            var turns = await source.ReadAsync(scope, "thread/turns/list", new { threadId = destination.Id, limit = 1, sortDirection = "desc", itemsView = "summary" }, owned).ConfigureAwait(false); var data = Field(turns, "data"); var latest = data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0 ? data[0] : default;
            bool same;
            try { same = Text(Field(target, "cwd")) is { } targetPath && ProjectDirectories.Same(targetPath, cwd); } catch { same = false; }
            if (Text(Field(target, "forkedFromId")) != id || UsageProjection.Truthy(Field(target, "ephemeral")) || SubagentProjection.IsSubagent(target) || !same || Text(Field(target, "projectId")) != Text(Field(thread, "projectId")) || Text(Field(latest, "id")) != request.TurnId || Text(Field(latest, "status")) == "inProgress") throw new ApiFault(504, "command_outcome_unknown", "The created branch is retained, but its context could not yet be confirmed. Retry this operation.");
            await source.RequireAsync(scope, owned).ConfigureAwait(false); observations.Track(destination, scope.Version); InvalidateChats(scope.Epoch); return destination;
        }
        finally { hold?.Dispose(); }
    }, ct);
    private async Task ValidateBoundary(string id, BranchRequest request, NativeReadScope scope, CancellationToken ct)
    {
        string? cursor = null; var seen = new HashSet<string>(StringComparer.Ordinal); long total = 0;
        for (var page = 0; page < 200; page++)
        {
            var parameters = new Dictionary<string, object?> { ["threadId"] = id, ["turnId"] = request.TurnId, ["limit"] = 50, ["sortDirection"] = "desc" }; if (cursor is not null) parameters["cursor"] = cursor;
            var response = await source.ReadAsync(scope, "thread/items/list", parameters, ct).ConfigureAwait(false); total += Bytes(response); var data = Field(response, "data"); if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > 50 || total > 16 * 1024 * 1024) break;
            foreach (var entry in data.EnumerateArray())
            {
                var turn = Field(entry, "turnId"); if (turn.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) && Text(turn) != request.TurnId) throw new ApiFault(409, "branch_boundary_changed", "The selected response no longer belongs to this turn. Refresh the chat.");
                var item = Field(entry, "item"); if (item.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) item = entry;
                if (Text(Field(item, "id")) != request.MessageId) continue;
                if (Text(Field(item, "type")) != "agentMessage") throw new ApiFault(409, "branch_boundary_unavailable", "Choose an assistant response to branch from."); return;
            }
            var next = Field(response, "nextCursor"); if (!UsageProjection.Truthy(next)) throw new ApiFault(409, "branch_boundary_unavailable", "The selected response is no longer available. Refresh the chat.");
            cursor = Text(next); if (cursor is null || cursor.Length > 2400 || !seen.Add(cursor)) break;
        }
        throw new ApiFault(503, "branch_source_budget", "This response could not be verified within the source budget. No branch was created.", true);
    }
}
