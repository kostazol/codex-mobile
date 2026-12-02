using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Chats;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Observation;

public interface INativeReadOwner
{
    Task<DesktopOwnerObservation?> OwnerAsync(string id, NativeReadScope scope, JsonElement? metadata, CancellationToken ct);
    Task<string?> ExternalReleasedTurnAsync(string id, NativeReadScope scope, JsonElement thread, CancellationToken ct) =>
        Task.FromResult<string?>(null);
    Task<string?> ExternalHandoffTurnAsync(string id, NativeReadScope scope, JsonElement thread, CancellationToken ct) =>
        Task.FromResult<string?>(null);
    Task<DesktopPendingObservation> PendingAsync(string id, CancellationToken ct);
    Task<string?> ExternalPhaseAsync(string id, NativeReadScope scope, JsonElement thread, string? turnId, CancellationToken ct) =>
        Task.FromResult<string?>(null);
    Task<string[]> ExternalActiveThreadIdsAsync(NativeReadScope scope, string[] seedIds, CancellationToken ct) =>
        Task.FromResult(Array.Empty<string>());
}
internal static class NativeThreadReads
{
    public static async Task<JsonElement> Metadata(NativeSourceContext context, NativeReadScope scope, string id, CancellationToken ct)
    {
        var source = await context.ReadAsync(scope, "thread/read", new { threadId = id, includeTurns = false }, ct).ConfigureAwait(false); var thread = Field(source, "thread");
        if (Text(Field(thread, "id")) != id || Bytes(thread) > 1048576) throw new ApiFault(502, "subagent_source_invalid", "Codex supplied unavailable or oversized thread metadata."); return thread;
    }
    public static Action? Guard(DesktopOwnerObservation? owner) => owner is null ? null : () => { if (!owner.IsCurrent) throw ApiFault.SourceChanged(); };
    public static bool QuietRuntime(JsonElement thread, string phase)
    {
        var status = Field(thread, "status");
        var flags = Field(status, "activeFlags");
        return Text(Field(status, "type")) == phase && (flags.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ||
            flags.ValueKind == JsonValueKind.Array && flags.GetArrayLength() == 0);
    }
    public static JsonElement[] Rows(JsonElement source, string code, string message)
    { var data = Field(source, "data"); if (data.ValueKind != JsonValueKind.Array) throw new ApiFault(502, code, message); return data.EnumerateArray().ToArray(); }

    public static async Task<string?> LatestTurnId(NativeSourceContext context, NativeReadScope scope, string id, CancellationToken ct)
    {
        var result = await context.ReadAsync(scope, "thread/turns/list",
            new { threadId = id, limit = 1, sortDirection = "desc", itemsView = "summary" }, ct).ConfigureAwait(false);
        var rows = Field(result, "data");
        if (Bytes(result) > 1024 * 1024 || rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 1) return null;
        var turnId = Text(Field(rows[0], "id"));
        return turnId is not null && Identifier(turnId) ? turnId : null;
    }

