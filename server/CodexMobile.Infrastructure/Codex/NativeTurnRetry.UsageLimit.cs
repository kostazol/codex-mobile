using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Queues;
using CodexMobile.Infrastructure.Codex.Subagents;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeTurnRetry
{
    internal delegate Task<UsageLimitContinuationReadiness> UsageLimitQuotaReader(NativeReadScope scope, string? loadedThreadId, CancellationToken ct);
    internal bool SupportsLocalCodexLbContinuation => sharedSessions is not null;

    internal Task<UsageLimitContinuationReadiness> CheckUsageLimitContinuationAsync(string id, string turnId, string epoch,
        UsageLimitQuotaReader readQuota, CancellationToken ct) => actions.Run(async owned =>
    {
        TurnRetry.Validate(id, turnId);
        var scope = context.Capture(epoch);
        var thread = await RequireUsageLimitTargetAsync(id, turnId, scope, owned).ConfigureAwait(false);
        var loadedThreadId = sharedSessions is not null && (NativeThreadReads.QuietRuntime(thread, "idle") ||
            NativeThreadReads.QuietRuntime(thread, "systemError")) ? id : null;
        return await readQuota(scope, loadedThreadId, owned).ConfigureAwait(false);
    }, ct);

    internal Task<Func<Action, Task>> PrepareUsageLimitContinuationAsync(string id, string turnId, string epoch,
        UsageLimitQuotaReader readQuota, CancellationToken ct) => sharedSessions is null
        ? PrepareDesktopAsync(id, turnId, epoch, TurnAction.UsageLimitContinuation, ct, readQuota)
        : PrepareSharedContinuationAsync(sharedSessions, id, turnId, epoch, ct, readQuota);

    internal Task<Func<Action, Task>> PrepareManualUsageLimitContinuationAsync(string id, string turnId, string epoch, CancellationToken ct) =>
        sharedSessions is null
            ? PrepareDesktopAsync(id, turnId, epoch, TurnAction.UsageLimitContinuation, ct)
            : PrepareSharedContinuationAsync(sharedSessions, id, turnId, epoch, ct, manualUsageLimit: true);

    private async Task<JsonElement> RequireUsageLimitTargetAsync(string id, string turnId, NativeReadScope scope, CancellationToken ct)
    {
        if (scope.VerifiedLocalCodexLb ? !SupportsLocalCodexLbContinuation : string.IsNullOrEmpty(scope.AccountId))
            throw UsageLimitUnsupported();
        var provider = scope.VerifiedLocalCodexLb ? NativeRpc.CodexLbProviderId : "openai";
        var thread = await NativeThreadReads.Metadata(context, scope, id, ct).ConfigureAwait(false);
        SubagentProjection.RequireWritable(thread);
        if (Field(thread, "archived").ValueKind == JsonValueKind.True || Field(thread, "ephemeral").ValueKind != JsonValueKind.False)
            throw ContinuationStale();
        if (Text(Field(thread, "modelProvider")) != provider) throw UsageLimitUnsupported();

        // The metadata returned by thread/read can omit the archive flag. Check
        // the exact ID in the signed-in account's visible catalog before acting.
        var listed = await context.ReadAsync(scope, "thread/list", new
        {
            limit = 1, includedThreadIds = new[] { id }, archived = false, currentAccountOnly = !scope.VerifiedLocalCodexLb,
            modelProviders = new[] { provider }, useStateDbOnly = true
        }, ct).ConfigureAwait(false);
        var rows = Field(listed, "data");
        if (Bytes(listed) > 1048576 || rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 1 ||
            Field(listed, "nextCursor").ValueKind != JsonValueKind.Null)
            throw new ApiFault(502, "source_invalid", "Codex did not confirm the chat's current visibility.", true);
        if (rows.GetArrayLength() == 0) throw ContinuationStale();
        if (Text(Field(rows[0], "id")) != id)
            throw new ApiFault(502, "source_invalid", "Codex returned a different chat.", true);

        var failure = ActivityProjection.Failure(await LatestAsync(id, scope, ct, exact: true).ConfigureAwait(false));
        if (failure?.TurnId != turnId || failure.Kind != "usage_limit") throw ContinuationStale();
        return thread;
    }

    private static async Task RequireUsageLimitQuotaAsync(NativeReadScope scope, string? loadedThreadId, UsageLimitQuotaReader readQuota, CancellationToken ct)
    {
        var rate = await readQuota(scope, loadedThreadId, ct).ConfigureAwait(false);
        if (rate.Allowed != true)
            throw new ApiFault(409, "usage_limit_waiting", "Codex has not confirmed that ordinary usage is available again.", true);
    }

    private async Task<string> RequireUsageLimitRuntimeAsync(string id, JsonElement target, NativeReadScope scope, CancellationToken ct)
    {
        if (NativeThreadReads.QuietRuntime(target, "idle")) return "idle";
        if (NativeThreadReads.QuietRuntime(target, "notLoaded")) return "notLoaded";
        if (!NativeThreadReads.QuietRuntime(target, "systemError")) throw UsageLimitWriterBusy();

        // A terminal usage failure can leave a loaded writer in systemError.
        // The metadata flag alone cannot authorize acquiring a different writer.
        var loaded = await context.ReadAsync(scope, "thread/loaded/list", new { limit = 200 }, ct).ConfigureAwait(false);
        var ids = Field(loaded, "data");
        if (ids.ValueKind != JsonValueKind.Array || ids.GetArrayLength() > 200 ||
            !ids.EnumerateArray().Any(value => Text(value) == id)) throw UsageLimitWriterBusy();
        return "systemError";
    }

    private async Task RequireUsageLimitWorkSettledAsync(string id, NativeReadScope scope, CancellationToken ct)
    {
        if (desktopQueue is not null)
        {
            var pending = await desktopQueue.ReadAsync(id, ct).ConfigureAwait(false);
            DesktopPendingQueue.Validate(pending);
            if (pending.GetArrayLength() != 0) throw UsageLimitWriterBusy();
        }
        var goal = GoalProjection.Project(id, await context.ReadAsync(scope, "thread/goal/get", new { threadId = id }, ct).ConfigureAwait(false));
        if (!goal.GoalKnown || goal.Goal?.Status == "active") throw UsageLimitWriterBusy();
        var queue = await context.ReadAsync(scope, "thread/queue/list", new { threadId = id, limit = 1 }, ct).ConfigureAwait(false);
        var rows = Field(queue, "data");
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 0 || Field(queue, "nextCursor").ValueKind != JsonValueKind.Null)
            throw UsageLimitWriterBusy();
    }

    internal static ApiFault UsageLimitUnsupported() =>
        new(501, "not_supported", "Usage limit continuation is unavailable for this Codex provider.");


    private static ApiFault UsageLimitWriterBusy() =>
        new(409, "turn_continuation_busy", "The Codex chat writer is not currently idle.", true);
}
