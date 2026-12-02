using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Push;

namespace CodexMobile.Infrastructure.Push;

/// <summary>Only the public relay holds this credential. Fixed destinations; bounded data-only HTTP v1.</summary>
public sealed class FcmTransport : IPushTransport, IDisposable
{
    private readonly HttpClient http;
    private readonly TimeProvider clock;
    private readonly RSA key;
    private readonly string project, email;
    private readonly object gate = new();
    private (string Value, long Until)? cached;
    private Task<string>? loading;
    public FcmTransport(string accountJson, HttpClient http, TimeProvider clock)
    {
        using var json = JsonDocument.Parse(accountJson); var root = json.RootElement;
        var project = PushProtocol.String(root, "project_id"); var email = PushProtocol.String(root, "client_email"); var pem = PushProtocol.String(root, "private_key");
        if (project is null || email is null || pem is null || !PushProtocol.Pattern(project, "\\A[a-z][a-z0-9-]{4,61}[a-z0-9]\\z") || !PushProtocol.Pattern(email, "\\A[^@\\s]+@[^@\\s]+\\.iam\\.gserviceaccount\\.com\\z")) throw new InvalidDataException("Invalid Firebase service configuration.");
        key = RSA.Create(); try { key.ImportFromPem(pem); } catch { key.Dispose(); throw new InvalidDataException("Expected RSA Firebase credential."); }
        this.project = project; this.email = email; this.http = http; this.clock = clock;
    }
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    private Task<string> AccessToken()
    {
        lock (gate)
        {
            if (cached is { } token && token.Until > Now) return Task.FromResult(token.Value);
            if (loading is not null) return loading;
            var task = Task.Run(Authorize); loading = task;
            _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) if (ReferenceEquals(loading, done)) loading = null; }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }
    private static string Encode(object value) => PushProtocol.Encode(JsonSerializer.SerializeToUtf8Bytes(value, ApiJson.Wire));
    private async Task<string> Authorize()
    {
        var seconds = Now / 1000;
        var body = Encode(new { alg = "RS256", typ = "JWT" }) + "." + Encode(new { iss = email, scope = "https://www.googleapis.com/auth/firebase.messaging", aud = "https://oauth2.googleapis.com/token", iat = seconds, exp = seconds + 3600 });
        var assertion = body + "." + PushProtocol.Encode(key.SignData(Encoding.UTF8.GetBytes(body), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/token") { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer", ["assertion"] = assertion }) };
        var (status, result) = await Request(request, "authorization", CancellationToken.None).ConfigureAwait(false);
        var token = PushProtocol.String(result, "access_token");
        if ((int)status is < 200 or >= 300 || token is null || token.Length > 8192 || !result.TryGetProperty("expires_in", out var expiry) || expiry.ValueKind != JsonValueKind.Number || !double.IsFinite(expiry.GetDouble())) throw new FcmFailure("authorization", (int)status);
        lock (gate) cached = (token, Now + (long)(Math.Max(0, Math.Min(expiry.GetDouble() - 60, 3540)) * 1000));
        return token;
    }
    private async Task<(HttpStatusCode, JsonElement)> Request(HttpRequestMessage request, string stage, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10), clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
        if ((int)response.StatusCode is >= 300 and < 400) throw new FcmFailure(stage, (int)response.StatusCode, true);
        if (stage == "delivery" && response.StatusCode == HttpStatusCode.Unauthorized) lock (gate) cached = null;
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
            var bytes = new byte[16385]; var size = 0;
            while (size < bytes.Length) { var length = await stream.ReadAsync(bytes.AsMemory(size), linked.Token).ConfigureAwait(false); if (length == 0) break; size += length; }
            if (size > 16384) throw new InvalidDataException("Upstream response limit.");
            using var json = JsonDocument.Parse(Encoding.UTF8.GetString(bytes, 0, size), new JsonDocumentOptions { MaxDepth = 16384 / 2 + 1 }); return (response.StatusCode, json.RootElement.Clone());
        }
        catch (Exception error) when (!response.IsSuccessStatusCode)
        {
            // The status proves rejection even if the bounded body reader fails.
            // A malformed success retains its original unknown-outcome failure.
            throw new FcmFailure(stage, (int)response.StatusCode, true, error);
        }
    }
    public async Task<PushDelivery> SendAsync(string token, IReadOnlyDictionary<string, string> data, CancellationToken ct)
    {
        string access;
        try { access = await AccessToken().ConfigureAwait(false); }
        catch (FcmFailure) { throw; }
        catch (Exception authorizationError) { throw new FcmFailure("authorization", 0, true, authorizationError); }
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://fcm.googleapis.com/v1/projects/{project}/messages:send");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        request.Content = new StringContent(JsonSerializer.Serialize(new { message = new { token, data, android = new { priority = "HIGH", ttl = data.GetValueOrDefault("kind") == "enrollment" ? "600s" : "3600s" } } }, ApiJson.Wire), Encoding.UTF8, "application/json");
        var (status, result) = await Request(request, "delivery", ct).ConfigureAwait(false);
        if ((int)status is >= 200 and < 300 && PushProtocol.String(result, "name") is not null) return PushDelivery.Accepted;
        if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object && error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array &&
            details.EnumerateArray().Any(row => PushProtocol.String(row, "@type") == "type.googleapis.com/google.firebase.fcm.v1.FcmError" && PushProtocol.String(row, "errorCode") == "UNREGISTERED")) return PushDelivery.Invalid;
        if ((int)status is 401 or 429 or 500 or 503) return PushDelivery.Retry;
        throw new FcmFailure("delivery", (int)status, (int)status is < 200 or >= 300);
    }
    public void Dispose() => key.Dispose();
}