    public static async Task<string?> LatestCatalogTurnAsync(NativeSourceContext context, NativeReadScope scope, string id, CancellationToken ct)
    {
        try { return await LatestTurnId(context, scope, id, ct).ConfigureAwait(false); }
        catch (ApiFault error) when (error.Status == 400 && error.Code == "codex_read_failed") { return null; }
    }
}
public sealed class NativeDesktopReadOwner(NativeSourceContext context, IThreadObservations observations, DesktopSubscriptions subscriptions,
    IDesktopThreadActivityTool? activity = null) : INativeReadOwner
{
    private readonly SemaphoreSlim appToolReads = new(4, 4);

    public async Task<string[]> ExternalActiveThreadIdsAsync(NativeReadScope scope, string[] seedIds, CancellationToken ct)
    {
        context.Check(scope);
        if (activity is null) return [];
        await appToolReads.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var id in seedIds)
            {
                var turn = await NativeThreadReads.LatestCatalogTurnAsync(context, scope, id, ct).ConfigureAwait(false);
                if (turn is null) continue;
                var ids = await activity.ActiveThreadIdsAsync(id, turn, ct).ConfigureAwait(false);
                context.Check(scope);
                return ids;
            }
            context.Check(scope);
            return [];
        }
        finally { appToolReads.Release(); }
    }

    public async Task<string?> ExternalPhaseAsync(string id, NativeReadScope scope, JsonElement thread, string? turnId, CancellationToken ct)
    {
        context.Check(scope);
        if (activity is null || Text(Field(thread, "id")) != id || Text(Field(Field(thread, "status"), "type")) != "notLoaded") return null;
        await appToolReads.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var requireExactTurn = turnId is not null;
            turnId ??= await NativeThreadReads.LatestTurnId(context, scope, id, ct).ConfigureAwait(false);
            if (turnId is null || !Identifier(turnId)) return null;
            // Native history supplies an authenticated caller context. Only a
            // consumer that identifies a particular turn requires that turn
            // to be the Desktop writer's newest live turn as well.
            var phase = requireExactTurn
                ? await activity.PhaseAsync(id, turnId, ct).ConfigureAwait(false)
                : await activity.LatestPhaseAsync(id, turnId, ct).ConfigureAwait(false);
            context.Check(scope);
            return phase == "notLoaded" ? null : phase;
        }
        finally { appToolReads.Release(); }
    }
    public async Task<string?> ExternalReleasedTurnAsync(string id, NativeReadScope scope, JsonElement thread, CancellationToken ct)
    {
        var (turnId, phase) = await ExternalTerminalAsync(id, scope, thread, ct).ConfigureAwait(false);
        return phase == "notLoaded" ? turnId : null;
    }
    public async Task<string?> ExternalHandoffTurnAsync(string id, NativeReadScope scope, JsonElement thread, CancellationToken ct)
    {
        if (!NativeThreadReads.QuietRuntime(thread, "notLoaded")) return null;
        var (turnId, phase) = await ExternalTerminalAsync(id, scope, thread, ct).ConfigureAwait(false);
        return phase is "idle" or "notLoaded" ? turnId : null;
    }
    private async Task<(string? TurnId, string? Phase)> ExternalTerminalAsync(string id, NativeReadScope scope, JsonElement thread, CancellationToken ct)
    {
        context.Check(scope);
        if (activity is null || Text(Field(thread, "id")) != id || Text(Field(Field(thread, "status"), "type")) != "notLoaded") return default;
        await appToolReads.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var turnId = await NativeThreadReads.LatestTurnId(context, scope, id, ct).ConfigureAwait(false);
            if (turnId is null) return default;
            var phase = await activity.ArchivePhaseAsync(id, turnId, ct).ConfigureAwait(false);
            context.Check(scope);
            return (turnId, phase);
        }
        finally { appToolReads.Release(); }
    }
    public async Task<DesktopOwnerObservation?> OwnerAsync(string id, NativeReadScope scope, JsonElement? metadata, CancellationToken ct)
    {
        context.Check(scope);
        if (!observations.Observed().Any(thread => thread.Id == id))
        {
            var thread = metadata ?? await NativeThreadReads.Metadata(context, scope, id, ct).ConfigureAwait(false); context.Check(scope);
            if (!observations.Observed().Any(value => value.Id == id))
            {
                var name = Field(thread, "name"); if (!UsageProjection.Truthy(name)) name = Field(thread, "preview"); var title = UsageProjection.Truthy(name) ? String(name) : "Untitled chat";
                var updated = Field(thread, "updatedAt"); observations.Track(new(id, Clip(title, 160), updated.ValueKind == JsonValueKind.Number ? updated.GetDouble() * 1000 : 0, "unknown", false, null), scope.Version);
            }
        }
        try
        {
            var owner = await subscriptions.OwnerSettingsAsync(id, ct).ConfigureAwait(false);
            for (var index = 0; index < 4 && observations.Observed().FirstOrDefault(thread => thread.Id == id)?.Phase == "unknown"; index++)
            { await Task.Delay(80, ct).ConfigureAwait(false); owner = await subscriptions.OwnerSettingsAsync(id, ct).ConfigureAwait(false); }
            context.Check(scope); NativeThreadReads.Guard(owner)?.Invoke(); return owner;
        }
        catch (ApiFault error) when (error.Code is "desktop_unavailable" or "desktop_owner_unavailable") { context.Check(scope); return null; }
    }
    public Task<DesktopPendingObservation> PendingAsync(string id, CancellationToken ct) => subscriptions.PendingInputsAsync(id, false, ct);
}
