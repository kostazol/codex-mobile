using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Core.Push;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class DiagnosticChatEndpoints
{
    public static void MapDiagnosticChats(this WebApplication app)
    {
        // Existing /internal authentication requires the real loopback socket
        // and PC administrator token. No mobile source/ownership action is taken.
        app.MapPost("/internal/diagnostic-chats", async (HttpContext http, DiagnosticChats chats, CancellationToken ct) =>
        {
            var body = await RequestFields.LimitedJsonAsync(http.Request, 2048, ct);
            if (body.ValueKind != JsonValueKind.Object || body.EnumerateObject().Count() != 3
                || !body.TryGetProperty("threadId", out var thread) || thread.ValueKind != JsonValueKind.String
                || !body.TryGetProperty("runId", out var run) || run.ValueKind != JsonValueKind.String
                || !body.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.String) throw ApiFault.InvalidRequest();
            var registered = await chats.RegisterAsync(thread.GetString()!, run.GetString()!, title.GetString()!, ct);
            return TypedResults.Ok(new { registered.ThreadId, registered.RunId, registered.Title, pushSuppressed = true });
        });
    }
}
