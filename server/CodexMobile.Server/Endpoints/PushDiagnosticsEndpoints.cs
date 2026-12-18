using CodexMobile.Core.Push;

namespace CodexMobile.Server.Endpoints;

public static class PushDiagnosticsEndpoints
{
    public static void MapPushDiagnostics(this WebApplication app)
    {
        // Source synchronization is deliberately absent: this read must remain
        // available during a source outage. The internal route requires the
        // existing loopback socket and PC administrator authentication.
        app.MapGet("/internal/push", (PushDiagnostics diagnostics, PushBridge bridge) => TypedResults.Ok(
            new { apiVersion = 1, configured = bridge.Configured, push = diagnostics.Snapshot(), deviceReceipts = bridge.DeviceReceipts() }));
    }
}
