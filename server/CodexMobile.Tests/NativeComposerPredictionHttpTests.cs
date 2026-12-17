using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Composer;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeComposerPredictionHttpTests
{
    private const string Route = "/v1/threads/fixture/composer/prediction";

    [Fact(Timeout = 30000)]
    public async Task CompletedTurnSamplesOnceOverAuthenticatedHttpAndDropsStaleResults()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        var latest = "turn-1";
        var samples = Channel.CreateUnbounded<(FixtureRpcTransport Stream, JsonElement Request)>();
        native.ExtraSend = (stream, request) =>
        {
            switch (Method(request))
            {
                case "thread/turns/list":
                    stream.Reply(request, new { data = new[] { new { id = latest, status = "completed" } } });
                    break;
                case "thread/sample":
                    samples.Writer.TryWrite((stream, request));
                    break;
                default:
                    throw new InvalidOperationException("Unexpected composer prediction operation.");
            }
        };
        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock,
            composerPredictions: new NativeComposerPredictions(native.Context, native.Clock));
        await using var server = new ServerFixture { OverrideSource = source };
        server.UseRealHttp();

        using var anonymous = server.CreateClient();
        using var denied = await anonymous.PostAsJsonAsync(Route, new { turnId = latest }, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Empty(native.Requests);

        var (phone, session) = await server.Phone();
        using var client = phone;
        Assert.True(session.Capabilities.ComposerPredictions);
        using var invalid = await client.PostAsJsonAsync(Route, new { turnId = "invalid.turn" }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var first = Predict(client, latest, ct);
        var sample = await samples.Reader.ReadAsync(ct);
        var repeated = Predict(client, latest, ct);
        var request = sample.Request.GetProperty("params");
        Assert.Equal("fixture", request.GetProperty("threadId").GetString());
        Assert.Equal(latest, request.GetProperty("expectedTurnId").GetString());
        Assert.True(request.GetProperty("disableMcp").GetBoolean());
        Assert.False(request.GetProperty("allowInProgressTurn").GetBoolean());
        Assert.False(request.GetProperty("stream").GetBoolean());
        Assert.Equal("low", request.GetProperty("effort").GetString());
        sample.Stream.Reply(sample.Request, new { sourceTurnId = latest, text = "  Check the results.  " });

        var expected = new ComposerPrediction(latest, "Check the results.");
        Assert.Equal(expected, await first);
        Assert.Equal(expected, await repeated);
        Assert.Single(native.Requests, request => Method(request) == "thread/sample");

        latest = "turn-2";
        var held = Predict(client, latest, ct);
        var lateSample = await samples.Reader.ReadAsync(ct);
        latest = "turn-3";
        lateSample.Stream.Reply(lateSample.Request, new { sourceTurnId = "turn-2", text = "Stale response." });
        Assert.Equal(new ComposerPrediction("turn-2", null), await held);
        Assert.Equal(new ComposerPrediction("turn-1", null), await Predict(client, "turn-1", ct));
        Assert.Equal(2, native.Requests.Count(request => Method(request) == "thread/sample"));
        Assert.All(native.Requests, recorded => Assert.Contains(Method(recorded),
            new[] { "initialize", "initialized", "account/read", "thread/read", "thread/turns/list", "thread/sample" }));
    }

    [Fact(Timeout = 30000)]
    public async Task IneligibleOrUnavailableTurnDoesNotExposeAComposerPrediction()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        var status = "completed";
        native.ExtraSend = (stream, request) =>
        {
            if (Method(request) == "thread/turns/list")
                stream.Reply(request, new { data = new[] { new { id = "turn", status } } });
            else if (Method(request) == "thread/sample")
                stream.Error(request, -32601, "Experimental sampling is unavailable.");
            else
                throw new InvalidOperationException("Unexpected composer prediction operation.");
        };
        await using var source = new NativeCodexSource(native.Context, native.Observations, native.Clock,
            composerPredictions: new NativeComposerPredictions(native.Context, native.Clock));
        await using var server = new ServerFixture { OverrideSource = source };
        server.UseRealHttp();
        using var phone = (await server.Phone()).Client;
        var empty = new ComposerPrediction("turn", null);

        foreach (var runtime in new[] { "active", "notLoaded" })
        {
            native.Thread = ThreadWithStatus(runtime);
            Assert.Equal(empty, await Predict(phone, empty.TurnId, ct));
        }
        native.Thread = ThreadWithStatus("idle");
        status = "interrupted";
        Assert.Equal(empty, await Predict(phone, empty.TurnId, ct));
        Assert.DoesNotContain(native.Requests, request => Method(request) == "thread/sample");

        status = "completed";
        Assert.Equal(empty, await Predict(phone, empty.TurnId, ct));
        Assert.Equal(empty, await Predict(phone, empty.TurnId, ct));
        Assert.Single(native.Requests, request => Method(request) == "thread/sample");
    }

    private static JsonElement ThreadWithStatus(string runtime) =>
        JsonSerializer.SerializeToElement(new { id = "fixture", status = new { type = runtime } });

    private static string? Method(JsonElement request) => request.GetProperty("method").GetString();

    private static async Task<ComposerPrediction?> Predict(HttpClient client, string turnId, CancellationToken ct)
    {
        using var response = await client.PostAsJsonAsync(Route, new { turnId }, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ComposerPrediction>(ApiJson.Wire, ct);
    }
}
