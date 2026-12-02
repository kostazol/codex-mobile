using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CodexMobile.Contracts;
using CodexMobile.Core.Codex;

namespace CodexMobile.Core.Push;

public interface IPushOutbox
{
    bool HasTargets();
    Task EnqueueAsync(PushEvent value, string? onlyDevice = null, Func<Task<bool>>? admit = null, CancellationToken ct = default);
    Task ClearSourceAsync();
    Task TickAsync(Func<Task<bool>>? sourceCurrent = null);
    Task TickAsync(string? deliveryEpoch, Func<Task<bool>> sourceCurrent) => TickAsync(sourceCurrent);
}

public sealed record PushQuestionRead(QuestionPage Page, SourceSnapshot Authority)
{
    // Returns the stable event identity only while this exact native request is pending.
    [JsonIgnore] public Func<PendingQuestion, string?>? CurrentNativeEventId { get; init; }
}

public interface IPushQuestionVerifier
{
    Task<PushQuestionRead> ReadFreshPushQuestionsAsync(string id, string epoch, CancellationToken ct);
}

/// <summary>Private projected state and authority, never a transcript/mobile DTO.</summary>
public sealed class PushObservation(ThreadSummary thread, JsonObject? previous, JsonObject? current, Func<bool> sourceCurrent, Func<bool> idleCurrent,
    string? confirmedCompletionTurnId = null)
{
    [JsonIgnore] public ThreadSummary Thread { get; } = thread;
    [JsonIgnore] public JsonObject? Previous { get; } = previous;
    [JsonIgnore] public JsonObject? Current { get; } = current;
    [JsonIgnore] public string? ConfirmedCompletionTurnId { get; } = confirmedCompletionTurnId;
    [JsonIgnore] public bool IsCurrentSource => sourceCurrent();
    [JsonIgnore] public bool IsCurrentIdle => idleCurrent();
    public override string ToString() => nameof(PushObservation);
}
/// <summary>Caller-owned subscriptions, independent of foreground/history cache interests.</summary>
public interface IPushSubscriptions : IAsyncDisposable
{
    event Action<PushObservation>? Changed;
    bool Available { get; }
    Task ConnectAsync(string epoch, CancellationToken ct);
    void Track(ThreadSummary thread, string epoch);
    void Refresh();
    ThreadSummary[] Observed();
}
public interface IPushSubscriptionSource
{
    IPushSubscriptions OpenPushSubscriptions();
}

public static class PushTransitions
{
    internal static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    internal static JsonNode? Field(JsonNode? node, string name) => node is JsonObject obj ? obj[name] : null;
    private static IEnumerable<JsonNode?> Turns(JsonObject state) => (state["turns"] as JsonArray ?? []).Concat((Field(Field(state["turnHistory"], "history"), "entitiesByKey") as JsonObject)?.Select(pair => pair.Value) ?? []);
    public static PushEvent? Transition(string id, bool queued, JsonObject? previous, JsonObject? current, string? confirmedCompletionTurnId = null)
    {
        if (previous is null || current is null || Text(current["resumeState"]) != "resumed") return null;
        var requests = (current["requests"] as JsonArray)?.Count ?? 0;
        if (requests > ((previous["requests"] as JsonArray)?.Count ?? 0)) return new("input", id, Guid.NewGuid().ToString());
        var old = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var turn in Turns(previous)) if (Text(Field(turn, "turnId")) is { } key) old[key] = Text(Field(turn, "status"));
        var turns = Turns(current).ToArray();
        var completed = turns.FirstOrDefault(turn => Text(Field(turn, "turnId")) is { Length: > 0 } key && Text(Field(turn, "status")) == "completed"
            && (old.GetValueOrDefault(key) == "inProgress" || key == confirmedCompletionTurnId && Text(Field(current["threadRuntimeStatus"], "type")) == "idle"));
        return !queued && requests == 0 && completed is not null && !turns.Any(turn => Text(Field(turn, "status")) == "inProgress")
            ? new("completed", id, PushProtocol.Digest($"completed:{id}:{Text(Field(completed, "turnId"))}")) : null;
    }
}
