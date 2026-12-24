using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CodexMobile.Contracts;
using CodexMobile.Core.Codex;

namespace CodexMobile.Core.Push;

public interface IPushOutbox
{
    bool HasTargets();
    Task EnqueueAsync(PushEvent value, string? onlyDevice = null, Func<Task<bool>>? admit = null, CancellationToken ct = default);
    Task<PushEvent[]> QuestionNoticesAsync(string sourceEpoch) => Task.FromResult(Array.Empty<PushEvent>());
    Task RetireAsync(string threadId, string sourceEpoch, long observedAt, Func<PushEvent, bool> retired, Func<Task<bool>> admit) => Task.CompletedTask;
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
    string? confirmedCompletionTurnId = null, Func<bool>? snapshotCurrent = null)
{
    [JsonIgnore] public ThreadSummary Thread { get; } = thread;
    [JsonIgnore] public JsonObject? Previous { get; } = previous;
    [JsonIgnore] public JsonObject? Current { get; } = current;
    [JsonIgnore] public string? ConfirmedCompletionTurnId { get; } = confirmedCompletionTurnId;
    [JsonIgnore] public bool IsCurrentSource => sourceCurrent();
    [JsonIgnore] public bool IsCurrentIdle => idleCurrent();
    [JsonIgnore] public bool IsCurrentSnapshot => (snapshotCurrent ?? sourceCurrent)();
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
    internal static string? LatestTurnId(JsonObject? state) => Text(Field((state?["turns"] as JsonArray)?.LastOrDefault(), "turnId"));
    // The ordered active/latest turn list is authoritative. History entities
    // by key are unordered and cannot establish that a different turn is newer.
    internal static bool Retired(PushEvent notice, JsonObject? previous, JsonObject? current)
    {
        if (current is null || Text(current["resumeState"]) != "resumed") return false;
        // A generic Desktop request can be cleared by a transition to no
        // requests; a native summary has a synthetic empty request array and
        // cannot itself establish the disappearance of a particular question.
        if (notice.Kind == "input" && notice.QuestionId is null && previous?["turnHistory"] is JsonObject && current["turnHistory"] is JsonObject &&
            previous["requests"] is JsonArray { Count: > 0 } && current["requests"] is JsonArray { Count: 0 }) return true;
        if (current["turns"] is not JsonArray { Count: > 0 } turns) return false;
        var latest = turns.LastOrDefault(); var latestId = Text(Field(latest, "turnId")); var status = Text(Field(latest, "status"));
        if (latestId is null || status is not ("inProgress" or "completed" or "interrupted" or "failed")) return false;
        if (notice.TurnId is { } turn && turn != latestId) return true;
        return notice.Kind == "input" && notice.TurnId == latestId && status is ("completed" or "interrupted" or "failed");
    }

    internal static bool Retired(PushEvent notice, QuestionPage page)
    {
        if (notice.Kind != "input" || notice.ThreadId != page.ThreadId || page.SchemaVersion != 1 || page.Truncated) return false;
        if (notice.QuestionId is not { } question) return false;
        if (page.Questions.Any(row => row.Id == question && row.TurnId == notice.TurnId))
            return page.Questions.All(row => row.Id != question || row.TurnId != notice.TurnId || row.Answer is not null);
        // A pending native observation or unavailable page can omit the very
        // request whose notification we need to preserve.
        return page.PendingNativeTurnId is null && !page.PendingNativeApproval &&
            (page.CanAnswer || page.UnavailableReason is null || page.FromSeparateDesktopHistory && !page.CanAnswer && page.Questions.Length != 0);
    }
    public static PushEvent? Transition(string id, bool queued, JsonObject? previous, JsonObject? current, string? confirmedCompletionTurnId = null)
    {
        if (previous is null || current is null || Text(current["resumeState"]) != "resumed") return null;
        var requests = (current["requests"] as JsonArray)?.Count ?? 0;
        if (requests > ((previous["requests"] as JsonArray)?.Count ?? 0)) return new("input", id, Guid.NewGuid().ToString(), TurnId: LatestTurnId(current));
        var old = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var turn in Turns(previous)) if (Text(Field(turn, "turnId")) is { } key) old[key] = Text(Field(turn, "status"));
        var turns = Turns(current).ToArray();
        var completed = turns.FirstOrDefault(turn => Text(Field(turn, "turnId")) is { Length: > 0 } key && Text(Field(turn, "status")) == "completed"
            && (old.GetValueOrDefault(key) == "inProgress" || key == confirmedCompletionTurnId && Text(Field(current["threadRuntimeStatus"], "type")) == "idle"));
        return !queued && requests == 0 && completed is not null && !turns.Any(turn => Text(Field(turn, "status")) == "inProgress")
            ? new("completed", id, PushProtocol.Digest($"completed:{id}:{Text(Field(completed, "turnId"))}"), TurnId: Text(Field(completed, "turnId"))) : null;
    }
}
