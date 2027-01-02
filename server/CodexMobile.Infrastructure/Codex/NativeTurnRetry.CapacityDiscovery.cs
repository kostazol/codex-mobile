using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeTurnRetry
{
    private const int CapacityDiscoveryPageSize = 12;

    internal Task<CapacityRetryCandidates> DiscoverCapacityFailuresAsync(string epoch, string? cursor, CancellationToken ct) => actions.Run(async owned =>
    {
        if (cursor is { Length: 0 or > 4096 }) throw new ApiFault(400, "invalid_cursor", "Invalid capacity retry discovery cursor.");
        var scope = context.Capture(epoch).AsBackground();
        var provider = CurrentProvider(scope);
        var page = await context.ReadAsync(scope, "thread/list", new
        {
            limit = CapacityDiscoveryPageSize, cursor, sortKey = "updated_at", sortDirection = "desc", archived = false,
            currentAccountOnly = !scope.VerifiedLocalCodexLb, modelProviders = new[] { provider }, useStateDbOnly = true
        }, owned).ConfigureAwait(false);
        var rows = Field(page, "data");
        var next = Field(page, "nextCursor");
        var nextCursor = Text(next);
        if (Bytes(page) > 4 * 1024 * 1024 || rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > CapacityDiscoveryPageSize ||
            next.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) &&
            (nextCursor is not { Length: > 0 and <= 4096 } || nextCursor == cursor))
            throw new ApiFault(502, "source_invalid", "Codex supplied an unavailable overload discovery page.", true);

        var candidates = new List<CapacityRetryCandidate>();
        var observed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows.EnumerateArray())
        {
            if (Text(Field(row, "id")) is not { } id || !Identifier(id) || !observed.Add(id) || !IsQuietDiscoveryThread(row, provider))
                continue;
            try
            {
                var failure = ActivityProjection.Failure(await LatestAsync(id, scope, owned, exact: true).ConfigureAwait(false));
                if (failure?.Kind != "capacity") continue;
                var metadata = await NativeThreadReads.Metadata(context, scope, id, owned).ConfigureAwait(false);
                if (!IsQuietDiscoveryThread(metadata, provider)) continue;
                var owner = ownerSource is null ? null : await ownerSource.OwnerAsync(id, scope, metadata, owned).ConfigureAwait(false);
                context.Check(scope);
                candidates.Add(new(id, failure.TurnId, owner?.Owner));
            }
            catch (ApiFault error) when (error.Status == 400 && error.Code == "codex_read_failed")
            {
                // Deleted or unmaterialized chats do not block another candidate.
            }
        }
        await context.RequireAsync(scope, owned).ConfigureAwait(false);
        return new CapacityRetryCandidates(candidates.ToArray(), nextCursor);
    }, ct);

    internal Task<CapacityRetryObservation> ObserveCapacityRetryAsync(string id, string failedTurnId, string epoch, CancellationToken ct) => actions.Run<CapacityRetryObservation>(async owned =>
    {
        TurnRetry.Validate(id, failedTurnId);
        var scope = context.Capture(epoch).AsBackground();
        var provider = CurrentProvider(scope);
        var metadata = await NativeThreadReads.Metadata(context, scope, id, owned).ConfigureAwait(false);
        if (!IsInteractiveThread(metadata, provider)) return new(CapacityRetryState.Stale, null, null);
        var owner = ownerSource is null ? null : await ownerSource.OwnerAsync(id, scope, metadata, owned).ConfigureAwait(false);
        var result = await context.ReadAsync(scope, "thread/turns/list", new
        {
            threadId = id, limit = 2, sortDirection = "desc", itemsView = "summary"
        }, owned).ConfigureAwait(false);
        if (Bytes(result) > 1048576) throw new ApiFault(502, "source_budget_exceeded", "The latest turns exceeded their source budget.");
        var turns = NativeThreadReads.Rows(result, "source_invalid", "Codex supplied unavailable turn metadata.");
        if (turns.Length > 2) throw new ApiFault(502, "source_invalid", "Codex did not confirm the latest turns.", true);
        var latest = turns.FirstOrDefault();
        var latestId = Text(Field(latest, "id"));
        if (latestId is null) return new(CapacityRetryState.Stale, null, owner?.Owner);
        if (latestId == failedTurnId)
        {
            var failure = ActivityProjection.Failure(latest);
            return failure?.Kind == "capacity"
                ? new(CapacityRetryState.SameFailure, latestId, owner?.Owner)
                : new(CapacityRetryState.Stale, latestId, owner?.Owner);
        }
        if (turns.Length != 2 || Text(Field(turns[1], "id")) != failedTurnId)
            return new(CapacityRetryState.Stale, latestId, owner?.Owner);
        var status = Text(Field(latest, "status"));
        var nextFailure = ActivityProjection.Failure(latest);
        var state = nextFailure?.Kind == "capacity" ? CapacityRetryState.Overloaded :
            status == "completed" ? CapacityRetryState.Succeeded :
            status is "inProgress" or "running" ? CapacityRetryState.Awaiting : CapacityRetryState.Stopped;
        await context.RequireAsync(scope, owned).ConfigureAwait(false);
        return new(state, latestId, owner?.Owner);
    }, ct);

    private static string CurrentProvider(NativeReadScope scope)
    {
        if (scope.VerifiedLocalCodexLb) return NativeRpc.CodexLbProviderId;
        if (!string.IsNullOrEmpty(scope.AccountId)) return "openai";
        throw new ApiFault(503, "source_unavailable", "The active account is unavailable for overload retry.", true);
    }

    private static bool IsInteractiveThread(JsonElement thread, string provider) =>
        Text(Field(thread, "modelProvider")) == provider && Field(thread, "ephemeral").ValueKind == JsonValueKind.False &&
        Field(thread, "archived").ValueKind is JsonValueKind.False or JsonValueKind.Null or JsonValueKind.Undefined &&
        NativeCatalog.Interactive(thread) && !SubagentProjection.IsSubagent(thread);
}
