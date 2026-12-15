using System.Net;
using System.Net.Http.Json;
using CodexMobile.Contracts;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Composer;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NewComposerHttpTests
{
    [Theory(Timeout = 30000)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DraftCatalogRequiresPairingAndReadsHostChoicesWithoutOpeningAThread(bool requirementsAvailable)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer(_ => new CatalogObservations());
        native.ExtraSend = (stream, request) =>
        {
            switch (request.GetProperty("method").GetString())
            {
                case "model/list":
                    stream.Reply(request, new { data = new[] { new { model = "test-model", displayName = "Test model",
                        supportedReasoningEfforts = new[] { new { reasoningEffort = "low" } } } } });
                    break;
                case "plugin/installed":
                    stream.Reply(request, new { marketplaces = new[] { new { plugins = new[] { new { id = "test-plugin",
                        name = "Test plugin", installed = true, enabled = true } } } } });
                    break;
                case "configRequirements/read":
                    if (requirementsAvailable)
                        stream.Reply(request, new { requirements = new { allowedSandboxModes = new[] { "read-only" } } });
                    else
                        stream.Error(request, -32000, "Synthetic requirements outage");
                    break;
                default:
                    throw new InvalidOperationException("Unexpected native draft composer request.");
            }
        };
        var messages = new NativeMessages(native.Context, native.Observations, new NativeComposerCatalog(native.Context, native.Clock),
            new NativeSessionConnection(native.Context, native.Rpc, native.Observations));
        var source = new NativeCodexSource(native.Context, native.Observations, native.Clock, uploads: true, messages: messages);
        await using var fixture = new ServerFixture { OverrideSource = source };
        fixture.UseRealHttp();

        using var unpaired = fixture.CreateClient();
        using var refused = await unpaired.GetAsync("/v1/composer/new", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.DoesNotContain(native.Requests, request => request.GetProperty("method").GetString() == "model/list");

        var (phone, _) = await fixture.Phone();
        using var client = phone;
        using var response = await client.GetAsync("/v1/composer/new", ct);
        response.EnsureSuccessStatusCode();
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());

        var options = await response.Content.ReadFromJsonAsync<ComposerOptions>(ApiJson.Wire, ct);
        Assert.NotNull(options);
        Assert.Equal("test-model", Assert.Single(options.Models).Id);
        Assert.Equal("low", Assert.Single(options.Models[0].Efforts));
        Assert.Equal("test-plugin", Assert.Single(options.Plugins).Id);
        Assert.Null(options.SelectedModel);
        Assert.Null(options.SelectedEffort);
        Assert.Null(options.Permissions.Current);
        Assert.False(options.Speed.Known);
        Assert.False(options.CanStop);
        Assert.False(options.QueueOnly);
        Assert.Equal("chunks-v1", options.FileUpload?.Protocol);
        Assert.Equal(requirementsAvailable, options.Permissions.Known);
        Assert.Equal(requirementsAvailable, options.Permissions.CanSelect);
        Assert.Equal(requirementsAvailable ? new[] { "read-only" } : [], options.Permissions.Available);

        Assert.All(native.Requests, request => Assert.Contains(request.GetProperty("method").GetString(),
            new[] { "initialize", "initialized", "account/read", "model/list", "plugin/installed", "configRequirements/read" }));
    }
}
