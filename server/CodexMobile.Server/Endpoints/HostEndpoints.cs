using CodexMobile.Contracts;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Server.Hosting;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class HostEndpoints
{
    public static void MapHost(this WebApplication app)
    {
        app.MapGet("/healthz", () => new { ok = true, apiVersion = 1 }).AllowAnonymous();
        var local = app.MapGroup("/internal");
        local.MapPost("/pair", (DeviceAuthorization auth, CancellationToken ct) => auth.EnrollmentAsync(ct)).WithSourceFence();
        local.MapGet("/devices", (DeviceAuthorization auth) => new { devices = auth.Devices() });
        local.MapPost("/revoke", async (HttpRequest request, DeviceAuthorization auth, CancellationToken ct) =>
        {
            var input = await RequestFields.BodyAsync<RevokeRequest>(request, ct);
            RequestFields.Uuid(input.DeviceId);
            request.HttpContext.RequestServices.GetService<CodexMobile.Core.Dictation.DictationCache>()?.Clear(auth.Identity.AccountEpoch + ":" + input.DeviceId);
            await auth.RevokeAsync(input.DeviceId, ct);
            return new { revoked = true };
        });
        local.MapGet("/readiness", async (ReadinessProbe probe, CancellationToken ct) =>
        {
            var report = await probe.ReadAsync(ct);
            return Results.Json(report, ApiJson.Wire, statusCode: report.Ready ? 200 : 503);
        });
        local.MapPost("/shutdown", async (HttpContext http, IHostApplicationLifetime lifetime) =>
        {
            await RequestFields.EmptyBodyAsync(http.Request, http.RequestAborted);
            http.Response.OnCompleted(() => { lifetime.StopApplication(); return Task.CompletedTask; });
            return Results.Accepted(value: new { stopping = true });
        });
    }
}
