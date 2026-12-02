using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Observation;

namespace CodexMobile.Infrastructure.Codex;

public interface INativeOwnerAccess
{
    Task<DesktopOwnerObservation> OwnerAsync(string id, NativeReadScope scope, JsonElement metadata, CancellationToken ct);
    Task<DesktopPendingObservation> FreshPendingAsync(string id, CancellationToken ct);
}
public interface INativeCommandOwner : INativeOwnerAccess
{
    Task StartAsync(DesktopOwnerObservation owner, JsonObject parameters, Func<bool> guard, CancellationToken ct);
}
public interface INativeConsentOwner : INativeOwnerAccess
{
    Task ReplyAsync(DesktopOwnerObservation owner, DesktopPendingObservation pending, JsonNode requestId, JsonObject response, Action verify, CancellationToken ct);
}
public sealed class NativeDesktopCommandOwner(NativeDesktopReadOwner reads, DesktopSubscriptions subscriptions, DesktopOwnerCommands commands) : INativeCommandOwner, INativeConsentOwner
{
    public async Task<DesktopOwnerObservation> OwnerAsync(string id, NativeReadScope scope, JsonElement metadata, CancellationToken ct)
    {
        var owner = await reads.OwnerAsync(id, scope, metadata, ct).ConfigureAwait(false);
        if (owner is not null) return owner;
        if (await reads.ExternalPhaseAsync(id, scope, metadata, null, ct).ConfigureAwait(false) is not null)
            throw DesktopCompatibilityFault.ExternalOwner(422);
        throw new ApiFault(409, "desktop_owner_unavailable", "No active session connection was found.");
    }
    public Task<DesktopPendingObservation> FreshPendingAsync(string id, CancellationToken ct) => subscriptions.PendingInputsAsync(id, true, ct);
    public Task StartAsync(DesktopOwnerObservation owner, JsonObject parameters, Func<bool> guard, CancellationToken ct) => commands.StartTurnAsync(owner, parameters, ct, guard, retryBeforeDispatch: true);
    public Task ReplyAsync(DesktopOwnerObservation owner, DesktopPendingObservation pending, JsonNode requestId, JsonObject response, Action verify, CancellationToken ct) => commands.ReplyMcpElicitationAsync(owner, pending, requestId, response, ct, verify);
}
