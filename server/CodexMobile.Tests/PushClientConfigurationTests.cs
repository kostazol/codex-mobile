using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

public sealed class PushClientConfigurationTests
{
    private const string Route = "/v1/push/client-config";
    private const string Relay = "https://synthetic-relay.invalid";
    private const string OtherRelay = "https://different-relay.invalid";
    private const string Sidecar = "push-client.json";
    private const string State = "push-v1.json";
    private static readonly PushFirebaseConfig Firebase =
        new("1:1234567890:android:abc123", "A-synthetic-firebase-client-key", "synthetic-project", "1234567890");

    private static byte[] Configuration(string origin) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        schema = 1,
        relayOrigin = origin,
        firebaseApplicationId = Firebase.ApplicationId,
        firebaseApiKey = Firebase.ApiKey,
        firebaseProjectId = Firebase.ProjectId,
        firebaseSenderId = Firebase.SenderId,
    }, ApiJson.Wire);

    private static async Task<JsonElement> ClientConfiguration(HttpClient client, CancellationToken ct)
    {
        using var response = await client.GetAsync(Route, ct);
        response.EnsureSuccessStatusCode();
        Assert.True(response.Headers.CacheControl?.NoStore);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiJson.Wire, ct);
    }

    private static async Task AssertUnavailable(HttpClient client, CancellationToken ct)
    {
        using var response = await client.GetAsync(Route, ct);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var failure = await response.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct);
        Assert.Equal("push_client_config_unavailable", failure?.Error);
        Assert.Equal("The PC notification settings are unavailable.", failure?.Message);
    }

    [Fact(Timeout = 30000)]
    public async Task LegacyRelayProvidesOnlyClientFieldsToPairedDevices()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new ServerFixture { PushRelay = Relay };
        server.UseRealHttp();
        using var anonymous = server.CreateClient();
        using var pc = server.Pc();
        var (phone, _) = await server.Phone();
        using var client = phone;
        var documents = server.Services.GetRequiredService<IPrivateDocuments>();
        byte[] settings = [0xEF, 0xBB, 0xBF, .. Configuration(Relay + "/")];
        await documents.WriteAsync(Sidecar, settings, ct);

        using var denied = await anonymous.GetAsync(Route, ct);
        using var pcDenied = await pc.GetAsync(Route, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, pcDenied.StatusCode);

        var body = await ClientConfiguration(client, ct);
        Assert.Equal(new[] { "firebase" }, body.EnumerateObject().Select(field => field.Name));
        var firebase = body.GetProperty("firebase");
        Assert.Equal(new[] { "apiKey", "applicationId", "projectId", "senderId" },
            firebase.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));
        Assert.Equal(Firebase, firebase.Deserialize<PushFirebaseConfig>(ApiJson.Wire));
    }

    [Fact(Timeout = 30000)]
    public async Task MissingOrStagedSettingsKeepDirectAccessUntilBridgeRestarts()
    {
        var ct = TestContext.Current.CancellationToken;
        using var home = new TestDirectory();
        var statePath = Path.Combine(home.Root, "state");
        DeviceSession session;
        await using (var neutral = new ServerFixture { StateDirectory = statePath })
        {
            neutral.UseRealHttp();
            var (phone, paired) = await neutral.Phone();
            using var client = phone;
            session = paired;
            Assert.False(session.Capabilities.Push);
            Assert.Equal(JsonValueKind.Null, (await ClientConfiguration(client, ct)).GetProperty("firebase").ValueKind);
            var documents = neutral.Services.GetRequiredService<IPrivateDocuments>();
            await documents.WriteAsync(Sidecar, Configuration(Relay), ct);
            await AssertUnavailable(client, ct);
            using var direct = await client.GetAsync("/v1/session", ct);
            direct.EnsureSuccessStatusCode();
            Assert.Null(await documents.ReadAsync(State, 16 * 1024, ct));
        }

        await using var configured = new ServerFixture { StateDirectory = statePath };
        configured.UseRealHttp();
        using var existing = configured.CreateClient();
        existing.DefaultRequestHeaders.Authorization = new("Bearer", session.AccessToken);
        var identity = await existing.GetFromJsonAsync<Identity>("/v1/session", ApiJson.Wire, ct);
        Assert.True(identity!.Capabilities.Push);
        Assert.Equal(session.ServerId, identity.ServerId);
        Assert.Equal(Firebase, (await ClientConfiguration(existing, ct)).GetProperty("firebase").Deserialize<PushFirebaseConfig>(ApiJson.Wire));
        using var push = await existing.GetAsync("/v1/push", ct);
        push.EnsureSuccessStatusCode();
        using var pc = configured.Pc();
        var inspected = await pc.GetFromJsonAsync<JsonElement>("/internal/push", ApiJson.Wire, ct);
        Assert.True(inspected.GetProperty("configured").GetBoolean());
    }

    [Fact(Timeout = 30000)]
    public async Task SidecarRelayChangeKeepsOriginalStateAndDirectAccess()
    {
        var ct = TestContext.Current.CancellationToken;
        using var home = new TestDirectory();
        var statePath = Path.Combine(home.Root, "state");
        DeviceSession session;
        byte[] original;
        await using (var first = new ServerFixture { StateDirectory = statePath, PushRelay = Relay })
        {
            first.UseRealHttp();
            var (phone, paired) = await first.Phone();
            using var client = phone;
            session = paired;
            var documents = first.Services.GetRequiredService<IPrivateDocuments>();
            original = (await documents.ReadAsync(State, 16 * 1024, ct))!;
            await documents.WriteAsync(Sidecar, Configuration(Relay + "/"), ct);
        }
        await using (var same = new ServerFixture { StateDirectory = statePath })
        {
            same.UseRealHttp();
            using var client = same.CreateClient();
            client.DefaultRequestHeaders.Authorization = new("Bearer", session.AccessToken);
            Assert.Equal(Firebase, (await ClientConfiguration(client, ct)).GetProperty("firebase").Deserialize<PushFirebaseConfig>(ApiJson.Wire));
            var documents = same.Services.GetRequiredService<IPrivateDocuments>();
            Assert.Equal(original, await documents.ReadAsync(State, 16 * 1024, ct));
            await documents.WriteAsync(Sidecar, Configuration(OtherRelay), ct);
        }
        await using var different = new ServerFixture { StateDirectory = statePath };
        different.UseRealHttp();
        using var retained = different.CreateClient();
        retained.DefaultRequestHeaders.Authorization = new("Bearer", session.AccessToken);
        var identity = await retained.GetFromJsonAsync<Identity>("/v1/session", ApiJson.Wire, ct);
        Assert.False(identity!.Capabilities.Push);
        await AssertUnavailable(retained, ct);
        Assert.Equal(original, await different.Services.GetRequiredService<IPrivateDocuments>().ReadAsync(State, 16 * 1024, ct));
    }

    [Fact(Timeout = 30000)]
    public async Task InvalidSidecarDoesNotChangeAnExistingRelayOrExposeItsContents()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new ServerFixture { PushRelay = Relay };
        server.UseRealHttp();
        var (phone, _) = await server.Phone();
        using var client = phone;
        var documents = server.Services.GetRequiredService<IPrivateDocuments>();
        var originalState = await documents.ReadAsync(State, 16 * 1024, ct);
        byte[][] malformed =
        [
            Configuration(OtherRelay),
            Configuration("http://synthetic-relay.invalid"),
            Configuration(Relay + "/path"),
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Configuration(Relay)).Replace("\"schema\":1", "\"schema\":1,\"schema\":1", StringComparison.Ordinal)),
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Configuration(Relay)).Replace("\"schema\":1", "\"schema\":1,\"secret\":\"must-not-be-published\"", StringComparison.Ordinal)),
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Configuration(Relay)).Replace(Firebase.SenderId + "\"}", "111\"}", StringComparison.Ordinal)),
            new byte[16 * 1024 + 1],
        ];
        foreach (var bytes in malformed)
        {
            await documents.WriteAsync(Sidecar, bytes, ct);
            await AssertUnavailable(client, ct);
        }

        var push = await client.GetFromJsonAsync<PushStatus>("/v1/push", ApiJson.Wire, ct);
        Assert.True(push!.Configured);
        Assert.Equal(originalState, await documents.ReadAsync(State, 16 * 1024, ct));
    }
}
