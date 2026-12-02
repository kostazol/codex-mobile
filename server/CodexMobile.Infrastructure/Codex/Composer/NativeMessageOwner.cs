using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Infrastructure.Codex.Observation;
using CodexMobile.Infrastructure.Codex.Queues;

namespace CodexMobile.Infrastructure.Codex.Composer;

public interface INativeMessageOwner : INativeReadOwner
{
    Task UpdateModelAsync(DesktopOwnerObservation owner, string model, string? effort, string expectedModel, string? expectedEffort, Action verify, CancellationToken ct);
    Task UpdateComposerAsync(DesktopOwnerObservation owner, JsonObject settings, string expectedModel, string? expectedEffort, Action verify, CancellationToken ct);
    Task StartMessageAsync(DesktopOwnerObservation owner, JsonObject parameters, Action verify, CancellationToken ct);
}

public sealed class NativeMessageOwner(NativeDesktopReadOwner reads, DesktopOwnerCommands commands) : INativeQueueOwner, INativeStopOwner
{
    public Task<DesktopOwnerObservation?> OwnerAsync(string id, NativeReadScope scope, JsonElement? metadata, CancellationToken ct) => reads.OwnerAsync(id, scope, metadata, ct);
    public Task<DesktopPendingObservation> PendingAsync(string id, CancellationToken ct) => reads.PendingAsync(id, ct);
    public Task<string?> ExternalPhaseAsync(string id, NativeReadScope scope, JsonElement thread, string? turnId, CancellationToken ct) =>
        reads.ExternalPhaseAsync(id, scope, thread, turnId, ct);
    public Task<string?> ExternalReleasedTurnAsync(string id, NativeReadScope scope, JsonElement thread, CancellationToken ct) =>
        reads.ExternalReleasedTurnAsync(id, scope, thread, ct);
    public Task<string?> ExternalHandoffTurnAsync(string id, NativeReadScope scope, JsonElement thread, CancellationToken ct) =>
        reads.ExternalHandoffTurnAsync(id, scope, thread, ct);
    public Task UpdateModelAsync(DesktopOwnerObservation owner, string model, string? effort, string expectedModel, string? expectedEffort, Action verify, CancellationToken ct) =>
        commands.UpdateComposerSettingsAsync(owner, new() { ["model"] = model, ["effort"] = effort }, expectedModel, expectedEffort, ct, verify);
    public Task UpdateComposerAsync(DesktopOwnerObservation owner, JsonObject settings, string expectedModel, string? expectedEffort, Action verify, CancellationToken ct) =>
        commands.UpdateComposerSettingsAsync(owner, settings, expectedModel, expectedEffort, ct, verify);
    public Task StartMessageAsync(DesktopOwnerObservation owner, JsonObject parameters, Action verify, CancellationToken ct)
    {
        bool Guard() { verify(); return true; }
        return commands.StartTurnAsync(owner, parameters, ct, Guard);
    }
    public Task<JsonNode?> ClaimAsync(DesktopOwnerObservation owner, string itemId, Action verify, CancellationToken ct) => commands.ClaimQueuedAsync(owner, itemId, ct, verify);
    public Task SetQueueAsync(DesktopOwnerObservation owner, JsonArray messages, Action verify, CancellationToken ct) => commands.SetQueuedAsync(owner, messages, [], ct, verify);
    public Task SteerClaimedAsync(DesktopOwnerObservation owner, JsonObject removed, Action verify, CancellationToken ct) => commands.SteerClaimedAsync(owner, removed, ct, verify);
    public Task InterruptAsync(DesktopOwnerObservation owner, JsonObject parameters, Action verify, CancellationToken ct) => commands.InterruptTurnAsync(owner, parameters, ct, verify);
}
