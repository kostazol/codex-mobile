using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Push;
using CodexMobile.Server.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

public sealed class RelayIngressTests
{
    private sealed class Home : IDisposable
    {
        internal readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "codex-relay-ingress-" + Guid.NewGuid());
        public Home() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, true);
    }
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(1800000000000); }
    private sealed class Sender : IPushTransport
    {
        public Task<PushDelivery> SendAsync(string token, IReadOnlyDictionary<string, string> data, CancellationToken ct) => throw new InvalidOperationException("No unsigned request may send.");
    }
    private static string[] Settings(Home home, string keyFile)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return ["--Relay:Enabled=true", "--Relay:Port=" + port, "--Relay:StateDirectory=" + System.IO.Path.Combine(home.Path, "state"),
            "--Relay:CredentialFile=" + System.IO.Path.Combine(home.Path, "unused.json"), "--Relay:ProtectedStateDirectories:0=" + home.Path + "-bff",
            "--Relay:ProtectedStateDirectories:1=" + home.Path + "-preview", "--Relay:IngressKeyFile=" + keyFile];
    }
    private static void Configure(Microsoft.AspNetCore.Builder.WebApplicationBuilder builder)
    { builder.Services.AddSingleton<IPushTransport>(new Sender()); builder.Services.AddSingleton<TimeProvider>(new Clock()); }
    private static HttpRequestMessage Request(string? key, string? peer)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/push") { Content = new StringContent("{}") };
        if (key is not null) request.Headers.Add("X-Codex-Relay-Key", key);
        if (peer is not null) request.Headers.Add("X-Codex-Relay-IP", peer);
        request.Headers.Add("CF-Connecting-IP", "198.51.100.200"); request.Headers.Add("X-Forwarded-For", "198.51.100.201");
        return request;
    }

    [Fact]
    public async Task RelayGatewayRequiresItsPrivateKeyBeforeAnyForwardedPeerCanConsumeAdmission()
    {
        using var home = new Home(); var file = System.IO.Path.Combine(home.Path, "gateway-key"); var key = new string('a', 64); await File.WriteAllTextAsync(file, key, TestContext.Current.CancellationToken);
        await using var app = PushRelayHost.Build(Settings(home, file), Configure); await app.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            foreach (var wrong in new string?[] { null, new string('b', 64), key + "x" })
            {
                using var request = Request(wrong, "203.0.113.1"); using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode); Assert.Contains("ingress_required", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            }
            using var duplicate = Request(key, "203.0.113.1"); duplicate.Headers.Add("X-Codex-Relay-Key", key);
            using var refused = await http.SendAsync(duplicate, TestContext.Current.CancellationToken); Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
            using var valid = Request(key, "203.0.113.1"); using var accepted = await http.SendAsync(valid, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Unauthorized, accepted.StatusCode); // Core signature admission, not an ingress refusal.
            using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var signed = PushProtocol.Sign(signing, "status", new JsonObject { ["bindingId"] = new string('0', 64) }, 1800000000000);
            using var status = Request(key, "203.0.113.1"); status.Content = new StringContent(LegacyJson.Stringify(signed), Encoding.UTF8, "application/json");
            using var read = await http.SendAsync(status, TestContext.Current.CancellationToken); Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            using var body = JsonDocument.Parse(await read.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)); Assert.False(body.RootElement.GetProperty("active").GetBoolean());
        }
        finally { await app.StopAsync(TestContext.Current.CancellationToken); }
    }

    [Fact]
    public async Task RelayGatewayKeepsDistinctAuthenticatedClientRateWindowsBehindOneLoopbackProxy()
    {
        using var home = new Home(); var file = System.IO.Path.Combine(home.Path, "gateway-key"); var key = new string('a', 64); await File.WriteAllTextAsync(file, key + "\n", TestContext.Current.CancellationToken);
        await using var app = PushRelayHost.Build(Settings(home, file), Configure); await app.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            for (var index = 0; index < 61; index++)
            {
                using var request = Request(key, "203.0.113.1"); using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
                Assert.Equal(index < 60 ? HttpStatusCode.Unauthorized : HttpStatusCode.TooManyRequests, response.StatusCode);
            }
            using var other = Request(key, "2001:db8::2"); using var independent = await http.SendAsync(other, TestContext.Current.CancellationToken); Assert.Equal(HttpStatusCode.Unauthorized, independent.StatusCode);
        }
        finally { await app.StopAsync(TestContext.Current.CancellationToken); }
    }

    [Theory]
    [InlineData(null)] [InlineData("hostname.invalid")] [InlineData("127.1")] [InlineData("1")]
    [InlineData("203.0.113.1,203.0.113.2")] [InlineData("fe80::1%1")] [InlineData("01.2.3.4")]
    public async Task RelayGatewayRejectsMissingOrAmbiguousClientAddresses(string? peer)
    {
        using var home = new Home(); var file = System.IO.Path.Combine(home.Path, "gateway-key"); var key = new string('a', 64); await File.WriteAllTextAsync(file, key, TestContext.Current.CancellationToken);
        await using var app = PushRelayHost.Build(Settings(home, file), Configure); await app.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) }; using var request = Request(key, peer);
            using var response = await http.SendAsync(request, TestContext.Current.CancellationToken); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        finally { await app.StopAsync(TestContext.Current.CancellationToken); }
    }

    [Theory]
    [InlineData("missing")] [InlineData("short")] [InlineData("invalid")] [InlineData("oversized")] [InlineData("directory")]
    public async Task RelayGatewayInvalidPrivateKeysRefuseStartupBeforeOpeningState(string kind)
    {
        using var home = new Home(); var file = System.IO.Path.Combine(home.Path, "gateway-key");
        if (kind == "directory") Directory.CreateDirectory(file);
        else if (kind != "missing") await File.WriteAllTextAsync(file, kind == "short" ? "short" : kind == "invalid" ? new string('z', 64) : new string('a', 67), TestContext.Current.CancellationToken);
        await using var app = PushRelayHost.Build(Settings(home, file), Configure);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => app.StartAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Relay ingress credential is unavailable or invalid.", error.Message);
        Assert.False(File.Exists(System.IO.Path.Combine(home.Path, "state/instance.lock")));
        Assert.False(File.Exists(System.IO.Path.Combine(home.Path, "state/push-relay.sqlite")));
    }
}
