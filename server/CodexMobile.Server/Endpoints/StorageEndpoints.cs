using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Storage;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class StorageEndpoints
{
    public static void MapStorage(this WebApplication app)
    {
        // The status route deliberately bypasses source synchronization. Only
        // the existing loopback+PC-admin authentication authorizes it.
        app.MapGet("/internal/storage", async (StorageStatus storage, CancellationToken ct) => TypedResults.Ok(new { apiVersion = 1, storage = await storage.ReadAsync(ct) }));
        app.MapPost("/internal/storage/maintain", async (StorageMaintenance storage, CancellationToken ct) => TypedResults.Ok(await storage.RunAsync(ct)))
            .AddEndpointFilter(async (context, next) =>
            {
                var http = context.HttpContext; var input = await RequestFields.LimitedJsonAsync(http.Request, 8192, http.RequestAborted, allowDuplicateMembers: true);
                // Fastify's empty closed schema removes unknown properties.
                if (input.ValueKind != JsonValueKind.Object) throw ApiFault.InvalidRequest();
                return await next(context);
            }).AddEndpointFilter(async (context, next) =>
            {
                // Local maintenance authorizes its source before the pass. A
                // changed source during proof means Unknown, not a failed HTTP
                // response after an otherwise successful conservative cleanup.
                var services = context.HttpContext.RequestServices; services.GetRequiredService<CommandRuntime>().RequireOpen();
                _ = await services.GetRequiredService<SourceBoundary>().EnsureAsync(context.HttpContext.RequestAborted);
                return await next(context);
            });
    }
}
