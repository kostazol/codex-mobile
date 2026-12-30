using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Queues;
using CodexMobile.Core.Storage;
using CodexMobile.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class StorageFixtureSource(JsonElement config) : ICodexSource, IChatQueueSource, IChatMessageSource
{
    internal string Epoch = "epoch";
    internal int Reads, Inspections;
    internal bool Flag(string key) => config.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;
    public Capabilities Capabilities => new() { MessageQueue = !config.TryGetProperty("shared", out var value) || value.ValueKind != JsonValueKind.False };
    public SourceHealth Health => new(Flag("unavailable") ? "waiting" : "ready", null);
    public Task<string> IdentityAsync(CancellationToken ct) => Flag("unavailable") ? Task.FromException<string>(new ApiFault(503, "codex_unavailable", "Synthetic unavailable source", true)) : Task.FromResult(Epoch);
    public Task<QueuePage> ReadQueueAsync(string id, string epoch, CancellationToken ct)
    {
        Reads++; if (Flag("readFailure")) throw new IOException("Synthetic read failure");
        return Task.FromResult(new QueuePage(1, id, "codex", Flag("queued") ? [new("queued", new("pin-client", "Queued", null, null, [], []), [], "queued", null, 0, true, true)] : [], Flag("truncated"), "native", 0));
    }
    public Task<bool> QueueReadyAsync(string id, string epoch, CancellationToken ct) => Task.FromResult(!Flag("active"));
    public Task<QueueEvidence> InspectQueueAsync(string id, JsonElement[] originals, string epoch, Func<Task> authorize, CancellationToken ct)
    {
        Inspections++; if (Flag("sourceChange")) Epoch = "changed-source";
        return Task.FromResult(config.TryGetProperty("evidence", out var value) ? Enum.Parse<QueueEvidence>(value.GetString()!, true) : QueueEvidence.Unknown);
    }
    private static Exception Write() => new InvalidOperationException("Storage maintenance cannot send, resume or change a queue.");
    public Task<CommandAction> SendAsync(string id, MessageRequest message, ResolvedUpload[] files, CommandContext authority, bool idleOnly, CancellationToken ct) => throw Write();
    public Task<CommandAction> EnqueueAsync(string id, MessageRequest message, ResolvedUpload[] files, CommandContext authority, CancellationToken ct) => throw Write();
    public Task MutateQueueAsync(string id, QueueMutationRequest request, CommandContext authority, IQueueClaimCheckpoints? hooks, CancellationToken ct) => throw Write();
    public Task ClaimQueueAsync(string id, string itemId, string expectedRevision, CommandContext authority, IQueueClaimCheckpoints hooks, CancellationToken ct) => throw Write();
    public Task RecoverQueueAsync(string id, JsonElement original, bool immediate, CommandContext authority, CancellationToken ct) => throw Write();
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class StorageTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")!;
    private static JsonElement Element(object value) => JsonSerializer.SerializeToElement(value, ApiJson.Wire);
    private static void Same(JsonElement expected, JsonElement actual, string name) => Assert.True(JsonNode.DeepEquals(LegacyJson.Own(expected), LegacyJson.Own(actual)), name + ": expected " + expected.GetRawText() + "; actual " + actual.GetRawText());
    public static IEnumerable<object[]> IndexCases()
    {
        using var corpus = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Fixtures, "storage-index-cases.json"))); Assert.True(corpus.RootElement.GetArrayLength() >= 35);
        return corpus.RootElement.EnumerateArray().Select(row => new object[] { row.GetProperty("name").GetString()! }).ToArray();
    }
    [Theory(Timeout = 30000)]
    [MemberData(nameof(IndexCases))]
    public async Task StorageIndexReportsMatchActualLegacyWorkerWithoutChangingPrivateIndexesArchivesOrPayloads(string caseName)
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "storage-index-cases.json"), ct)); Assert.True(corpus.RootElement.GetArrayLength() >= 35);
        foreach (var row in corpus.RootElement.EnumerateArray().Where(value => value.GetProperty("name").GetString() == caseName))
        {
            var name = row.GetProperty("name").GetString()!; var home = row.GetProperty("home").GetString()!; var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("result").GetProperty("observedAt").GetInt64()) };
            await using var reader = new StorageIndexReader(new PrivateDocuments(home), home, clock); var result = await reader.ReadAsync(ct); Same(row.GetProperty("result"), Element(result), name);
            foreach (var file in row.GetProperty("hashes").EnumerateObject()) Assert.Equal(file.Value.GetString(), Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(home, file.Name), ct))));
            var text = JsonSerializer.Serialize(result, ApiJson.Wire); Assert.DoesNotContain("PRIVATE_", text, StringComparison.Ordinal); Assert.DoesNotContain("NEVER_EXPOSE", text, StringComparison.Ordinal);
        }
    }
    public static IEnumerable<object[]> MaintenanceCases()
    {
        using var corpus = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Fixtures, "storage-maintenance-cases.json"))); Assert.True(corpus.RootElement.GetArrayLength() >= 21);
        return corpus.RootElement.EnumerateArray().Select(row => new object[] { row.GetProperty("name").GetString()! }).ToArray();
    }
    [Theory(Timeout = 30000)]
    [MemberData(nameof(MaintenanceCases))]
    public async Task StorageMaintenanceHttpMatchesActualLegacySourceProofExactRefusalsClaimsAndFileExpiry(string caseName)
    {
        var ct = TestContext.Current.CancellationToken; using var corpus = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "storage-maintenance-cases.json"), ct));
        var row = corpus.RootElement.EnumerateArray().Single(value => value.GetProperty("name").GetString() == caseName); var config = row.GetProperty("config"); var source = new StorageFixtureSource(config); using var home = new TestDirectory();
        var state = Path.Combine(home.Root, "state"); var uploadsRoot = Path.Combine(state, "uploads"); Directory.CreateDirectory(uploadsRoot);
        var files = row.GetProperty("files"); var beforeUploads = JsonNode.Parse(files.GetProperty("uploads.json").GetString()!)!; var entry = Assert.Single(beforeUploads["entries"]!.AsObject()).Value!;
        var oldPath = entry["data"]!["path"]!.GetValue<string>(); var ownedPath = Path.Combine(uploadsRoot, Path.GetFileName(oldPath)); entry["data"]!["path"] = ownedPath;
        foreach (var file in files.EnumerateObject()) await File.WriteAllTextAsync(Path.Combine(state, file.Name), file.Name == "uploads.json" ? beforeUploads.ToJsonString(ApiJson.Wire) : file.Value.GetString()!, ct);
        await File.WriteAllTextAsync(ownedPath, "x", ct); var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("now").GetInt64()) };
        await using var server = new ServerFixture { OverrideSource = source, StateDirectory = state, ConfigureServices = services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock); } };
        using var client = server.Pc(); if (source.Flag("admin")) throw new InvalidDataException();
        if (config.TryGetProperty("admin", out var admin) && admin.ValueKind == JsonValueKind.False) client.DefaultRequestHeaders.Remove("x-pc-admin");
        if (source.Flag("remote")) client.DefaultRequestHeaders.Add("x-fixture-remote", "true");
        var body = config.TryGetProperty("body", out var input) ? input.GetRawText() : "{}";
        using var response = await client.PostAsync("/internal/storage/maintain", new StringContent(body, Encoding.UTF8, "application/json"), ct); using var actual = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        Assert.True(row.GetProperty("status").GetInt32() == (int)response.StatusCode, caseName + " status " + (int)response.StatusCode + ": " + actual.RootElement.GetRawText());
        if (response.IsSuccessStatusCode) Same(row.GetProperty("response"), actual.RootElement, caseName + " counts"); else Assert.Equal(row.GetProperty("response").GetProperty("error").GetString(), actual.RootElement.GetProperty("error").GetString());
        Assert.Equal(row.GetProperty("reads").GetInt32(), source.Reads); Assert.Equal(row.GetProperty("inspections").GetInt32(), source.Inspections);
        var after = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(state, "uploads.json"), ct))!; var expected = LegacyJson.Own(row.GetProperty("after"))!;
        foreach (var remaining in expected["entries"]!.AsObject()) remaining.Value!["data"]!["path"] = ownedPath;
        Same(Element(expected), Element(after), caseName + " metadata"); Assert.Equal(row.GetProperty("exists").GetBoolean(), File.Exists(ownedPath));
        if (File.Exists(ownedPath)) Assert.Equal("x", await File.ReadAllTextAsync(ownedPath, ct));
    }
}
