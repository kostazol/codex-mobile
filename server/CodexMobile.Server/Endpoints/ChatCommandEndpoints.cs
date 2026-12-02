using System.Security.Claims;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Queues;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class ChatCommandEndpoints
{
    private const string Body = "Bff.ChatBody";
    public static void MapChatCommands(this WebApplication app)
    {
        app.MapPost("/v1/threads/{id}/messages", async (string id, HttpContext http, ChatMessages messages, CommandAdmission admission, CancellationToken ct) =>
        {
            var raw = (JsonElement)http.Items[Body]!; return TypedResults.Ok(await messages.SendAsync(id, raw.Deserialize<MessageRequest>(ApiJson.Wire)!, raw, Authority(http, admission), ct));
        }).AddEndpointFilter(Normalize("message", 131072)).WithSourceFence();
        app.MapPost("/v1/threads/{id}/messages/receipt", async (string id, HttpContext http, ChatMessages messages, CommandAdmission admission, CancellationToken ct) =>
        {
            var raw = (JsonElement)http.Items[Body]!;
            var operationId = raw.GetProperty("operationId").Deserialize<string>(ApiJson.Wire)!;
            var receipt = await messages.ReadReceiptAsync(id, operationId, raw, Authority(http, admission), ct);
            http.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new MessageReceipt(receipt));
        }).AddEndpointFilter(Normalize("message", 131072)).WithSourceFence();
        app.MapPost("/v1/threads/{id}/stop", async (string id, HttpContext http, ChatStop stop, CommandAdmission admission, CancellationToken ct) =>
            TypedResults.Ok(await stop.ExecuteAsync(id, ((JsonElement)http.Items[Body]!).GetProperty("operationId").Deserialize<string>(ApiJson.Wire)!, Authority(http, admission), ct)))
            .AddEndpointFilter(Normalize("stop", 8192)).WithSourceFence();
        app.MapGet("/v1/threads/{id}/queue", async (string id, HttpContext http, ChatQueues queue, CommandAdmission admission, CancellationToken ct) =>
        {
            var page = await queue.ReadAsync(id, Authority(http, admission), ct); var etag = "\"" + page.GetProperty("revision").GetString() + "\""; http.Response.Headers.ETag = etag;
            return http.Request.Headers.IfNoneMatch.ToString() == etag ? (IResult)TypedResults.StatusCode(304) : Raw(page);
        }).WithSourceFence();
        app.MapPost("/v1/threads/{id}/queue", async (string id, HttpContext http, ChatQueues queue, CommandAdmission admission, CancellationToken ct) =>
        {
            var body = (JsonElement)http.Items[Body]!;
            if (!body.TryGetProperty("itemId", out var item) || item.ValueKind != JsonValueKind.String) throw new ApiFault(400, "invalid_request", "This queue action requires a message identity.");
            return Raw(await queue.MutateAsync(id, body, Authority(http, admission), ct));
        }).AddEndpointFilter(Normalize("queue", 131072)).WithSourceFence();
    }
    private static IResult Raw(JsonElement value) => TypedResults.Content(LegacyJson.Stringify(value), "application/json", Encoding.UTF8);
    private static Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> Normalize(string kind, int limit) => async (context, next) =>
    {
        var http = context.HttpContext; http.Items[Body] = ChatWire.Normalize(await RequestFields.LimitedJsonAsync(http.Request, limit, http.RequestAborted), kind); return await next(context);
    };
    private static CommandContext Authority(HttpContext http, CommandAdmission admission) => admission.Capture((string)http.Items[SourceFence.EpochKey]!, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, http.Request.Headers.Authorization.ToString()[7..]);
}
