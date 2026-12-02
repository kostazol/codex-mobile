using System.Text.Json;

namespace CodexMobile.Core.Push;

public enum PushDiagnosticStage { Observation, Admission, Relay }
public enum PushDiagnosticReason
{
    CandidateObserved, CandidateRefreshed, Expired, SourceChanged, AuthorityChanged,
    QueuePending, QueueIncomplete, ProofRefused, AdmissionFailure, Capacity, Admitted,
    Accepted, Uncertain, Retry, TargetsUnavailable, ObservationFailure, IdentityFailure,
    SubscriptionFailure, CatalogFailure, RefreshFailure, QuestionReadFailure, ReceiptStorageUnavailable
}

public sealed record PushDiagnosticEvent(long At, string? EventHash, string Stage, string Reason);
public sealed record PushDiagnosticSnapshot(long ObservedAt, int Capacity, IReadOnlyDictionary<string, long> Counters, PushDiagnosticEvent[] Events);

/// <summary>Process-local bounded stage evidence. Never retains source IDs, payloads, titles or exceptions.</summary>
public sealed class PushDiagnostics(TimeProvider clock)
{
    public const int Capacity = 128;
    private readonly object gate = new();
    private readonly Queue<PushDiagnosticEvent> events = new();
    private readonly Dictionary<string, long> counters = new(StringComparer.Ordinal);

    public void Record(PushDiagnosticStage stage, PushDiagnosticReason reason, string? eventId = null)
    {
        if (!Enum.IsDefined(stage) || !Enum.IsDefined(reason)) return;
        var stageName = JsonNamingPolicy.CamelCase.ConvertName(stage.ToString());
        var reasonName = JsonNamingPolicy.CamelCase.ConvertName(reason.ToString());
        var key = stageName + "." + reasonName;
        var row = new PushDiagnosticEvent(clock.GetUtcNow().ToUnixTimeMilliseconds(),
            eventId is null ? null : PushProtocol.Digest(eventId), stageName, reasonName);
        lock (gate)
        {
            var count = counters.GetValueOrDefault(key);
            counters[key] = count == long.MaxValue ? count : count + 1;
            if (events.Count == Capacity) events.Dequeue();
            events.Enqueue(row);
        }
    }

    public PushDiagnosticSnapshot Snapshot()
    {
        lock (gate) return new(clock.GetUtcNow().ToUnixTimeMilliseconds(), Capacity,
            new Dictionary<string, long>(counters, StringComparer.Ordinal), events.ToArray());
    }
}
