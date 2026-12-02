using System.Text.Json;
using System.Text.Json.Nodes;

namespace CodexMobile.Core.Queues;

public sealed partial class QueueClaims
{
    private sealed class Inspection { public long Until = long.MaxValue; public required Task Work; }
    private readonly Dictionary<string, Inspection> inspections = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> inspectionTurns = new(StringComparer.Ordinal);
    private long inspectionTurn;
    private static bool Truthy(JsonNode? value) => value is not null && (Text(value) is { } text ? text.Length != 0 : value.GetValueKind() != JsonValueKind.False && (value.GetValueKind() != JsonValueKind.Number || Number(value) != 0));
    public Task ReconcileAsync(string scope, string threadId, Func<JsonElement[], Task<QueueEvidence>> inspect, Func<Task> authorize,
        string? sourceEpoch = null, bool allowLegacy = false, CancellationToken ct = default) => Own(async () =>
    {
        await Initialize().ConfigureAwait(false);
        KeyValuePair<string, JsonNode?>[] selected;
        lock (gate)
        {
            var snapshot = SnapshotRows(); var keys = snapshot.Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var key in inspectionTurns.Keys.Where(key => !keys.Contains(key)).ToArray()) inspectionTurns.Remove(key);
            selected = snapshot.Where(pair =>
            {
                var row = (JsonObject)pair.Value!; if (active.Contains(pair.Key)) return false;
                return Text(row["scope"]) == scope && Text(row["threadId"]) == threadId && Stage(pair.Key, row) is "uncertain" or "recoverable" &&
                    (Source(row, sourceEpoch) || allowLegacy && !Truthy(row["sourceEpoch"])) && (Truthy(row["verificationPending"]) || Now - Number(row["lastAttemptAt"] ?? row["createdAt"]) >= 60000);
            }).OrderBy(pair => inspectionTurns.GetValueOrDefault(pair.Key)).Take(2).ToArray();
            // Advance scheduling even for unknown evidence, unchanged recoverable
            // rows and cache hits. None may keep consuming every inspection slot.
            foreach (var pair in selected) inspectionTurns[pair.Key] = ++inspectionTurn;
        }
        foreach (var (key, node) in selected)
        {
            Task checking;
            lock (gate)
            {
                if (inspections.TryGetValue(key, out var existing) && existing.Until > Now) checking = existing.Work;
                else
                {
                    var snapshot = (JsonObject)node!; var fingerprint = Revision(snapshot); var entry = new Inspection { Work = Task.CompletedTask };
                    checking = entry.Work = Task.Run(async () =>
                    {
                        try
                        {
                            await authorize().ConfigureAwait(false); var items = new List<JsonElement> { Element(snapshot["native"]) }; if (snapshot["replacement"] is not null) items.Add(Element(snapshot["replacement"]));
                            var outcome = await inspect(items.ToArray()).ConfigureAwait(false); await authorize().ConfigureAwait(false);
                            if (outcome == QueueEvidence.Unknown) return;
                            await Serial(async () =>
                            {
                                if (rows[key] is not JsonObject row) return false;
                                lock (gate) if (active.Contains(key)) return false;
                                if (Stage(key, row) is not ("uncertain" or "recoverable") || Revision(row) != fingerprint) return false;
                                if (outcome == QueueEvidence.Absent && Text(row["stage"]) == "recoverable" && Source(row, sourceEpoch)) return false;
                                await authorize().ConfigureAwait(false); Optional(row, "sourceEpoch", sourceEpoch);
                                if (outcome == QueueEvidence.Absent) { row["stage"] = "recoverable"; row.Remove("verificationPending"); Receipt(row, "recoverable"); }
                                else { Receipt(row, outcome == QueueEvidence.Queued ? "queued" : "delivered"); rows.Remove(key); }
                                await Save().ConfigureAwait(false); return true;
                            }).ConfigureAwait(false);
                        }
                        catch { /* A failed read/commit cannot erase or replay the private original. */ }
                        finally { lock (gate) if (inspections.TryGetValue(key, out var current) && ReferenceEquals(current, entry)) current.Until = Now + 5000; }
                    });
                    inspections[key] = entry;
                    if (inspections.Count > 128)
                    {
                        var oldest = inspections.FirstOrDefault(pair => pair.Value.Until != long.MaxValue); if (oldest.Key is not null) inspections.Remove(oldest.Key);
                    }
                }
            }
            await checking.ConfigureAwait(false);
        }
        return true;
    }, ct);
}
