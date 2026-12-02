namespace CodexMobile.Core.Codex;

public sealed record DesktopHookSignal(string Event, string ProjectRoot, string Cwd, string ThreadId,
    string TurnId, string? EventId, string? Model, int? Attempt);

public sealed record DesktopHookTurn(string Cwd, string Phase, SourceSnapshot Source);

public interface IDesktopHookAuthority
{
    Task<DesktopHookTurn?> ReadHookTurnAsync(string threadId, string turnId, string epoch, CancellationToken ct);
}

public sealed record DesktopHookModelAttempt(string Model, int Attempt, long ObservedAt);

public sealed record DesktopHookReport(DesktopHookModelAttempt? ModelAttempt, long? PermissionHookObservedAt,
    long? QuestionToolEnteredAt, long? QuestionToolReturnedAt);

/// <summary>Short-lived diagnostics for one verified local Desktop turn.</summary>
public sealed class DesktopHookObservations(TimeProvider clock)
{
    private const int Capacity = 256;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private readonly Lock gate = new();
    private readonly LinkedList<Observation> observations = new();

    public void Record(SourceSnapshot source, DesktopHookSignal signal)
    {
        lock (gate)
        {
            source.RequireCurrent();
            var now = clock.GetTimestamp();
            Prune(now);
            var observation = new Observation(source.Epoch, source.Version, signal.ThreadId, signal.TurnId,
                signal.Event, signal.EventId, signal.Model, signal.Attempt, now, clock.GetUtcNow().ToUnixTimeMilliseconds());
            if (observations.Any(value => value.Matches(source, signal.ThreadId, signal.TurnId)
                && value.Event == signal.Event && value.EventId == signal.EventId && value.Attempt == signal.Attempt))
                return;
            if (observations.Count == Capacity) observations.RemoveFirst();
            observations.AddLast(observation);
        }
    }

    public DesktopHookReport Read(SourceSnapshot source, string threadId, string turnId)
    {
        lock (gate)
        {
            source.RequireCurrent();
            Prune(clock.GetTimestamp());
            var events = observations.Where(value => value.Matches(source, threadId, turnId)).ToArray();
            var model = events.LastOrDefault(value => value.Event == "PreModelRequest");
            var entered = events.LastOrDefault(value => value.Event == "PreToolUse");
            var returned = entered is null ? null : events.LastOrDefault(value => value.Event == "PostToolUse" && value.EventId == entered.EventId);
            return new(model is { Model: { } name, Attempt: { } attempt } ? new(name, attempt, model.ObservedAt) : null,
                events.LastOrDefault(value => value.Event == "PermissionRequest")?.ObservedAt,
                entered?.ObservedAt, returned?.ObservedAt);
        }
    }

    private void Prune(long now)
    {
        while (observations.First is { } first && clock.GetElapsedTime(first.Value.Received, now) >= Lifetime)
            observations.RemoveFirst();
    }

    private sealed record Observation(string Epoch, long Version, string ThreadId, string TurnId,
        string Event, string? EventId, string? Model, int? Attempt, long Received, long ObservedAt)
    {
        public bool Matches(SourceSnapshot source, string threadId, string turnId) =>
            source.Epoch == Epoch && source.Version == Version && threadId == ThreadId && turnId == TurnId;
    }
}
