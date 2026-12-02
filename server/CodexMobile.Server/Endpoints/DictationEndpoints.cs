using System.Security.Claims;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Dictation;
using CodexMobile.Server.Http;

namespace CodexMobile.Server.Endpoints;

public static class DictationEndpoints
{
    public static void MapDictation(this WebApplication app)
    {
        app.MapPost("/v1/dictation", async (HttpContext http, ICodexSource source, DictationCache cache, CommandAdmission admission, CancellationToken ct) =>
        {
            var body = await RequestFields.LimitedJsonAsync(http.Request, 3 * 1024 * 1024, ct);
            if (body.ValueKind != JsonValueKind.Object) throw ApiFault.InvalidRequest();
            string? operation = null, audio = null, language = null;
            foreach (var field in body.EnumerateObject())
            {
                // The old closed Fastify schema strips unrelated fields and coerces scalar strings.
                if (field.Name == "operationId") operation = RequestFields.CoercedString(field.Value);
                else if (field.Name == "audioBase64") audio = RequestFields.CoercedString(field.Value);
                else if (field.Name == "language") language = RequestFields.CoercedString(field.Value);
            }
            if (operation is null || audio is null || audio.Length > DictationCache.Base64Limit || language?.Length > 35) throw ApiFault.InvalidRequest();
            OperationIdentifier.Validate(operation);
            if (!source.Capabilities.Dictation || source is not IDictationSource transcriber) throw new ApiFault(501, "not_supported", "Update the PC backend to use recorded dictation.");
            var context = admission.Capture((string)http.Items[SourceFence.EpochKey]!, http.User.FindFirstValue(ClaimTypes.NameIdentifier)!, http.Request.Headers.Authorization.ToString()[7..]);
            async Task Verify(CancellationToken token) { token.ThrowIfCancellationRequested(); await context.Admit(); token.ThrowIfCancellationRequested(); context.RequireDispatch(); }
            var result = await cache.ExecuteAsync(context.Scope, new(operation, audio, language), ct,
                async (bytes, token) => { await Verify(token); var text = await transcriber.TranscribeAsync(bytes, language, context.Epoch, Verify, token); await Verify(token); return text; });
            context.Check(); return TypedResults.Ok(result);
        }).WithSourceFence();
    }
}
