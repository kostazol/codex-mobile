using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Composer;
using CodexMobile.Core.History;
using CodexMobile.Core.Persistence;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class ComposerEndpoints
{
    private const string SpeedBody = "Bff.SpeedBody";
    public static void MapComposer(this WebApplication app)
    {
        app.MapGet("/v1/composer/new", async (HttpContext http, ComposerQuery query, ICodexSource source, CancellationToken ct) =>
            TypedResults.Ok(await query.ReadNewAsync((string)http.Items[SourceFence.EpochKey]!, source.Capabilities.Attachments, ct)))
            .WithSourceFence();
        app.MapGet("/v1/threads/{id}/composer", async (string id, HttpContext http, ComposerQuery query, ICodexSource source, CancellationToken ct) =>
            TypedResults.Ok(await query.ReadAsync(id, (string)http.Items[SourceFence.EpochKey]!, source.Capabilities.Attachments, ct)))
            .WithSourceFence();
        app.MapPost("/v1/threads/{id}/composer/prediction", async (string id, HttpContext http, ICodexSource source, CommandAdmission admission, CancellationToken ct) =>
        {
            var body = await RequestFields.LimitedJsonAsync(http.Request, 2048, ct);
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("turnId", out var turn) ||
                turn.ValueKind != JsonValueKind.String)
                throw ApiFault.InvalidRequest();
            var hasManual = body.TryGetProperty("manual", out var mode);
            if (body.EnumerateObject().Count() != (hasManual ? 2 : 1) ||
                hasManual && mode.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw ApiFault.InvalidRequest();
            var turnId = turn.GetString()!;
            ActivityDetailQuery.Validate(id, turnId, "_");
            var prediction = source.Capabilities.ComposerPredictions && source is IComposerPredictionSource predictions
                ? await predictions.PredictAsync(id, turnId, mode.ValueKind == JsonValueKind.True, Authority(http, admission), ct)
                : new ComposerPrediction(turnId, null);
            return TypedResults.Ok(prediction);
        }).WithSourceFence();
        app.MapPost("/v1/threads/{id}/composer/speed", async (string id, HttpContext http, ComposerSpeedCommand speed, CommandAdmission admission, CancellationToken ct) =>
        {
            var body = (JsonElement)http.Items[SpeedBody]!;
            return TypedResults.Ok(await speed.ExecuteAsync(id, body.Deserialize<ComposerSpeedChange>(ApiJson.Wire)!, body, Authority(http, admission), ct));
        }).AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext; var raw = await RequestFields.LimitedJsonAsync(http.Request, 4096, http.RequestAborted);
            RejectExtra(raw, ["operationId", "model", "effort", "tier", "expected"]);
            if (raw.ValueKind != JsonValueKind.Object || !raw.TryGetProperty("expected", out var expected)) throw ApiFault.InvalidRequest();
            RejectExtra(expected, ["model", "effort", "tier", "known"]);
            var normalized = Normalize(raw, true); using var document = JsonDocument.Parse(LegacyJson.Stringify(normalized)); var body = document.RootElement.Clone();
            ComposerSpeedCommand.Validate((string)http.Request.RouteValues["id"]!, body.Deserialize<ComposerSpeedChange>(ApiJson.Wire)!);
            http.Items[SpeedBody] = body; return await next(context);
        }).WithSourceFence();
        app.MapPost("/v1/threads/{id}/connect", async (string id, bool? desktopHandoff, HttpContext http, SessionConnect connect, CommandAdmission admission, ICodexSource source, CancellationToken ct) =>
        {
            if (!source.Capabilities.SessionConnect) throw new ApiFault(501, "not_supported", "Session connection is unavailable.");
            return TypedResults.Ok(await connect.ExecuteAsync(id, Authority(http, admission), ct, desktopHandoff == true));
        }).AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext; var body = await RequestFields.LimitedJsonAsync(http.Request, 8192, http.RequestAborted);
            // The original empty-object schema discards additional fields.
            if (body.ValueKind != JsonValueKind.Object) throw ApiFault.InvalidRequest(); HistoryQuery.Validate((string)http.Request.RouteValues["id"]!, null);
            return await next(context);
        }).WithSourceFence();
    }
    private static CommandContext Authority(HttpContext http, CommandAdmission admission) => admission.Capture((string)http.Items[SourceFence.EpochKey]!, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, http.Request.Headers.Authorization.ToString()[7..]);
    private static void RejectExtra(JsonElement raw, string[] allowed)
    {
        // Fastify's pre-validation checks these keys before its schema coercion.
        if (raw.ValueKind == JsonValueKind.Array && raw.GetArrayLength() != 0 || raw.ValueKind == JsonValueKind.Object && raw.EnumerateObject().Any(field => !allowed.Contains(field.Name, StringComparer.Ordinal)))
            throw new ApiFault(400, "invalid_speed_change", "Only speed, model and reasoning settings can be changed here.");
    }
    private static JsonObject Normalize(JsonElement raw, bool root)
    {
        if (raw.ValueKind != JsonValueKind.Object) throw ApiFault.InvalidRequest();
        var required = new HashSet<string>(root ? ["operationId", "model", "effort", "tier", "expected"] : ["model", "effort", "tier"], StringComparer.Ordinal); var result = new JsonObject();
        foreach (var field in raw.EnumerateObject())
        {
            if (!root && field.Name == "known")
            {
                if (field.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) || result.ContainsKey("known"))
                    throw ApiFault.InvalidRequest();
                result["known"] = field.Value.GetBoolean();
                continue;
            }
            if (!required.Remove(field.Name)) throw ApiFault.InvalidRequest();
            if (field.Name == "expected") result[field.Name] = Normalize(field.Value, false);
            else
            {
                // AJV preserves a directly nullable value, but unwraps [null]
                // into string coercion first, producing the empty string.
                result[field.Name] = field.Name is "effort" or "tier" && field.Value.ValueKind == JsonValueKind.Null ? null : JsonValue.Create(RequestFields.CoercedString(field.Value));
            }
        }
        if (required.Count != 0) throw ApiFault.InvalidRequest(); return result;
    }
}
