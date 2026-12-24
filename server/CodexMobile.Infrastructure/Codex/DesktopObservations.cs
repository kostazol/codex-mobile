using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CodexMobile.Contracts;

namespace CodexMobile.Infrastructure.Codex;

// Native observations are private infrastructure, not mobile response contracts.
// Snapshot identity is independent from the mutable clones returned to callers.
public sealed class DesktopOwnerObservation(string threadId, string owner, JsonObject settings, string mode, string? activeTurnId, long generation, Func<bool> isCurrent,
    int streamVersion = 11, Func<bool>? isQueueProtocolCurrent = null)
{
    [JsonIgnore] public string ThreadId { get; } = threadId;
    [JsonIgnore] public string Owner { get; } = owner;
    [JsonIgnore] public JsonObject Settings { get; } = settings;
    [JsonIgnore] public string Mode { get; } = mode;
    [JsonIgnore] public string? ActiveTurnId { get; } = activeTurnId;
    [JsonIgnore] public long Generation { get; } = generation;
    [JsonIgnore] public bool IsCurrent => isCurrent();
    // Existing synthetic/legacy callers describe version 11. Production always
    // passes the actual admitted stream, including 0 when none was confirmed.
    [JsonIgnore] public int StreamVersion { get; } = streamVersion;
    [JsonIgnore] public bool IsQueueProtocolCurrent => isQueueProtocolCurrent?.Invoke() ?? IsCurrent;
    public override string ToString() => nameof(DesktopOwnerObservation);
}
public sealed class DesktopPendingObservation(string owner, double? revision, JsonArray requests, string phase, bool turnActive, Func<bool> isCurrent)
{
    [JsonIgnore] public string Owner { get; } = owner;
    [JsonIgnore] public double? Revision { get; } = revision;
    [JsonIgnore] public JsonArray Requests { get; } = requests;
    [JsonIgnore] public string Phase { get; } = phase;
    [JsonIgnore] public bool TurnActive { get; } = turnActive;
    [JsonIgnore] public bool IsCurrent => isCurrent();
    public override string ToString() => nameof(DesktopPendingObservation);
}
public sealed class DesktopStatusChange(ThreadSummary thread, JsonObject? previous, JsonObject? current, Func<bool> isCurrentIdle, Func<bool>? isCurrentPushState = null, Func<bool>? isCurrentPushSource = null,
    Func<bool>? isCurrentSnapshot = null)
{
    [JsonIgnore] public ThreadSummary Thread { get; } = thread;
    [JsonIgnore] public JsonObject? Previous { get; } = previous;
    [JsonIgnore] public JsonObject? Current { get; } = current;
    [JsonIgnore] public bool IsCurrentIdle => isCurrentIdle();
    [JsonIgnore] public bool IsCurrentPushState => (isCurrentPushState ?? isCurrentIdle)();
    [JsonIgnore] public bool IsCurrentPushSource => (isCurrentPushSource ?? isCurrentIdle)();
    [JsonIgnore] public bool IsCurrentSnapshot => (isCurrentSnapshot ?? isCurrentPushState ?? isCurrentIdle)();
    public override string ToString() => nameof(DesktopStatusChange);
}
