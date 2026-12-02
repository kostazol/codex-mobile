using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Queues;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CodexMobile.Tests;

public sealed class PcQueueTests
{
    private static JsonElement Json(string value) { using var doc = JsonDocument.Parse(value, new JsonDocumentOptions { MaxDepth = 128 }); return doc.RootElement.Clone(); }
    private static void Same(JsonElement expected, JsonElement actual, string label) => Assert.True(JsonNode.DeepEquals(LegacyJson.Own(expected), LegacyJson.Own(actual)), label + ": expected " + LegacyJson.Stringify(expected) + "; actual " + LegacyJson.Stringify(actual));
    private static string FixturePath => Path.Combine(Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!, "pc-queue-cases.json");
    public static IEnumerable<object[]> Cases()
    {
        using var corpus = JsonDocument.Parse(File.ReadAllBytes(FixturePath)); Assert.True(corpus.RootElement.GetArrayLength() >= 35);
        return corpus.RootElement.EnumerateArray().Select(row => new object[] { row.GetProperty("name").GetString()! }).ToArray();
    }
    [Theory(Timeout = 30000)]
    [MemberData(nameof(Cases))]
    public async Task TrustedPcQueueHttpMatchesActualFastifyAuthorizationUnboundClaimsRichRecoveryAndOrderedReceipts(string caseName)
    {
        var ct = TestContext.Current.CancellationToken;
        using var corpus = JsonDocument.Parse(await File.ReadAllBytesAsync(FixturePath, ct), new JsonDocumentOptions { MaxDepth = 128 });
        Assert.True(corpus.RootElement.GetArrayLength() >= 35);
        foreach (var row in corpus.RootElement.EnumerateArray().Where(row => row.GetProperty("name").GetString() == caseName))
        {
            var config = row.GetProperty("config"); var name = row.GetProperty("name").GetString()!;
            var evidence = config.TryGetProperty("evidence", out var e) ? Enum.Parse<QueueEvidence>(e.GetString()!, true) : QueueEvidence.Unknown;
            var source = new ChatFixtureSource { Evidence = evidence, Error = config.TryGetProperty("error", out var fault) ? fault.GetString() == "refused" ? "refused" : "unknown" : null };
            var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("now").GetInt64()) };
            using var home = new TestDirectory(); var state = Path.Combine(home.Root, "state"); Directory.CreateDirectory(state);
            await File.WriteAllTextAsync(Path.Combine(state, "devices.json"), row.GetProperty("devices").GetRawText(), ct);
            await File.WriteAllTextAsync(Path.Combine(state, "queue-claims.json"), row.GetProperty("claims").GetRawText(), ct);
            await using var server = new ServerFixture { OverrideSource = source, StateDirectory = state, ConfigureServices = services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock); } };
            using var client = server.Pc();
            if (config.TryGetProperty("admin", out var admin)) { client.DefaultRequestHeaders.Remove("x-pc-admin"); if (admin.ValueKind != JsonValueKind.False) client.DefaultRequestHeaders.Add("x-pc-admin", "wrong"); }
            if (config.TryGetProperty("remote", out _)) client.DefaultRequestHeaders.Add("x-fixture-remote", "true");
            if (row.TryGetProperty("bearer", out var bearer)) client.DefaultRequestHeaders.Authorization = new("Bearer", bearer.GetString()!);
            var restore = config.TryGetProperty("restore", out _); var url = "/internal/queue/" + (restore ? "restore" : "reconcile");
            async Task<HttpResponseMessage> Post() => await client.PostAsync(url, new StringContent(row.GetProperty("raw").GetString()!, Encoding.UTF8, "application/json"), ct);
            var documents = server.Services.GetRequiredService<IPrivateDocuments>();
            var coercedThread = config.TryGetProperty("body", out var input) && input.TryGetProperty("threadId", out var thread) && thread.ValueKind == JsonValueKind.False;
            if (config.TryGetProperty("duplicate", out _) || config.TryGetProperty("arrays", out _) || coercedThread)
            {
                Assert.Equal(200, row.GetProperty("status").GetInt32());
                const int stateBudget = 4 * 1024 * 1024;
                var claims = await documents.ReadAsync("queue-claims.json", stateBudget, ct);
                var journal = await documents.ReadAsync("operations.json", stateBudget, ct);
                for (var attempt = 0; attempt < 2; attempt++)
                {
                    using var refused = await Post(); Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
                    Assert.Equal("invalid_request", Json(await refused.Content.ReadAsStringAsync(ct)).GetProperty("error").GetString());
                }
                Assert.Equal(claims, await documents.ReadAsync("queue-claims.json", stateBudget, ct));
                Assert.Equal(journal, await documents.ReadAsync("operations.json", stateBudget, ct));
                Assert.Empty(source.Calls);
                continue;
            }
            using var first = await Post(); var actual = Json(await first.Content.ReadAsStringAsync(ct));
            Assert.True(row.GetProperty("status").GetInt32() == (int)first.StatusCode, name + " first status " + (int)first.StatusCode + ": " + actual.GetRawText());
            if (first.IsSuccessStatusCode) Same(row.GetProperty("response"), actual, name + " response");
            else Assert.Equal(row.GetProperty("response").GetProperty("error").GetString(), actual.GetProperty("error").GetString());
            Same(row.GetProperty("firstCalls"), ChatFixtureSource.Element(new JsonArray(source.Calls.Select(value => value.DeepClone()).ToArray())), name + " first writes");
            using var replay = await Post(); actual = Json(await replay.Content.ReadAsStringAsync(ct)); Assert.True(row.GetProperty("replayStatus").GetInt32() == (int)replay.StatusCode, name + " replay status " + (int)replay.StatusCode);
            if (replay.IsSuccessStatusCode) Same(row.GetProperty("replay"), actual, name + " replay");
            else Assert.Equal(row.GetProperty("replay").GetProperty("error").GetString(), actual.GetProperty("error").GetString());
            Same(row.GetProperty("calls"), ChatFixtureSource.Element(new JsonArray(source.Calls.Select(value => value.DeepClone()).ToArray())), name + " total writes");
            var bytes = await documents.ReadAsync("operations.json", 131072, ct); var hashes = Array.Empty<string>();
            if (bytes is not null) { using var journal = JsonDocument.Parse(bytes); hashes = journal.RootElement.GetProperty("rows").EnumerateObject().Select(value => value.Value.GetProperty("hash").GetString()!).ToArray(); }
            Assert.Equal(row.GetProperty("hashes").EnumerateArray().Select(value => value.GetString()), hashes);
        }
    }
}
