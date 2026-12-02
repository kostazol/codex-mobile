using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class DesktopHookEndpoints
{
    public static void MapDesktopHooks(this WebApplication app)
    {
        app.MapPost("/internal/codex-hooks", async (HttpContext http, ICodexSource source, DesktopHookObservations observations, CancellationToken ct) =>
        {
            if (http.Request.Query.Count != 0) throw ApiFault.InvalidRequest();
            var body = await RequestFields.LimitedJsonAsync(http.Request, 8192, ct);
            var signal = Parse(body);
            if (SameDirectory(signal.ProjectRoot, signal.Cwd) && source is IDesktopHookAuthority authority
                && await authority.ReadHookTurnAsync(signal.ThreadId, signal.TurnId, Epoch(http), ct) is { } turn
                && turn.Phase is "running" or "waiting" && SameDirectory(signal.ProjectRoot, turn.Cwd))
            {
                ct.ThrowIfCancellationRequested();
                observations.Record(turn.Source, signal);
            }
            return TypedResults.NoContent();
        }).WithSourceFence();

        app.MapGet("/internal/codex-hooks", async (HttpContext http, ICodexSource source, DesktopHookObservations observations, CancellationToken ct) =>
        {
            var query = http.Request.Query;
            var threadId = query["threadId"][0]!;
            var turnId = query["turnId"][0]!;
            var turn = source is IDesktopHookAuthority authority
                ? await authority.ReadHookTurnAsync(threadId, turnId, Epoch(http), ct) : null;
            return TypedResults.Ok(new { apiVersion = 1, observation = turn is null ? null : observations.Read(turn.Source, threadId, turnId) });
        }).AddEndpointFilter(async (context, next) =>
        {
            var query = context.HttpContext.Request.Query;
            if (query.Count != 2 || query["threadId"].Count != 1 || query["turnId"].Count != 1
                || !Identifier(query["threadId"][0]) || !Identifier(query["turnId"][0]))
                throw ApiFault.InvalidRequest();
            return await next(context);
        }).WithSourceFence();
    }

    private static string Epoch(HttpContext http) => (string)http.Items[SourceFence.EpochKey]!;

    private static DesktopHookSignal Parse(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || body.EnumerateObject().Count() != 8) throw ApiFault.InvalidRequest();
        var name = Field(body, "event");
        var project = Field(body, "projectRoot");
        var cwd = Field(body, "cwd");
        var threadId = Field(body, "threadId");
        var turnId = Field(body, "turnId");
        var eventId = Field(body, "eventId");
        var model = Field(body, "model");
        if (!body.TryGetProperty("attempt", out var value)) throw ApiFault.InvalidRequest();
        int? attempt = value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number > 0
            ? number : value.ValueKind == JsonValueKind.Null ? null : throw ApiFault.InvalidRequest();
        var validEvent = name switch
        {
            "PermissionRequest" => eventId is null && model is null && attempt is null,
            "PreToolUse" or "PostToolUse" => Identifier(eventId) && model is null && attempt is null,
            "PreModelRequest" => Identifier(eventId) && Identifier(model) && attempt.HasValue,
            _ => false
        };
        if (!validEvent || !ValidPath(project) || !ValidPath(cwd) || !Identifier(threadId) || !Identifier(turnId)) throw ApiFault.InvalidRequest();
        return new(name!, project!, cwd!, threadId!, turnId!, eventId, model, attempt);
    }

    private static string? Field(JsonElement body, string name) =>
        body.TryGetProperty(name, out var field) && field.ValueKind is JsonValueKind.String or JsonValueKind.Null
            ? field.GetString() : throw ApiFault.InvalidRequest();

    private static bool Identifier(string? value) => value is { Length: > 0 and <= 128 }
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or ':');

    private static bool ValidPath(string? value) => value is { Length: > 0 and <= 1024 }
        && Path.IsPathFullyQualified(value) && !value.Any(char.IsControl)
        && (!OperatingSystem.IsWindows() || value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':');

    private static bool SameDirectory(string first, string second)
    {
        if (!ValidPath(first) || !ValidPath(second)) return false;
        try
        {
            var left = PrivateDirectory.Normalize(first);
            var right = PrivateDirectory.Normalize(second);
            return Path.GetPathRoot(left) != left &&
                string.Equals(left, right, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }
}
