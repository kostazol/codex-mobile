using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Push;

namespace CodexMobile.Infrastructure.Push;

public sealed class HttpPushRelayClient : IPushRelayClient
{
    private readonly Uri endpoint;
    private readonly HttpClient http;
    private readonly TimeProvider clock;
    public HttpPushRelayClient(string relay, HttpClient http, TimeProvider clock)
    { PushBridge.ValidateRelay(relay); endpoint = new(relay.TrimEnd('/') + "/v1/push"); this.http = http; this.clock = clock; }
    public async Task<JsonElement> CallAsync(JsonObject envelope, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25), clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new StringContent(LegacyJson.Stringify(envelope), Encoding.UTF8, "application/json") };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false);
        // A configured handler never follows. Refuse before parsing a redirect
        // so neither signatures nor ciphertext reach an untrusted Location.
        if ((int)response.StatusCode is >= 300 and < 400) throw new HttpRequestException("Relay redirect is not allowed.");
        await using var stream = await response.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false);
        var bytes = new byte[4097]; var size = 0;
        while (size < bytes.Length) { var length = await stream.ReadAsync(bytes.AsMemory(size), linked.Token).ConfigureAwait(false); if (length == 0) break; size += length; }
        if (size > 4096) throw new InvalidDataException("Relay response limit.");
        using var json = JsonDocument.Parse(Encoding.UTF8.GetString(bytes, 0, size), new JsonDocumentOptions { MaxDepth = 4096 / 2 + 1 }); var data = json.RootElement;
        if (envelope["action"]?.GetValue<string>() == "confirm" && (int)response.StatusCode == 403 && PushProtocol.String(data, "error") == "challenge_invalid") throw new ApiFault(409, "push_challenge_stale", "Notification challenge has expired or been replaced.");
        if (envelope["action"]?.GetValue<string>() == "send" && (int)response.StatusCode == 403 && PushProtocol.String(data, "error") == "binding_unconfirmed") throw new ApiFault(409, "push_binding_unconfirmed", "Notification registration is no longer active. Retry notification setup.");
        if (!response.IsSuccessStatusCode) throw new ApiFault((int)response.StatusCode == 410 ? 410 : 503, (int)response.StatusCode == 410 ? "push_token_invalid" : "push_relay_unavailable", "Push delivery is temporarily unavailable.", true);
        return data.Clone();
    }
}
