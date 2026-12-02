using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.History;
using CodexMobile.Core.Storage;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class DiagnosticsEndpoints
{
    public static void MapDiagnostics(this WebApplication app)
    {
        var api = app.MapGroup("/v1").WithSourceFence();
        api.MapGet("/diagnostics", async (ICodexSource source, SourceBoundary boundary, HttpMetrics mobile, LazyHistoryIndex history, StorageStatus storage, CancellationToken ct) =>
        {
            if (source is not ISourceDiagnostics diagnostics) throw new ApiFault(503, "migration_incomplete", "Source diagnostics are unavailable for this backend.", true);
            return new DiagnosticsPage(1, mobile.Snapshot, diagnostics.Metrics, history.Metrics,
                new(history.CacheEntries, history.CacheBytes), boundary.Identity.Capabilities, await storage.ReadAsync(ct).ConfigureAwait(false));
        });
    }
}
