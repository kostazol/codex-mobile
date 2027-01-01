using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core.Codex;
using CodexMobile.Server.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CodexMobile.Tests;

public sealed class HostAuthorizationConformanceTests
{
    private sealed class Source(Capabilities capabilities) : ICodexSource
    {
        public Capabilities Capabilities => capabilities;
        public SourceHealth Health => new("ready", null);
        public Task<string> IdentityAsync(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult("synthetic-source"); }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Actual legacy fixtures required.");
    private static async Task<JsonDocument> Corpus(CancellationToken ct) => JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "auth-cases.json"), ct));
    private static ServerFixture Host(JsonElement corpus, string state) => new()
    {
        StateDirectory = state, OverrideSource = new Source(corpus.GetProperty("capabilities").Deserialize<Capabilities>(ApiJson.Wire)!),
        ConfigureServices = services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(corpus.GetProperty("now").GetInt64()) }); }
    };
    private static JsonNode? Transform(JsonNode? node, Func<string, string> map) => node switch
    {
        JsonObject obj => new JsonObject(obj.Select(pair => KeyValuePair.Create(pair.Key, Transform(pair.Value, map)))),
        JsonArray array => new JsonArray(array.Select(item => Transform(item, map)).ToArray()),
        JsonValue scalar when scalar.TryGetValue<string>(out var text) => JsonValue.Create(map(text)),
        _ => node?.DeepClone()
    };
    private static void Save(string? kind, JsonNode? result, Dictionary<string, string> bindings)
    {
        if (kind is null) return;
        if (kind == "enrollment")
        {
            var secret = result!["secret"]!.GetValue<string>(); Assert.Matches("^[A-Za-z0-9_-]{43}$", secret); bindings["$enrollment"] = secret; return;
        }
        Assert.True(kind is "paired" or "refreshed" or "unicode" or "numeric" or "boolean" or "urn" or "overflow" or "negative");
        foreach (var (field, name) in new[] { ("accessToken", "access"), ("refreshToken", "refresh"), ("deviceId", "device") })
        {
            var value = result![field]!.GetValue<string>();
            if (kind == "refreshed" && name == "refresh") Assert.Equal(bindings["$existing-refresh"], value);
            else Assert.Matches(name == "device" ? "^[a-f0-9-]{36}$" : "^[A-Za-z0-9_-]{43}$", value);
            if (name == "device") Assert.True(Guid.TryParseExact(value, "D", out _));
            bindings["$" + kind + "-" + name] = value;
        }
    }

    [Fact(Timeout = 30000)]
    public async Task AuthorizationAndPrivateHostRoutesMatchActualLegacyWireReplayRevocationAndPermanentKeys()
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); using var home = new TestDirectory(); Directory.CreateDirectory(home.Root);
        await File.WriteAllTextAsync(Path.Combine(home.Root, "devices.json"), corpus.RootElement.GetProperty("initialState").GetString(), ct);
        var bindings = corpus.RootElement.GetProperty("bindings").EnumerateObject().ToDictionary(pair => pair.Name, pair => pair.Value.GetString()!, StringComparer.Ordinal);
        await using var fixture = Host(corpus.RootElement, home.Root); fixture.UseRealHttp();
        using var client = fixture.CreateClient(); using var pc = fixture.Pc();
        var steps = corpus.RootElement.GetProperty("steps"); Assert.True(steps.GetArrayLength() >= 51);
        foreach (var row in steps.EnumerateArray())
        {
            var name = row.GetProperty("name").GetString()!; var expected = row.GetProperty("expected");
            using var request = new HttpRequestMessage(new HttpMethod(row.GetProperty("method").GetString()!), row.GetProperty("url").GetString());
            if (row.GetProperty("pc").GetBoolean()) request.Headers.Add("x-pc-admin", pc.DefaultRequestHeaders.GetValues("x-pc-admin").Single());
            if (row.GetProperty("remote").GetBoolean()) request.Headers.Add("x-fixture-remote", "1");
            if (row.GetProperty("auth").ValueKind == JsonValueKind.String) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bindings[row.GetProperty("auth").GetString()!]);
            if (row.GetProperty("body").ValueKind != JsonValueKind.Null)
            {
                var body = Transform(JsonNode.Parse(row.GetProperty("body").GetRawText()), value => bindings.GetValueOrDefault(value, value));
                var json = body!.ToJsonString(ApiJson.Wire);
                if (row.GetProperty("numericName").GetString() is { } numeric)
                { Assert.True(numeric is "1e309" or "-1e309"); json = json.Replace("\"deviceName\":null", "\"deviceName\":" + numeric, StringComparison.Ordinal); }
                if (row.GetProperty("bodyBytes").ValueKind == JsonValueKind.Number)
                { var size = row.GetProperty("bodyBytes").GetInt32(); Assert.True(size >= Encoding.UTF8.GetByteCount(json)); json += new string(' ', size - Encoding.UTF8.GetByteCount(json)); }
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }
            using var response = await client.SendAsync(request, ct); var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            Assert.True((int)response.StatusCode == expected.GetProperty("status").GetInt32(), name + ": unexpected HTTP status " + response.StatusCode);
            JsonNode? actual = bytes.Length == 0 ? null : JsonNode.Parse(bytes);
            Save(row.GetProperty("save").GetString(), actual, bindings);
            var normalized = Transform(actual, value => bindings.FirstOrDefault(pair => pair.Value == value).Key ?? value);
            var expectedBody = JsonNode.Parse(expected.GetProperty("body").GetRawText());
            if (expectedBody is JsonObject envelope && envelope["capabilities"] is JsonObject capabilities)
                foreach (var retired in new[] { "voice", "historyGroups", "activeHistoryGroups", "ownerModeInheritance", "sharedQueue", "historyPaging", "passkeys", "events", "liveActivity", "queueEditing", "activityCoverage" }) capabilities.Remove(retired);
            Assert.True(JsonNode.DeepEquals(expectedBody, normalized), name + ": " + normalized?.ToJsonString(ApiJson.Wire));
            foreach (var header in expected.GetProperty("headers").EnumerateObject())
                Assert.Equal(header.Value.GetString(), response.Headers.TryGetValues(header.Name, out var values) ? values.Single() : null);
        }
    }

    [Fact(Timeout = 30000)]
    public async Task ActualLegacyIssuedPhoneKeysSurviveCSharpRefreshAndReturnToTheLegacyReader()
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = await Corpus(ct); using var home = new TestDirectory(); Directory.CreateDirectory(home.Root);
        var issued = corpus.RootElement.GetProperty("issued"); var original = issued.GetProperty("session").Deserialize<DeviceSession>(ApiJson.Wire)!;
        await File.WriteAllBytesAsync(Path.Combine(home.Root, "devices.json"), Convert.FromBase64String(issued.GetProperty("state").GetString()!), ct);
        await using var fixture = Host(corpus.RootElement, home.Root); fixture.UseRealHttp(); using var client = fixture.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", original.AccessToken);
        using var session = await client.GetAsync("/v1/session", ct); Assert.True(session.IsSuccessStatusCode);
        using var response = await client.PostAsync("/v1/auth/refresh", new StringContent(JsonSerializer.Serialize(new RefreshRequest(original.RefreshToken, Guid.NewGuid().ToString()), ApiJson.Wire), Encoding.UTF8, "application/json"), ct);
        Assert.True(response.IsSuccessStatusCode); var refreshed = (await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<DeviceSession>(response.Content, ApiJson.Wire, ct))!;
        Assert.Equal(original.RefreshToken, refreshed.RefreshToken); Assert.Equal(original.ServerId, refreshed.ServerId); Assert.Equal(original.AccountEpoch, refreshed.AccountEpoch); Assert.Equal(original.DeviceId, refreshed.DeviceId);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", refreshed.AccessToken);
        Assert.True((await client.GetAsync("/v1/session", ct)).IsSuccessStatusCode);
        var state = await File.ReadAllBytesAsync(Path.Combine(home.Root, "devices.json"), ct);
        using var parsed = JsonDocument.Parse(state); Assert.Equal("preserve", parsed.RootElement.GetProperty("retainedFutureField").GetString());
        using var oldState = JsonDocument.Parse(Convert.FromBase64String(issued.GetProperty("state").GetString()!));
        var expectedName = oldState.RootElement.GetProperty("devices").EnumerateArray().Single(row => row.GetProperty("id").GetString() == original.DeviceId).GetProperty("name").GetString();
        Assert.Equal(expectedName, parsed.RootElement.GetProperty("devices").EnumerateArray().Single(row => row.GetProperty("id").GetString() == original.DeviceId).GetProperty("name").GetString());
        await File.WriteAllTextAsync(Path.Combine(Fixtures, "auth-csharp-bridge.json"), JsonSerializer.Serialize(new { state = Convert.ToBase64String(state), session = refreshed }, ApiJson.Wire), ct);
    }

    [Fact(Timeout = 30000)]
    public async Task AddressProofBindsExistingPairingToTheConfiguredOriginUntilRevoked()
    {
        const string configuredOrigin = "https://bridge.example.test:8443";
        const string alternateHost = "other.example.test:9443";
        var ct = TestContext.Current.CancellationToken;
        using var corpus = await Corpus(ct);
        using var home = new TestDirectory();
        Directory.CreateDirectory(home.Root);
        var issued = corpus.RootElement.GetProperty("issued");
        var paired = issued.GetProperty("session").Deserialize<DeviceSession>(ApiJson.Wire)!;
        var devicesPath = Path.Combine(home.Root, "devices.json");
        await File.WriteAllBytesAsync(devicesPath, Convert.FromBase64String(issued.GetProperty("state").GetString()!), ct);
        await using var host = Host(corpus.RootElement, home.Root);
        var fixture = host.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Bff:DeploymentMode"] = nameof(ServerDeploymentMode.Preview),
                ["Bff:PublicOrigin"] = configuredOrigin
            })));
        fixture.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        using var client = fixture.CreateClient();
        using var pc = fixture.CreateClient();
        pc.DefaultRequestHeaders.Add("x-pc-admin", fixture.Services.GetRequiredService<ServerLifetime>().AdminToken);
        var before = await File.ReadAllBytesAsync(devicesPath, ct);
        var availableBefore = await pc.GetStringAsync("/internal/devices", ct);

        string ExpectedProof(string origin, string challenge)
        {
            var message = string.Join('\n', "codex-mobile/address-proof/v1", origin, paired.ServerId,
                paired.AccountEpoch, paired.DeviceId, challenge);
            var key = SHA256.HashData(Encoding.UTF8.GetBytes(paired.RefreshToken));
            return Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(message)));
        }

        async Task<string> RequestProof(string challenge)
        {
            using var response = await client.PostAsJsonAsync("/v1/auth/address-proof",
                new AddressProofRequest(paired.DeviceId, challenge), ApiJson.Wire, ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var proof = await response.Content.ReadFromJsonAsync<AddressProof>(ApiJson.Wire, ct);
            return Assert.IsType<AddressProof>(proof).Proof;
        }

        var challenge = Guid.NewGuid().ToString("D");
        var firstProof = await RequestProof(challenge);
        Assert.Equal(ExpectedProof(configuredOrigin, challenge), firstProof);

        client.DefaultRequestHeaders.Host = alternateHost;
        client.DefaultRequestHeaders.Add("Forwarded", $"proto=https;host=\"{alternateHost}\"");
        client.DefaultRequestHeaders.Add("X-Forwarded-Host", alternateHost);
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        var freshChallenge = Guid.NewGuid().ToString("D");
        var freshProof = await RequestProof(freshChallenge);
        Assert.Equal(ExpectedProof(configuredOrigin, freshChallenge), freshProof);
        Assert.NotEqual(ExpectedProof("https://" + alternateHost, freshChallenge), freshProof);
        Assert.NotEqual(firstProof, freshProof);
        Assert.Equal(before, await File.ReadAllBytesAsync(devicesPath, ct));
        Assert.Equal(availableBefore, await pc.GetStringAsync("/internal/devices", ct));

        using var revocation = await pc.PostAsJsonAsync("/internal/revoke", new RevokeRequest(paired.DeviceId), ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.OK, revocation.StatusCode);
        var revokedChallenge = Guid.NewGuid().ToString("D");
        var revokedProof = await RequestProof(revokedChallenge);
        Assert.Matches("^[0-9a-f]{64}$", revokedProof);
        Assert.NotEqual(ExpectedProof(configuredOrigin, revokedChallenge), revokedProof);
    }
}
