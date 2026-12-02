using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Codex;
using CodexMobile.Core.History;
using CodexMobile.Core.Observation;
using CodexMobile.Core.Persistence;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class QuestionAnswerEndpoints
{
    private const string BodyKey = "Bff.AnswerBody";
    private const string ObserveTurnKey = "Bff.ObserveQuestionTurn";
    public static void MapQuestionAnswers(this WebApplication app)
    {
        app.MapPost("/v1/threads/{id}/questions/observe", async (string id, HttpContext http, IQuestionSource questions,
            CommandAdmission admission, CancellationToken ct) =>
        {
            var turnId = (string)http.Items[ObserveTurnKey]!;
            var authority = admission.Capture((string)http.Items[SourceFence.EpochKey]!, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, http.Request.Headers.Authorization.ToString()[7..]);
            await questions.ObserveQuestionsAsync(id, turnId, authority, ct);
            return TypedResults.NoContent();
        }).AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            var body = await RequestFields.LimitedJsonAsync(http.Request, 4096, http.RequestAborted);
            if (http.Request.Query.Count != 0 || body.ValueKind != JsonValueKind.Object || body.EnumerateObject().Count() != 1 ||
                !body.TryGetProperty("turnId", out var value) || value.ValueKind != JsonValueKind.String || value.GetString() is not { } turnId)
                throw ApiFault.InvalidRequest();
            ActivityDetailQuery.Validate((string)http.Request.RouteValues["id"]!, turnId, "pending-question");
            http.Items[ObserveTurnKey] = turnId;
            return await next(context);
        }).WithSourceFence();
        app.MapPost("/v1/threads/{id}/questions/respond", async (string id, HttpContext http, QuestionAnswer answer, CommandAdmission admission, ICodexSource source, LazyHistoryIndex history, CancellationToken ct) =>
        {
            if (!source.Capabilities.Questions) throw new ApiFault(501, "not_supported", "Update the PC backend to answer questions.");
            var body = (JsonElement)http.Items[BodyKey]!; var request = body.Deserialize<AnswerRequest>(ApiJson.Wire)!;
            var context = admission.Capture((string)http.Items[SourceFence.EpochKey]!, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, http.Request.Headers.Authorization.ToString()[7..]);
            var result = await answer.ExecuteAsync(id, request, body, context, ct); if (result.Status == CommandState.Accepted) history.Invalidate(id); return TypedResults.Ok(result);
        }).AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext; var raw = await RequestFields.LimitedJsonAsync(http.Request, 32768, http.RequestAborted);
            if (raw.ValueKind != JsonValueKind.Object) throw ApiFault.InvalidRequest(); var normalized = new JsonObject(); var required = new HashSet<string>(["operationId", "questionId", "turnId", "answer"], StringComparer.Ordinal);
            foreach (var field in raw.EnumerateObject()) if (required.Remove(field.Name)) normalized[field.Name] = JsonValue.Create(RequestFields.CoercedString(field.Value));
            if (required.Count != 0) throw ApiFault.InvalidRequest(); using var document = JsonDocument.Parse(LegacyJson.Stringify(normalized)); var body = document.RootElement.Clone();
            QuestionAnswer.Validate((string)http.Request.RouteValues["id"]!, body.Deserialize<AnswerRequest>(ApiJson.Wire)!); http.Items[BodyKey] = body; return await next(context);
        }).WithSourceFence();
    }
}
