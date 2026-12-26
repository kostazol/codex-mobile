using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;
using CodexMobile.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class FixtureSource : ICodexSource
{
    public bool Uploads { get; set; }
    public string Epoch { get; set; } = "synthetic-source";
    public bool Available { get; set; } = true;
    public bool ChangeOnNextRead { get; set; }
    public Capabilities Capabilities => new() { Commands = true, Attachments = Uploads };
    public SourceHealth Health => new(Available ? "ready" : "waiting", Available ? null : "codex_unavailable");
    public Task<string> IdentityAsync(CancellationToken cancellationToken)
    {
        if (!Available) throw new ApiFault(503, "codex_unavailable", "Synthetic source unavailable.", true);
        var result = Epoch;
        if (ChangeOnNextRead) { Epoch = "changed-source"; ChangeOnNextRead = false; }
        return Task.FromResult(result);
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FixturePeer : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, continuation) =>
        {
            context.Connection.RemoteIpAddress = context.Request.Headers.ContainsKey("x-fixture-remote") ? IPAddress.Parse("192.0.2.1") : IPAddress.Loopback;
            context.Connection.LocalIpAddress = context.Request.Headers.ContainsKey("x-fixture-lan") ? IPAddress.Parse("192.0.2.11") : IPAddress.Loopback;
            return continuation(context);
        });
        next(app);
    };
}

internal sealed class ServerFixture : WebApplicationFactory<Program>
{
    private readonly TestDirectory directory = new();
    public FixtureSource Source { get; } = new();
    public ICodexSource? OverrideSource { get; init; }
    public Func<IServiceProvider, ICodexSource>? SourceFactory { get; init; }
    public Action<IServiceCollection>? ConfigureServices { get; init; }
    public string? StateDirectory { get; init; }
    public bool Maintenance { get; init; }
    public string? PushRelay { get; init; }
    public MobileListenerOptions? MobileListener { get; init; }
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, config) =>
        {
            var values = new Dictionary<string, string?>
            {
            ["Bff:StateDirectory"] = StateDirectory ?? Path.Combine(directory.Root, "state"), ["Bff:Port"] = "17900",
            ["Bff:Maintenance"] = Maintenance ? "true" : "false",
            ["Bff:PushRelay"] = PushRelay,
            ["Bff:ProtectedStateDirectories:0"] = Path.Combine(directory.Root, "production"),
            ["Bff:ProtectedStateDirectories:1"] = Path.Combine(directory.Root, "tray")
            };
            if (MobileListener is { } mobile)
            {
                values["Bff:MobileListener:Address"] = mobile.Address;
                for (var index = 0; index < mobile.AllowedPeers.Length; index++) values["Bff:MobileListener:AllowedPeers:" + index] = mobile.AllowedPeers[index];
            }
            config.AddInMemoryCollection(values);
        });
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<ICodexSource>(); services.AddSingleton<ICodexSource>(provider => SourceFactory?.Invoke(provider) ?? OverrideSource ?? Source);
            services.AddSingleton<IStartupFilter, FixturePeer>();
            ConfigureServices?.Invoke(services);
        });
        // WebApplicationFactory needs a content root but does not need a real
        // Codex, a socket, production configuration or a source-tree secret.
        builder.UseContentRoot(AppContext.BaseDirectory);
    }
    // The callback overload keeps PreferHostingUrls off; the application URL
    // must not overwrite a factory's requested dynamic port before host start.
    public void UseRealHttp() => UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
    public HttpClient Pc()
    {
        var client = CreateClient(); client.DefaultRequestHeaders.Add("x-pc-admin", Services.GetRequiredService<ServerLifetime>().AdminToken); return client;
    }
    public async Task<(HttpClient Client, DeviceSession Session)> Phone()
    {
        using var pc = Pc(); var issued = await pc.PostAsync("/internal/pair", null, cancellationToken: TestContext.Current.CancellationToken); issued.EnsureSuccessStatusCode();
        var enrollment = (await issued.Content.ReadFromJsonAsync<Enrollment>(cancellationToken: TestContext.Current.CancellationToken))!;
        var client = CreateClient();
        var pair = await client.PostAsJsonAsync("/v1/auth/pair", new PairRequest(enrollment.Secret, "Fixture phone", Guid.NewGuid().ToString()), cancellationToken: TestContext.Current.CancellationToken); pair.EnsureSuccessStatusCode();
        var session = (await pair.Content.ReadFromJsonAsync<DeviceSession>(cancellationToken: TestContext.Current.CancellationToken))!;
        client.DefaultRequestHeaders.Authorization = new("Bearer", session.AccessToken);
        return (client, session);
    }
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync(); directory.Dispose();
    }
}

