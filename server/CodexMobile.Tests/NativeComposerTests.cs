using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Composer;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeComposerTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for actual legacy composer fixtures.");
    private static JsonElement Field(JsonElement source, string key) => source.TryGetProperty(key, out var value) ? value : default;
    private static void Same(JsonElement expected, object actual, int? vector = null)
    {
        using var document = JsonDocument.Parse(NativeJson.Serialize(actual));
        var left = LegacyJson.Stringify(expected); var right = LegacyJson.Stringify(document.RootElement);
        Assert.True(left == right, $"Composer vector {vector}: expected {left[..Math.Min(400, left.Length)]}; actual {right[..Math.Min(400, right.Length)]}");
    }
    private sealed class CatalogPeer : IAsyncDisposable
    {
        public NativeSourcePeer Native { get; } = new();
        public NativeComposerCatalog Catalog { get; }
        public JsonElement Models = JsonSerializer.SerializeToElement(new { data = new[] { new { model = "model", supportedReasoningEfforts = new[] { new { reasoningEffort = "low" } } } } });
        public JsonElement Plugins = JsonSerializer.SerializeToElement(new { marketplaces = new[] { new { plugins = new[] { new { id = "plugin", name = "Plugin", installed = true, enabled = true } } } } });
        public bool ModelsFail, PluginsFail, Hold;
        public Action? BeforeModelReply;
        public Channel<(FixtureRpcTransport Stream, JsonElement Request)> Held { get; } = Channel.CreateUnbounded<(FixtureRpcTransport, JsonElement)>();
        public CatalogPeer()
        {
            Catalog = new(Native.Context, Native.Clock);
            Native.ExtraSend = (stream, request) =>
            {
                var method = request.GetProperty("method").GetString(); Assert.Contains(method, new[] { "model/list", "plugin/installed" });
                if (Hold) { Held.Writer.TryWrite((stream, request)); return; }
                if (method == "model/list") BeforeModelReply?.Invoke();
                if (method == "model/list" ? ModelsFail : PluginsFail) stream.Error(request, -32000, "Synthetic catalog outage");
                else stream.Reply(request, method == "model/list" ? Models : Plugins);
            };
        }
        public int Count(string method) => Native.Requests.Count(row => row.GetProperty("method").GetString() == method);
        public async ValueTask DisposeAsync() { await Catalog.DisposeAsync(); await Native.DisposeAsync(); }
    }
    [Fact]
    public async Task PermissionObservationAndExplicitOverridesMatchActualLegacyPolicies()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "composer-permission-cases.json"), ct));
        Assert.True(fixtures.RootElement.GetArrayLength() >= 500);
        var index = 0;
        foreach (var row in fixtures.RootElement.EnumerateArray())
        {
            if (Field(row, "oversizedLatest").ValueKind == JsonValueKind.True) { index++; continue; } // Separately asserted fail-closed deviation below.
            var current = Field(row, "current"); var latest = Field(row, "latest"); var requirements = Field(row, "requirements");
            Same(row.GetProperty("expected"), NativePermissions.Observe(current, latest, requirements), index++);
            foreach (var expected in row.GetProperty("overrides").EnumerateArray())
            {
                var preset = expected.GetProperty("preset").GetString()!;
                if (expected.TryGetProperty("error", out var failure))
                {
                    var error = Assert.Throws<ApiFault>(() => NativePermissions.Overrides(preset, Field(row, "cwd"), current, latest, requirements));
                    Assert.Equal(failure.GetProperty("code").GetString(), error.Code); Assert.Equal(failure.GetProperty("status").GetInt32(), error.Status); Assert.Equal(failure.GetProperty("message").GetString(), error.Message);
                }
                else Same(expected.GetProperty("value"), NativePermissions.Overrides(preset, Field(row, "cwd"), current, latest, requirements));
            }
        }
    }
    [Fact]
    public async Task OversizedLatestPermissionCannotReuseAnOlderPresetOrGrantAnyOverride()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "composer-permission-cases.json"), ct));
        var rows = fixtures.RootElement.EnumerateArray().Where(row => Field(row, "oversizedLatest").ValueKind == JsonValueKind.True).ToArray(); Assert.True(rows.Length >= 50);
        Assert.Contains(rows, row => row.GetProperty("expected").GetProperty("known").GetBoolean()); // Prove the legacy sentinel hole is exercised.
        Assert.Contains(rows, row => row.GetProperty("overrides").EnumerateArray().Any(value => value.TryGetProperty("value", out _)));
        foreach (var row in rows)
        {
            var current = Field(row, "current"); var latest = Field(row, "latest"); var requirements = Field(row, "requirements");
            var observed = NativePermissions.Observe(current, latest, requirements); Assert.False(observed.Known); Assert.Null(observed.Current); Assert.False(observed.CanSelect);
            foreach (var preset in new[] { "default", "auto-review", "read-only", "full-access" })
            {
                var error = Assert.Throws<ApiFault>(() => NativePermissions.Overrides(preset, Field(row, "cwd"), current, latest, requirements));
                Assert.Equal(409, error.Status); Assert.Equal("permission_unavailable", error.Code);
            }
        }
    }
    [Fact]
    public async Task NativeModelAndPluginCatalogMatchesActualLegacyOutputAndReadContract()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixtures = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "composer-catalog-cases.json"), ct));
        Assert.Equal(25, fixtures.RootElement.GetArrayLength());
        foreach (var row in fixtures.RootElement.EnumerateArray())
        {
            await using var peer = new CatalogPeer { Models = row.GetProperty("models"), Plugins = row.GetProperty("plugins") };
            var epoch = await peer.Native.Context.IdentityAsync(ct);
            if (row.TryGetProperty("error", out _))
            {
                var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Catalog.ReadAsync(epoch, ct)); Assert.Equal(502, error.Status); Assert.Equal("composer_source_invalid", error.Code);
            }
            else
            {
                var page = await peer.Catalog.ReadAsync(epoch, ct); Same(row.GetProperty("expected"), page);
                Assert.DoesNotContain("PRIVATE_NOT_PROJECTED", System.Text.Encoding.UTF8.GetString(NativeJson.Serialize(page)), StringComparison.Ordinal);
            }
            var calls = peer.Native.Requests.Where(request => request.GetProperty("method").GetString() is "model/list" or "plugin/installed").Select(request => new { method = request.GetProperty("method"), @params = request.GetProperty("params") }).ToArray();
            Same(row.GetProperty("calls"), calls);
            if (row.TryGetProperty("error", out _))
            {
                peer.Models = JsonSerializer.SerializeToElement(new { data = new[] { new { model = "recovered" } } });
                var recovered = await peer.Catalog.ReadAsync(epoch, ct); Assert.Equal("recovered", Assert.Single(recovered.Models).Id);
                Assert.Equal(2, peer.Count("model/list")); Assert.Equal(2, peer.Count("plugin/installed"));
            }
        }
    }
    [Fact]
    public async Task ComposerCatalogCoalescesReadersAndKeepsOwnedWorkAfterCallerCancellation()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new CatalogPeer { Hold = true };
        var epoch = await peer.Native.Context.IdentityAsync(ct); using var cancellation = new CancellationTokenSource();
        var first = peer.Catalog.ReadAsync(epoch, cancellation.Token); var heldOne = await peer.Held.Reader.ReadAsync(ct); var heldTwo = await peer.Held.Reader.ReadAsync(ct);
        var second = peer.Catalog.ReadAsync(epoch, ct); cancellation.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        foreach (var held in new[] { heldOne, heldTwo }) held.Stream.Reply(held.Request, held.Request.GetProperty("method").GetString() == "model/list" ? peer.Models : peer.Plugins);
        var result = await second; Assert.True(result.PluginsAvailable); Assert.Single(result.Models); Assert.Single(result.Plugins);
        Assert.Equal(1, peer.Count("model/list")); Assert.Equal(1, peer.Count("plugin/installed"));
        // Mutable DTO arrays are caller owned; a caller cannot corrupt the next reading.
        result.Models[0] = result.Models[0] with { Id = "corrupted" }; result.Plugins[0] = result.Plugins[0] with { Label = "corrupted" };
        var next = await peer.Catalog.ReadAsync(epoch, ct); Assert.Equal("model", next.Models[0].Id); Assert.Equal("Plugin", next.Plugins[0].Label);
        Assert.Equal(1, peer.Count("model/list")); Assert.Equal(1, peer.Count("plugin/installed"));
    }
    [Fact]
    public async Task FailedPluginCatalogRetriesIndependentlyWithoutErasingModelsOrInventingAvailability()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new CatalogPeer { PluginsFail = true };
        var epoch = await peer.Native.Context.IdentityAsync(ct); var first = await peer.Catalog.ReadAsync(epoch, ct);
        Assert.False(first.PluginsAvailable); Assert.Empty(first.Plugins); Assert.Single(first.Models); Assert.NotNull(first.PluginsUnavailableReason);
        peer.PluginsFail = false; peer.Native.Clock.Now = peer.Native.Clock.Now.AddMilliseconds(4999);
        Assert.False((await peer.Catalog.ReadAsync(epoch, ct)).PluginsAvailable); Assert.Equal(1, peer.Count("plugin/installed"));
        peer.Native.Clock.Now = peer.Native.Clock.Now.AddMilliseconds(1); var recovered = await peer.Catalog.ReadAsync(epoch, ct);
        Assert.True(recovered.PluginsAvailable); Assert.Null(recovered.PluginsUnavailableReason); Assert.Single(recovered.Plugins); Assert.Equal(1, peer.Count("model/list")); Assert.Equal(2, peer.Count("plugin/installed"));
        peer.Native.Clock.Now = peer.Native.Clock.Now.AddSeconds(55); await peer.Catalog.ReadAsync(epoch, ct);
        Assert.Equal(2, peer.Count("model/list")); Assert.Equal(2, peer.Count("plugin/installed"));
        peer.Native.Clock.Now = peer.Native.Clock.Now.AddSeconds(5); await peer.Catalog.ReadAsync(epoch, ct);
        Assert.Equal(2, peer.Count("model/list")); Assert.Equal(3, peer.Count("plugin/installed"));
    }
    [Fact]
    public async Task FailedModelCatalogCannotPublishACompleteCacheOrPoisonTheNextReading()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new CatalogPeer { ModelsFail = true };
        var epoch = await peer.Native.Context.IdentityAsync(ct); await Assert.ThrowsAsync<ApiFault>(() => peer.Catalog.ReadAsync(epoch, ct));
        peer.ModelsFail = false; var page = await peer.Catalog.ReadAsync(epoch, ct); Assert.Single(page.Models); Assert.True(page.PluginsAvailable);
        Assert.Equal(2, peer.Count("model/list")); Assert.Equal(2, peer.Count("plugin/installed"));
    }
    [Fact]
    public async Task ComposerCatalogRevalidatesAccountAndNeverReusesAFormerIncarnation()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new CatalogPeer();
        var epoch = await peer.Native.Context.IdentityAsync(ct); await peer.Catalog.ReadAsync(epoch, ct);
        peer.Native.AccountId = "workspace-two"; var other = await peer.Native.Context.IdentityAsync(ct); Assert.NotEqual(epoch, other);
        await peer.Catalog.ReadAsync(other, ct); Assert.Equal(2, peer.Count("model/list")); Assert.Equal(2, peer.Count("plugin/installed"));
        peer.Native.Clock.Now = peer.Native.Clock.Now.AddMinutes(1); peer.BeforeModelReply = () => peer.Native.AccountId = "workspace-three";
        var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Catalog.ReadAsync(other, ct)); Assert.Equal("source_changed", error.Code);
        peer.BeforeModelReply = null; var third = await peer.Native.Context.IdentityAsync(ct); await peer.Catalog.ReadAsync(third, ct);
        Assert.Equal(4, peer.Count("model/list")); Assert.Equal(4, peer.Count("plugin/installed"));
        // Same account/epoch after reconnect is still a different native incarnation.
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.Native.Rpc.Disconnected += () => disconnected.TrySetResult(); peer.Native.Stream.Disconnect();
        await disconnected.Task.WaitAsync(ct); Assert.False(peer.Native.Rpc.CaptureState().Available);
        var waiting = await Assert.ThrowsAsync<ApiFault>(() => peer.Native.Context.IdentityAsync(ct)); Assert.Equal("codex_unavailable", waiting.Code);
        Assert.Equal(4, peer.Count("model/list")); Assert.Equal(4, peer.Count("plugin/installed"));
        // First reconnect admission is 750ms plus at most 250ms jitter; advance the
        // controlled monotonic clock, without bypassing or sleeping through backoff.
        peer.Native.Clock.Now = peer.Native.Clock.Now.AddSeconds(1);
        Assert.Equal(third, await peer.Native.Context.IdentityAsync(ct));
        await peer.Catalog.ReadAsync(third, ct); Assert.Equal(5, peer.Count("model/list")); Assert.Equal(5, peer.Count("plugin/installed"));
    }
    [Fact]
    public async Task ComposerCatalogBoundsAbandonedIncarnationsAndClosesAdmissionBeforeDrain()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new CatalogPeer { Hold = true }; var pending = new List<Task<ComposerCatalog>>();
        for (var index = 0; index < 4; index++)
        {
            peer.Native.AccountId = "workspace-" + index; var epoch = await peer.Native.Context.IdentityAsync(ct);
            pending.Add(peer.Catalog.ReadAsync(epoch, ct)); await peer.Held.Reader.ReadAsync(ct); await peer.Held.Reader.ReadAsync(ct);
        }
        peer.Native.AccountId = "workspace-fifth"; var last = await peer.Native.Context.IdentityAsync(ct);
        var busy = await Assert.ThrowsAsync<ApiFault>(() => peer.Catalog.ReadAsync(last, ct)); Assert.Equal("source_busy", busy.Code);
        Assert.Equal(4, peer.Count("model/list")); Assert.Equal(4, peer.Count("plugin/installed"));
        var drain = peer.Catalog.DisposeAsync().AsTask(); var closed = await Assert.ThrowsAsync<ApiFault>(() => peer.Catalog.ReadAsync(last, ct)); Assert.Equal("source_changed", closed.Code);
        foreach (var read in pending) await Assert.ThrowsAnyAsync<Exception>(() => read);
        await drain; await peer.Catalog.DisposeAsync();
    }
    [Fact]
    public async Task PermissionRequirementsAreAuditedReadOnlyAndGenerationScoped()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer();
        peer.ExtraSend = (stream, request) =>
        {
            Assert.Equal("configRequirements/read", request.GetProperty("method").GetString());
            Assert.Equal("{}", request.GetProperty("params").GetRawText());
            stream.Reply(request, new { requirements = (object?)null });
        };
        var epoch = await peer.Context.IdentityAsync(ct); var scope = peer.Context.Capture(epoch);
        var value = await peer.Context.ReadAsync(scope, "configRequirements/read", new { }, ct);
        Assert.Equal(JsonValueKind.Null, value.GetProperty("requirements").ValueKind);
        peer.AccountId = "workspace-two"; await peer.Context.IdentityAsync(ct);
        var error = await Assert.ThrowsAsync<CodexMobile.Core.ApiFault>(() => peer.Context.ReadAsync(scope, "configRequirements/read", new { }, ct));
        Assert.Equal("source_changed", error.Code);
        Assert.Single(peer.Requests, request => request.GetProperty("method").GetString() == "configRequirements/read");
        var managedFactory = new FixtureRpcFactory(); await using var managed = new NativeRpc(managedFactory, peer.Clock, NativeRpcMode.ManagedAccountReader);
        var forbidden = await Assert.ThrowsAsync<ApiFault>(() => managed.ReadAsync("configRequirements/read", new { }, ct));
        Assert.Equal("rpc_forbidden", forbidden.Code); Assert.Empty(managedFactory.Connections);
    }
}
