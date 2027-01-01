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
    private const int UsageLimitDiscoveryPageSize = 12;

    internal Task<UsageLimitCandidates> DiscoverUsageLimitFailuresAsync(string epoch, string? cursor, CancellationToken ct) => actions.Run(async owned =>
    {
        if (cursor is { Length: 0 or > 4096 }) throw new ApiFault(400, "invalid_cursor", "Invalid usage-limit discovery cursor.");
        var scope = context.Capture(epoch).AsBackground();
        if (scope.VerifiedLocalCodexLb ? !SupportsLocalCodexLbContinuation : string.IsNullOrEmpty(scope.AccountId))
            throw UsageLimitUnsupported();
        var provider = scope.VerifiedLocalCodexLb ? NativeRpc.CodexLbProviderId : "openai";
        // Use the indexed interactive catalog and keep this page independent of
        // Mobile navigation. The source fences the active provider and account.
        var page = await context.ReadAsync(scope, "thread/list", new
        {
            limit = UsageLimitDiscoveryPageSize, cursor, sortKey = "updated_at", sortDirection = "desc", archived = false,
            currentAccountOnly = !scope.VerifiedLocalCodexLb, modelProviders = new[] { provider }, useStateDbOnly = true
        }, owned).ConfigureAwait(false);
        var rows = Field(page, "data");
        var next = Field(page, "nextCursor");
        var nextCursor = Text(next);
        if (Bytes(page) > 4 * 1024 * 1024 || rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > UsageLimitDiscoveryPageSize ||
            next.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) &&
            (nextCursor is not { Length: > 0 and <= 4096 } || nextCursor == cursor))
            throw new ApiFault(502, "source_invalid", "Codex supplied an unavailable quota-failure discovery page.", true);

        var candidates = new List<UsageLimitCandidate>();
        var observed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows.EnumerateArray())
        {
            if (Text(Field(row, "id")) is not { } id || !Identifier(id) || !observed.Add(id) || !IsQuietDiscoveryThread(row, provider))
                continue;
            try
            {
                var failure = ActivityProjection.Failure(await LatestAsync(id, scope, owned, exact: true).ConfigureAwait(false));
                if (failure?.Kind != "usage_limit") continue;
                // A catalog row can outlive a newly active or archived session.
                // Verify the exact runtime before returning a candidate.
                var metadata = await NativeThreadReads.Metadata(context, scope, id, owned).ConfigureAwait(false);
                if (IsQuietDiscoveryThread(metadata, provider)) candidates.Add(new(id, failure.TurnId));
            }
            catch (ApiFault error) when (error.Status == 400 && error.Code == "codex_read_failed")
            {
                // The chat may have been removed or may have no materialized turns.
            }
        }
        await context.RequireAsync(scope, owned).ConfigureAwait(false);
        return new UsageLimitCandidates(candidates.ToArray(), nextCursor);
    }, ct);

    private static bool IsQuietDiscoveryThread(JsonElement thread, string provider) =>
        Text(Field(thread, "modelProvider")) == provider && Field(thread, "ephemeral").ValueKind == JsonValueKind.False &&
        Field(thread, "archived").ValueKind is JsonValueKind.False or JsonValueKind.Null or JsonValueKind.Undefined &&
        NativeCatalog.Interactive(thread) && !SubagentProjection.IsSubagent(thread) &&
        (NativeThreadReads.QuietRuntime(thread, "idle") || NativeThreadReads.QuietRuntime(thread, "notLoaded") ||
            NativeThreadReads.QuietRuntime(thread, "systemError"));
}
