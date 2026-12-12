using System.Security.Claims;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Catalog;
using CodexMobile.Core.Commands;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class ScheduledTaskEndpoints
{
    private static string Epoch(HttpContext http) => (string)http.Items[SourceFence.EpochKey]!;

    public static void MapScheduledTasks(this WebApplication app)
    {
        app.MapGet("/v1/automations", async (HttpContext http, ScheduledTaskCommands tasks, CancellationToken ct) =>
            TypedResults.Ok(await tasks.Scheduler.ListAsync(Epoch(http), ct)))
            .AddEndpointFilter(NoQuery).WithSourceFence();

        app.MapGet("/v1/automations/{id}", async (string id, HttpContext http, ScheduledTaskCommands tasks, CancellationToken ct) =>
            TypedResults.Ok(await tasks.Scheduler.DetailAsync(Epoch(http), id, http.Request.Query["cursor"].FirstOrDefault(), ct)))
            .AddEndpointFilter(async (context, next) =>
            {
                var query = context.HttpContext.Request.Query;
                if (!ScheduledTaskCommands.Identifier(context.GetArgument<string>(0)) ||
                    query.Any(pair => pair.Key != "cursor" || pair.Value.Count != 1 || pair.Value[0]?.Length is not (> 0 and <= 256)))
                    throw ApiFault.InvalidRequest();
                return await next(context);
            }).WithSourceFence();

        app.MapPost("/v1/automations", async (HttpContext http, ScheduledTaskCommands tasks, CommandAdmission admission, CancellationToken ct) =>
        {
            var authority = admission.Capture(Epoch(http), http.User.FindFirstValue(ClaimTypes.NameIdentifier)!,
                http.Request.Headers.Authorization.ToString()[7..]);
            return TypedResults.Ok(await tasks.ChangeAsync((ScheduledTaskRequest)http.Items[typeof(ScheduledTaskRequest)]!, authority, ct));
        }).AddEndpointFilter(NoQuery).AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var raw = await RequestFields.LimitedJsonAsync(http.Request, 96 * 1024, http.RequestAborted);
            http.Items[typeof(ScheduledTaskRequest)] = raw.Deserialize<ScheduledTaskRequest>(ApiJson.Requests) ?? throw ApiFault.InvalidRequest();
            return await next(context);
        }).WithSourceFence();
    }

    private static ValueTask<object?> NoQuery(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        context.HttpContext.Request.Query.Count == 0 ? next(context) : throw ApiFault.InvalidRequest();
}
