using System.Net;
using System.Text.Json;
using CodexMobile.Host;

internal static partial class Program
{
    private static async Task PairingProtocol()
    {
        const string origin = "https://mobile.example.test:17208";
        Check(BridgePairingClient.NormalizeOrigin(" https://Mobile.Example.Test:17208/ ") == origin, "Unexpected canonical HTTPS origin.");
        foreach (var invalid in new[] { "http://mobile.example.test", origin + "/v1", origin + "//", origin + "?x", origin + "#", "https://user@mobile.example.test" })
            await Refused(() => Task.FromResult(BridgePairingClient.NormalizeOrigin(invalid)), BridgePairingError.InvalidOrigin);

        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_800_000_000_000);
        const string code = "abcdefghijklmnopqrstuvwxyzABCDEF0123456789_";
        var valid = JsonSerializer.SerializeToElement(new { secret = code, expiresAt = now.ToUnixTimeMilliseconds() + 120000 });
        var invitation = BridgePairingClient.ParseInvitation(origin, valid, now);
        Check(invitation.Link == "codexmobile://pair?v=1&origin=https%3A%2F%2Fmobile.example.test%3A17208&secret=" + code,
            "Windows generated an incompatible APK pairing link.");
        Check(invitation.ExpiresAt == now.AddMinutes(2) && !invitation.ToString()!.Contains(code, StringComparison.Ordinal),
            "Invitation expiry or secret diagnostics are invalid.");
        var expired = JsonSerializer.SerializeToElement(new { secret = code, expiresAt = now.ToUnixTimeMilliseconds() });
        await Refused(() => Task.FromResult(BridgePairingClient.ParseInvitation(origin, expired, now)), BridgePairingError.EnrollmentUnavailable);

        using var edge = new PairingEdge();
        using var client = new HttpClient(edge) { MaxResponseContentBufferSize = 8192 };
        await BridgePairingClient.VerifyPublicRoutesAsync(client, origin, CancellationToken.None);
        Check(edge.Count == 3, "Pairing did not verify the complete public API boundary.");
        edge.InternalStatus = HttpStatusCode.OK;
        await Refused(() => BridgePairingClient.VerifyPublicRoutesAsync(client, origin, CancellationToken.None), BridgePairingError.PublicInternalRoute);

        static async Task Refused(Func<Task> action, BridgePairingError expected)
        {
            try { await action(); }
            catch (BridgePairingException error) when (error.Error == expected) { return; }
            throw new Exception("Unsafe pairing was not refused as expected.");
        }
    }

    private sealed class PairingEdge : HttpMessageHandler
    {
        public int Count { get; private set; }
        public HttpStatusCode InternalStatus { get; set; } = HttpStatusCode.Forbidden;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Check(request.Method == HttpMethod.Get && request.RequestUri?.Scheme == "https" && !request.Headers.Contains("X-PC-Admin"),
                "Pairing sent a mutation or admin credential to the public edge.");
            Count++;
            var (status, json) = request.RequestUri!.AbsolutePath switch
            {
                "/healthz" => (HttpStatusCode.OK, """{"ok":true,"apiVersion":1}"""),
                "/v1/session" => (HttpStatusCode.Unauthorized, """{"error":"unauthorized"}"""),
                "/internal/readiness" => (InternalStatus, new string('x', 12_288)),
                _ => throw new Exception("Unexpected pairing edge route.")
            };
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json) });
        }
    }
}
