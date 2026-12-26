using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Observation;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Only runtime and newest-turn identity/status survive a bounded native summary read.</summary>
public sealed record NativePushState(string? TurnId, string? TurnStatus, string Runtime)
{
    public bool ExternalDesktop { get; init; }
    public bool Known => Runtime is "active" or "idle" or "waiting";
    public bool Idle => Runtime == "idle" && TurnStatus == "completed" && TurnId is not null;
    public string Phase => Runtime == "waiting" || TurnStatus == "failed" ? "waiting"
        : Runtime == "active" || TurnStatus == "inProgress" ? "running" : Known ? "idle" : "unknown";
    public JsonObject Project() => new()
    {
        ["resumeState"] = "resumed", ["threadRuntimeStatus"] = new JsonObject { ["type"] = Runtime },
        ["requests"] = new JsonArray(),
        ["turns"] = TurnId is null ? new JsonArray() : new JsonArray(new JsonObject { ["turnId"] = TurnId, ["status"] = TurnStatus })
    };
}

public sealed class NativePushReadScope(long version, Func<bool> current, Func<string, CancellationToken, Task<NativePushState>> read,
    Func<string, string, string, CancellationToken, Task<bool>>? verifyCompletedSequence = null)
{
    public long Version { get; } = version;
    public bool IsCurrent { get { try { return current(); } catch (ApiFault) { return false; } } }
    public Task<NativePushState> ReadAsync(string id, CancellationToken ct) => read(id, ct);
    public Task<bool> CompletedSequenceAsync(string id, string runningTurn, string finalTurn, CancellationToken ct) =>
        verifyCompletedSequence?.Invoke(id, runningTurn, finalTurn, ct) ?? Task.FromResult(false);
}

/// <summary>Shared app-server reads also see current CLI/project sessions without a Desktop IPC owner.</summary>
public sealed class NativePushReader(NativeSourceContext context, INativeReadOwner? desktop = null)
{
    public NativePushReadScope Capture(string epoch)
    {
        var scope = context.Capture(epoch);
        return new(scope.Version, () => { context.Check(scope); return true; }, async (id, ct) =>
        {
            if (!Identifier(id)) throw ApiFault.InvalidRequest();
            var turns = await context.ReadBackgroundAsync(scope, "thread/turns/list", new { threadId = id, limit = 1, sortDirection = "desc", itemsView = "summary" }, ct).ConfigureAwait(false);
            // Read runtime after the turn summary. A following verification reads
            // both again; neither history nor a catalog hint proves current idle.
            var metadata = await context.ReadBackgroundAsync(scope, "thread/read", new { threadId = id, includeTurns = false }, ct).ConfigureAwait(false);
            context.Check(scope);
            var state = Parse(id, turns, metadata);
            if (desktop is null || state.Runtime != "unloaded" || state.TurnId is null) return state;
            var phase = await desktop.ExternalPhaseAsync(id, scope, Field(metadata, "thread"), state.TurnId, ct).ConfigureAwait(false);
            return phase switch
            {
                "running" or "waiting" => state with { Runtime = phase == "running" ? "active" : "waiting", TurnStatus = "inProgress", ExternalDesktop = true },
                "idle" when state.TurnStatus == "completed" => state with { Runtime = "idle", ExternalDesktop = true },
                _ => state
            };
        }, async (id, runningTurn, finalTurn, ct) =>
        {
            const int limit = 8;
            var result = await context.ReadBackgroundAsync(scope, "thread/turns/list", new { threadId = id, limit, sortDirection = "desc", itemsView = "summary" }, ct).ConfigureAwait(false);
            context.Check(scope);
            return CompletedSequence(result, runningTurn, finalTurn, limit);
        });
    }
    internal static bool CompletedSequence(JsonElement result, string runningTurn, string finalTurn, int limit)
    {
        var rows = Field(result, "data");
        if (runningTurn == finalTurn || Bytes(result) > 4 * 1024 * 1024 || rows.ValueKind != JsonValueKind.Array
            || rows.GetArrayLength() < 2 || rows.GetArrayLength() > limit || Text(Field(rows[0], "id")) != finalTurn) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows.EnumerateArray())
        {
            var id = Text(Field(row, "id"));
            if (id is null || !Identifier(id) || !seen.Add(id) || Text(Field(row, "status")) != "completed") return false;
            if (id == runningTurn) return true;
        }
        return false;
    }
    public static NativePushState Parse(string id, JsonElement turns, JsonElement metadata)
    {
        var thread = Field(metadata, "thread"); var data = Field(turns, "data");
        if (Text(Field(thread, "id")) != id || Bytes(metadata) > 1024 * 1024 || Bytes(turns) > 4 * 1024 * 1024 || data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > 1)
            throw new InvalidDataException("Native push status is incomplete or oversized.");
        string? turnId = null, status = null;
        if (data.GetArrayLength() == 1)
        {
            var turn = data[0]; turnId = Text(Field(turn, "id")); status = Text(Field(turn, "status"));
            if (turnId is null || !Identifier(turnId) || status is not ("inProgress" or "completed" or "interrupted" or "failed"))
                throw new InvalidDataException("Native push turn status is unavailable.");
        }
        var phase = SessionThreadObservations.Phase(thread);
        // Unloaded is process-local. Desktop-owned completion needs its current
        // Desktop observation and a fresh independent completion proof.
        if (Text(Field(Field(thread, "status"), "type")) == "notLoaded") phase = "unloaded";
        return new(turnId, status, phase == "running" ? "active" : phase);
    }
}
