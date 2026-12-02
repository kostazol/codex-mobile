using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Queues;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class PcQueueEndpoints
{
    public static void MapPcQueue(this WebApplication app)
    {
        app.MapPost("/internal/queue/reconcile", async (HttpContext http, ChatQueues queue, CommandAdmission admission, CancellationToken ct) => Raw(await queue.ReconcilePcAsync(Text(Body(http), "threadId"), Authority(http, admission), ct)))
            .AddEndpointFilter(Normalize(false)).WithSourceFence();
        app.MapPost("/internal/queue/restore", async (HttpContext http, ChatQueues queue, CommandAdmission admission, CancellationToken ct) => Raw(await queue.RestorePcAsync(Text(Body(http), "threadId"), Body(http), Authority(http, admission), ct)))
            .AddEndpointFilter(Normalize(true)).WithSourceFence();
    }
    private static JsonElement Body(HttpContext http) => (JsonElement)http.Items["Bff.PcQueueBody"]!;
    private static string Text(JsonElement body, string field) => body.GetProperty(field).Deserialize<string>(ApiJson.Wire)!;
    private static CommandContext Authority(HttpContext http, CommandAdmission admission) => admission.CapturePairedDevice((string)http.Items[SourceFence.EpochKey]!, Text(Body(http), "deviceId"));
    private static IResult Raw(JsonElement page) => TypedResults.Content(LegacyJson.Stringify(page), "application/json", Encoding.UTF8);
    private static Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> Normalize(bool restore) => async (context, next) =>
    {
        var http = context.HttpContext; http.Items["Bff.PcQueueBody"] = PcQueueWire.Normalize(await RequestFields.LimitedJsonAsync(http.Request, 8192, http.RequestAborted), restore); return await next(context);
    };
}
