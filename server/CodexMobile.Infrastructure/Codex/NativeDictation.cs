using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Dictation;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Dedicated native-account transcription transport; never accepts a client URL or credential.</summary>
public sealed class NativeDictation(HttpClient client, TimeProvider clock)
{
    private static JsonElement Field(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var found) ? found : default;
    private static string? Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.Deserialize<string>(ApiJson.Wire) : null;
    public async Task<string> TranscribeAsync(byte[] audio, string? language, Func<CancellationToken, Task<NativeAuthSnapshot>> acquire, Func<CancellationToken, Task> verify, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); var credentials = await acquire(ct).ConfigureAwait(false); ct.ThrowIfCancellationRequested();
        var account = credentials.Account; var auth = credentials.Auth; var requirements = credentials.Requirements;
        if (NativeJson.Serialize(new { account, requirements, auth }).Length > 1048576)
            throw new ApiFault(502, "dictation_auth_unavailable", "Codex authentication exceeded its response limit.");
        var token = Text(Field(auth, "authToken"));
        if (Text(Field(auth, "authMethod")) is not ("chatgpt" or "chatgptAuthTokens") || token is null || Text(Field(Field(account, "account"), "type")) != "chatgpt")
            throw new ApiFault(503, "dictation_auth_unavailable", "Sign in to ChatGPT on the PC to use dictation.");
        JsonElement claims;
        try
        {
            var payload = token.Split('.').ElementAtOrDefault(1) ?? ""; payload = payload.Replace('-', '+').Replace('_', '/');
            using var document = JsonDocument.Parse(Convert.FromBase64String(payload.PadRight((payload.Length + 3) / 4 * 4, '='))); claims = document.RootElement.Clone();
        }
        catch (Exception error) when (error is FormatException or JsonException)
        { throw new ApiFault(503, "dictation_auth_unavailable", "Codex could not provide a usable dictation session."); }
        var identity = Field(claims, "https://api.openai.com/auth"); var selected = Field(identity, "chatgpt_account_id");
        var accountId = Text(selected.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? Field(identity, "account_id") : selected);
        var expiry = Field(claims, "exp"); var routing = Field(account, "workspaceRouting");
        if (string.IsNullOrEmpty(accountId) || expiry.ValueKind != JsonValueKind.Number || !expiry.TryGetDouble(out var exp) || !double.IsFinite(exp) || exp * 1000 <= clock.GetUtcNow().ToUnixTimeMilliseconds() || Text(Field(routing, "chatgptAccountId")) != accountId)
            throw RefreshAuth();
        var backend = Text(Field(routing, "backendOrigin")); var route = Text(Field(routing, "accountRoutingOverride"));
        if (!Uri.TryCreate(backend, UriKind.Absolute, out var origin)) throw new ApiFault(503, "dictation_routing_unavailable", "Dictation is unavailable for this workspace routing.");
        if (origin.Scheme != "https" || origin.GetLeftPart(UriPartial.Authority) != backend || !string.IsNullOrEmpty(origin.UserInfo) || origin.Host is not ("chatgpt.com" or "us.chatgpt.com" or "us-cr.chatgpt.com" or "gov.chatgpt.com") || route is not ("NO_CONSTRAINT" or "us" or "us_cr") ||
            requirements.ValueKind != JsonValueKind.Object || !requirements.TryGetProperty("requirements", out var limits) || Field(Field(limits, "application"), "network").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            throw new ApiFault(503, "dictation_routing_unavailable", "This workspace requires a dictation transport that Mobile does not yet support.");
        var boundary = "----codex-transcribe-" + Guid.NewGuid();
        using var body = new MultipartFormDataContent(boundary); using var file = new ByteArrayContent(audio); file.Headers.ContentType = new("audio/wav"); body.Add(file, "file", "codex.wav");
        if (language is not null) body.Add(new StringContent(language), "language");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, "/backend-api/transcribe")) { Content = body };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token); request.Headers.Add("ChatGPT-Account-Id", accountId);
        request.Headers.Add("originator", "Codex Desktop"); request.Headers.Add("User-Agent", "Codex Mobile");
        if (route != "NO_CONSTRAINT") request.Headers.Add("X-OpenAI-Account-Routing-Override", route);
        if (Field(identity, "is_fedramp").ValueKind == JsonValueKind.True) request.Headers.Add("X-OpenAI-Fedramp", "true");
        await verify(ct).ConfigureAwait(false); ct.ThrowIfCancellationRequested();
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw RefreshAuth();
                if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new ApiFault(429, "dictation_busy", "The transcription service is busy. Retry this recording explicitly.", true);
                throw new ApiFault(502, "dictation_failed", "The transcription service could not finish. Retry this recording explicitly.", true);
            }
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var bytes = new MemoryStream(); var buffer = new byte[4096]; int count;
            while ((count = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
            { if (bytes.Length + count > DictationCache.ResponseBytes) throw new ApiFault(502, "dictation_response_invalid", "The transcription response exceeded its limit."); bytes.Write(buffer, 0, count); }
            JsonElement result;
            try { using var document = JsonDocument.Parse(bytes.ToArray(), new JsonDocumentOptions { MaxDepth = DictationCache.ResponseBytes / 2 + 1 }); result = document.RootElement.Clone(); }
            catch (JsonException) { throw new ApiFault(502, "dictation_response_invalid", "The transcription service returned invalid text."); }
            var text = Text(Field(result, "text"));
            if (text is null || Encoding.UTF8.GetByteCount(text) > DictationCache.TextBytes) throw new ApiFault(502, "dictation_response_invalid", "The transcription response exceeded its text limit.");
            await verify(ct).ConfigureAwait(false); ct.ThrowIfCancellationRequested(); return text;
        }
        catch (ApiFault) { throw; }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        { ct.ThrowIfCancellationRequested(); throw new ApiFault(502, "dictation_failed", "The PC could not reach the transcription service. Retry this recording explicitly.", true); }
    }
    private static ApiFault RefreshAuth() => new(503, "dictation_auth_unavailable", "Refresh the ChatGPT session on the PC and retry dictation.", true);
}