// Each legacy HTTP vector creates an isolated host, pairs a phone and writes
// state. Keep dependent requests together, but report independent ranges
// separately so a slow machine does not spend one timeout on dozens of hosts.
public sealed class HttpFixtureBatches : TheoryData<int>
{
    private const int CountOfBatches = 4;

    public HttpFixtureBatches() : base(Enumerable.Range(0, CountOfBatches)) { }

    public static IEnumerable<JsonElement> Rows(JsonElement rows, int batch)
    {
        Assert.InRange(batch, 0, CountOfBatches - 1);
        var count = rows.GetArrayLength();
        var start = count * batch / CountOfBatches;
        var end = count * (batch + 1) / CountOfBatches;
        Assert.True(start < end);
        return rows.EnumerateArray().Skip(start).Take(end - start);
    }
}

public sealed class HttpTests
{
    [Fact]
    public void HttpFixtureBatchesCoverEveryRowOnceInOriginalOrder()
    {
        // Include evenly divisible sizes and every possible remainder.
        foreach (var count in new[] { 4, 5, 6, 7, 11, 15, 22, 30, 80, 83 })
        {
            var expected = Enumerable.Range(0, count).ToArray();
            var rows = JsonSerializer.SerializeToElement(expected);
            var actual = Enumerable.Range(0, 4)
                .SelectMany(batch => HttpFixtureBatches.Rows(rows, batch))
                .Select(row => row.GetInt32());
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public async Task HttpHostUsesPresenceAwareThreadProjectContracts()
    {
        await using var fixture = new ServerFixture(); using var client = fixture.CreateClient();
        var options = fixture.Services.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;
        var missing = new ThreadSummary("fixture", "Synthetic", 1, "idle", false, null);
        using var absent = JsonDocument.Parse(JsonSerializer.Serialize(missing, options));
        Assert.False(absent.RootElement.TryGetProperty("projectId", out _));
        using var explicitNull = JsonDocument.Parse(JsonSerializer.Serialize(missing with { ProjectId = null }, options));
        Assert.Equal(JsonValueKind.Null, explicitNull.RootElement.GetProperty("projectId").ValueKind);
        using var assigned = JsonDocument.Parse(JsonSerializer.Serialize(missing with { ProjectId = "fixture-project" }, options));
        Assert.Equal("fixture-project", assigned.RootElement.GetProperty("projectId").GetString());
    }

    [Fact]
    public async Task HttpPairRefreshAndLogoutKeepTheVersionedContract()
    {
        await using var fixture = new ServerFixture(); var (phone, session) = await fixture.Phone(); using var client = phone;
        var identity = await client.GetAsync("/v1/session", cancellationToken: TestContext.Current.CancellationToken); identity.EnsureSuccessStatusCode();
        Assert.Equal("no-store", identity.Headers.CacheControl?.ToString()); Assert.Equal("nosniff", identity.Headers.GetValues("x-content-type-options").Single());
        var body = (await identity.Content.ReadFromJsonAsync<Identity>(cancellationToken: TestContext.Current.CancellationToken))!; Assert.Equal(session.ServerId, body.ServerId); Assert.True(body.Capabilities.Commands);
        var request = new RefreshRequest(session.RefreshToken, Guid.NewGuid().ToString());
        var refreshed = await client.PostAsJsonAsync("/v1/auth/refresh", request, cancellationToken: TestContext.Current.CancellationToken); refreshed.EnsureSuccessStatusCode();
        var next = (await refreshed.Content.ReadFromJsonAsync<DeviceSession>(cancellationToken: TestContext.Current.CancellationToken))!; Assert.Equal(session.RefreshToken, next.RefreshToken);
        client.DefaultRequestHeaders.Authorization = new("Bearer", next.AccessToken);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/v1/auth/logout", null, cancellationToken: TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/v1/session", cancellationToken: TestContext.Current.CancellationToken)).StatusCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"refreshToken\":null,\"operationId\":\"00000000-0000-4000-8000-000000000001\"}")]
    [InlineData("{\"refreshToken\":\"synthetic-long-enough-token\",\"operationId\":\"wrong\"}")]
    [InlineData("{\"refreshToken\":\"synthetic-long-enough-token\",\"operationId\":\"00000000-0000-4000-8000-000000000001\",\"extra\":1}")]
    [InlineData("{\"refreshToken\":\"synthetic-long-enough-token\",\"refreshToken\":\"duplicate\",\"operationId\":\"00000000-0000-4000-8000-000000000001\"}")]
    public async Task InvalidBodiesAreRejectedWithoutLeakingFields(string body)
    {
        await using var fixture = new ServerFixture(); using var client = fixture.CreateClient();
        var response = await client.PostAsync("/v1/auth/refresh", new StringContent(body, Encoding.UTF8, "application/json"), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(new ApiError("invalid_request", "Check the request fields.", false), await response.Content.ReadFromJsonAsync<ApiError>(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UnknownRoutesAndPrivateHostOperationsRequireTheirOwnAuthority()
    {
        await using var fixture = new ServerFixture(); using var anonymous = fixture.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/healthz", cancellationToken: TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/unmapped", cancellationToken: TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/internal/devices", cancellationToken: TestContext.Current.CancellationToken)).StatusCode);
        var (phone, _) = await fixture.Phone(); using var device = phone;
        Assert.Equal(HttpStatusCode.Unauthorized, (await device.GetAsync("/internal/devices", cancellationToken: TestContext.Current.CancellationToken)).StatusCode);
        using var pc = fixture.Pc(); pc.DefaultRequestHeaders.Add("x-fixture-remote", "1");
        Assert.Equal(HttpStatusCode.Unauthorized, (await pc.GetAsync("/internal/devices", cancellationToken: TestContext.Current.CancellationToken)).StatusCode);
        pc.DefaultRequestHeaders.Remove("x-fixture-remote");
        Assert.Equal(HttpStatusCode.OK, (await pc.GetAsync("/internal/devices", cancellationToken: TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await pc.GetAsync("/internal/readiness", cancellationToken: TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task ColdSourceFailureDoesNotBlockPrivateRecoveryOrErasePermanentPhoneKey()
    {
        await using var fixture = new ServerFixture(); var (phone, session) = await fixture.Phone(); using var client = phone;
        fixture.Source.Available = false;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/v1/session", cancellationToken: TestContext.Current.CancellationToken)).StatusCode);
        using var pc = fixture.Pc(); Assert.Equal(HttpStatusCode.OK, (await pc.GetAsync("/internal/devices", cancellationToken: TestContext.Current.CancellationToken)).StatusCode);
        fixture.Source.Available = true; fixture.Source.Epoch = "new-account-and-workspace";
        var response = await client.GetAsync("/v1/session", cancellationToken: TestContext.Current.CancellationToken); response.EnsureSuccessStatusCode();
        var identity = (await response.Content.ReadFromJsonAsync<Identity>(cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal(session.ServerId, identity.ServerId); Assert.Equal(session.AccountEpoch, identity.AccountEpoch);
    }

    [Fact]
    public async Task SourceChangeBeforeSerializationSuppressesStaleSuccess()
    {
        await using var fixture = new ServerFixture(); var (phone, _) = await fixture.Phone(); using var client = phone;
        fixture.Source.ChangeOnNextRead = true;
        var result = await client.GetAsync("/v1/session", cancellationToken: TestContext.Current.CancellationToken); Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
        Assert.Equal("source_changed", (await result.Content.ReadFromJsonAsync<ApiError>(cancellationToken: TestContext.Current.CancellationToken))!.Error);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/v1/session", cancellationToken: TestContext.Current.CancellationToken)).StatusCode);
    }
}
