using System.Text.Json.Nodes;
using CodexMobile.Infrastructure.Codex.Composer;

namespace CodexMobile.Infrastructure.Codex.Queues;

public interface INativeQueueOwner : INativeMessageOwner
{
    Task<JsonNode?> ClaimAsync(DesktopOwnerObservation owner, string itemId, Action verify, CancellationToken ct);
    Task SetQueueAsync(DesktopOwnerObservation owner, JsonArray messages, Action verify, CancellationToken ct);
    Task SteerClaimedAsync(DesktopOwnerObservation owner, JsonObject removed, Action verify, CancellationToken ct);
}
public interface IDesktopPendingQueue
{
    Task<System.Text.Json.JsonElement> ReadAsync(string id, CancellationToken ct);
}
