using System.Numerics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Attachments;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

public sealed class AttachmentApiTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for actual legacy HTTP fixtures.");
    private static string Canonical(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => CanonicalObject(value.EnumerateObject()),
        JsonValueKind.Array => "[" + string.Join(",", value.EnumerateArray().Select(Canonical)) + "]",
        _ => LegacyJson.Stringify(value)
    };
    private static string CanonicalObject(IEnumerable<JsonProperty> properties, IReadOnlySet<string>? retiredEntries = null)
        => "{" + string.Join(",", properties.OrderBy(property => property.Name, StringComparer.Ordinal).Select(property =>
            LegacyJson.Stringify(JsonSerializer.SerializeToElement(property.Name, ApiJson.Wire)) + ":" +
            (retiredEntries is not null && property.Name == "entries"
                ? CanonicalObject(property.Value.EnumerateObject().Where(entry => !retiredEntries.Contains(entry.Name)))
                : Canonical(property.Value)))) + "}";

    private static bool SameJson(JsonElement expected, string actual, IReadOnlySet<string>? retiredEntries = null)
    {
        // JsonElement/JsonNode.DeepEquals throws on a legacy-valid lone surrogate.
        // Canonicalize object key order only; preserve array order, values and
        // every UTF-16 unit through the already oracle-tested JSON engine.
        using var document = JsonDocument.Parse(actual);
        var expectedState = retiredEntries is { Count: > 0 } && expected.ValueKind == JsonValueKind.Object
            ? CanonicalObject(expected.EnumerateObject(), retiredEntries)
            : Canonical(expected);
        return expectedState == Canonical(document.RootElement);
    }
    private sealed class Space : IStorageSpaceProbe { public Task<BigInteger> AvailableBytesAsync(CancellationToken ct = default) => Task.FromResult(BigInteger.One << 60); }
    [Fact(Timeout = 90000)]
    public async Task AttachmentHttpRoutesMatchActualLegacyBodiesStatusesScopeAndOrderedHashes()
    {
        var ct = TestContext.Current.CancellationToken; using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "attachment-api-cases.json"), ct)); Assert.Equal(7, fixture.RootElement.GetArrayLength()); var failures = new List<string>();
        foreach (var row in fixture.RootElement.EnumerateArray())
        {
            var root = row.GetProperty("root").GetString()!; Assert.StartsWith(Path.GetFullPath(Fixtures) + Path.DirectorySeparatorChar, Path.GetFullPath(root)); var allocation = ""; var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(1000) };
            await using var server = new ServerFixture { StateDirectory = root, ConfigureServices = services =>
            {
                services.AddSingleton<TimeProvider>(clock); services.AddSingleton(provider => new AttachmentStore(new AttachmentDocuments(provider.GetRequiredService<IPrivateDocuments>()), provider.GetRequiredService<IAttachmentFiles>(), new(new Space(), 0), clock, () => allocation));
            } };
            server.Source.Uploads = row.GetProperty("supported").GetBoolean(); using var client = server.CreateClient(); var index = 0;
            var documents = server.Services.GetRequiredService<IPrivateDocuments>();
            var retiredEntries = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var step in row.GetProperty("steps").EnumerateArray())
                {
                    var action = step.GetProperty("action"); allocation = step.GetProperty("allocation").GetString()!;
                    var path = action.GetProperty("path").GetString();
                    using var request = new HttpRequestMessage(HttpMethod.Post, path);
                    var body = action.TryGetProperty("raw", out var raw) ? raw.GetString()! : action.GetProperty("body").GetRawText();
                    request.Content = new StringContent(body, Encoding.UTF8); request.Content.Headers.ContentType = new(action.TryGetProperty("contentType", out var contentType) ? contentType.GetString()! : "application/json");
                    if (!action.TryGetProperty("device", out var device) || device.ValueKind != JsonValueKind.Null) { var session = row.GetProperty("sessions")[device.ValueKind == JsonValueKind.Number ? device.GetInt32() : 0]; request.Headers.Authorization = new("Bearer", session.GetProperty("accessToken").GetString()); }
                    if (path == "/v1/attachments")
                    {
                        var before = await documents.ReadAsync("uploads.json", 64 * 1024 * 1024, ct);
                        using var removed = await client.SendAsync(request, ct);
                        Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
                        Assert.Equal(before, await documents.ReadAsync("uploads.json", 64 * 1024 * 1024, ct));
                        // The frozen oracle still records successful legacy writes. Ignore
                        // only their entries when comparing later, retained chunk requests.
                        if (step.GetProperty("status").GetInt32() == 200)
                        {
                            var retiredId = step.GetProperty("body").GetProperty("id").GetString();
                            var retired = Assert.Single(step.GetProperty("state").GetProperty("entries").EnumerateObject(),
                                entry => entry.Value.GetProperty("data").GetProperty("id").GetString() == retiredId);
                            retiredEntries.Add(retired.Name);
                        }
                        index++;
                        continue;
                    }
                    using var response = await client.SendAsync(request, ct); var actual = await response.Content.ReadAsStringAsync(ct);
                    if (row.GetProperty("name").GetString() == "non-finite-size-coercion")
                    {
                        Assert.Equal(200, step.GetProperty("status").GetInt32()); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                        Assert.Equal("invalid_request", JsonDocument.Parse(actual).RootElement.GetProperty("error").GetString());
                        Assert.Null(await documents.ReadAsync("uploads.json", 64 * 1024 * 1024, ct)); index++; continue;
                    }
                    Assert.Equal(step.GetProperty("status").GetInt32(), (int)response.StatusCode);
                    Assert.True(SameJson(step.GetProperty("body"), actual), actual);
                    Assert.Contains("no-store", response.Headers.CacheControl!.ToString()); Assert.Contains("nosniff", response.Headers.GetValues("X-Content-Type-Options"));
                    var metadata = await documents.ReadAsync("uploads.json", 64 * 1024 * 1024, ct);
                    Assert.True(SameJson(step.GetProperty("state"), metadata is null ? "null" : Encoding.UTF8.GetString(metadata), retiredEntries), "HTTP durable metadata differs"); index++;
                }
            }
            catch (Exception error) { failures.Add(row.GetProperty("name").GetString() + " step " + index + ": " + error.GetType().Name + " " + error.Message[..Math.Min(error.Message.Length, 400)] + "\n" + string.Join("\n", (error.StackTrace ?? "").Split('\n').Take(7))); }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
