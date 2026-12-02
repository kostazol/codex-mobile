using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Persistence;
using Xunit;

namespace CodexMobile.Tests;

public sealed class ReceiptCompatibilityTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES")
        ?? throw new InvalidOperationException("Run server-test so the actual legacy implementation produces receipt fixtures first.");
    private static JsonDocument Manifest() => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Fixtures, "cases.json")));

    [Fact]
    public async Task LegacyHotAndArchivedReceiptsRemainReadableWithoutRedispatch()
    {
        using var manifest = Manifest(); using var directory = new TestDirectory(); var ct = TestContext.Current.CancellationToken;
        var documents = new PrivateDocuments(directory.Root);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Fixtures, "legacy")))
            await File.WriteAllBytesAsync(Path.Combine(directory.Root, Path.GetFileName(file)), await File.ReadAllBytesAsync(file, ct), ct);
        var data = manifest.RootElement; var scope = data.GetProperty("scope").GetString()!; var epoch = data.GetProperty("epoch").GetString()!; var source = data.GetProperty("sourceId").GetString()!;
        var dispatches = 0; var readbacks = 0;
        await using var commands = new CommandJournal(documents, new SqliteReceiptArchive(directory.Root, "operations"));
        foreach (var row in data.GetProperty("commands").EnumerateArray())
        {
            var action = JsonSerializer.Deserialize<CommandAction>(row.GetProperty("action"), ApiJson.Wire);
            Task<CommandEffect> Work() { dispatches++; return Task.FromResult(new CommandEffect(action)); }
            await Compare(row, () => commands.ExecuteAsync(scope, row.GetProperty("operationId").GetString()!, row.GetProperty("payload"), action, Work, cancellationToken: ct));
        }
        await using var branches = new BranchJournal(documents, new SqliteReceiptArchive(directory.Root, "branches"));
        foreach (var row in data.GetProperty("branches").EnumerateArray())
        {
            Task<ThreadSummary> Work(BranchCheckpoints _, ThreadSummary? known)
            {
                if (known is null) dispatches++; else { readbacks++; Assert.Equal(row.GetProperty("result").GetProperty("thread").GetProperty("id").GetString(), known.Id); }
                throw new IOException("Synthetic context readback remains unavailable.");
            }
            await Compare(row, () => branches.ExecuteAsync(scope, epoch, source, row.GetProperty("request"), Work, cancellationToken: ct));
        }
        Assert.Equal(0, dispatches);
        Assert.Equal(data.GetProperty("branches").EnumerateArray().Count(row => row.TryGetProperty("result", out var result) && result.GetProperty("status").GetString() == "uncertain" && result.TryGetProperty("thread", out _)), readbacks);
    }

    [Fact]
    public async Task CSharpReceiptsAreWrittenForTheIndependentLegacyReader()
    {
        using var manifest = Manifest(); var data = manifest.RootElement; var ct = TestContext.Current.CancellationToken;
        var root = Path.Combine(Fixtures, "from-csharp"); var documents = new PrivateDocuments(root);
        var scope = data.GetProperty("scope").GetString()!; var epoch = data.GetProperty("epoch").GetString()!; var source = data.GetProperty("sourceId").GetString()!;
        await using (var commands = new CommandJournal(documents, new SqliteReceiptArchive(root, "operations")))
        {
            foreach (var row in data.GetProperty("commands").EnumerateArray())
            {
                var action = JsonSerializer.Deserialize<CommandAction>(row.GetProperty("action"), ApiJson.Wire);
                Task<CommandEffect> Work()
                {
                    if (row.TryGetProperty("failure", out var failure)) throw Failure(failure);
                    var result = row.GetProperty("result").Deserialize<CommandResult>(ApiJson.Wire)!;
                    if (result.Status == CommandState.Uncertain) throw new ApiFault(504, "command_outcome_unknown", "Synthetic acknowledgement loss.");
                    return Task.FromResult(new CommandEffect(result.Action, result.Thread));
                }
                await Compare(row, () => commands.ExecuteAsync(scope, row.GetProperty("operationId").GetString()!, row.GetProperty("payload"), action, Work, cancellationToken: ct));
            }
        }
        await using (var branches = new BranchJournal(documents, new SqliteReceiptArchive(root, "branches")))
        {
            foreach (var row in data.GetProperty("branches").EnumerateArray())
            {
                async Task<ThreadSummary> Work(BranchCheckpoints checkpoints, ThreadSummary? known)
                {
                    Assert.Null(known);
                    if (row.TryGetProperty("failure", out var failure)) throw Failure(failure);
                    await checkpoints.Dispatch(); var result = row.GetProperty("result").Deserialize<CommandResult>(ApiJson.Wire)!;
                    if (result.Thread is null) throw new IOException("Synthetic lost destination acknowledgement.");
                    await checkpoints.Created(result.Thread);
                    if (result.Status == CommandState.Uncertain) throw new IOException("Synthetic readback outage.");
                    return result.Thread;
                }
                await Compare(row, () => branches.ExecuteAsync(scope, epoch, source, row.GetProperty("request"), Work, cancellationToken: ct));
            }
        }
        // The wrapper reads this actual state through the unchanged TS classes.
        foreach (var kind in new[] { "operations", "branches" })
        {
            using var snapshot = JsonDocument.Parse(await documents.ReadAsync(kind + ".json", 1024 * 1024, ct) ?? throw new InvalidDataException());
            Assert.Equal(2, snapshot.RootElement.GetProperty("schema").GetInt32()); Assert.Equal(256, snapshot.RootElement.GetProperty("rows").EnumerateObject().Count());
            Assert.True(File.Exists(Path.Combine(root, kind + ".archive.sqlite")));
        }
    }
    private static ApiFault Failure(JsonElement failure) => new(failure.GetProperty("status").GetInt32(), failure.GetProperty("code").GetString()!, failure.GetProperty("message").GetString()!, failure.TryGetProperty("retryable", out var retryable) && retryable.GetBoolean());
    private static async Task Compare(JsonElement row, Func<Task<CommandResult>> operation)
    {
        if (row.TryGetProperty("failure", out var expected))
        {
            var failure = await Assert.ThrowsAsync<ApiFault>(operation);
            Assert.Equal(expected.GetProperty("status").GetInt32(), failure.Status); Assert.Equal(expected.GetProperty("code").GetString(), failure.Code);
        }
        else
        {
            var expectedResult = row.GetProperty("result").Deserialize<CommandResult>(ApiJson.Wire)!; var actual = await operation();
            Assert.Equal(expectedResult.OperationId, actual.OperationId); Assert.Equal(expectedResult.Status, actual.Status); Assert.Equal(expectedResult.Action, actual.Action);
            Assert.Equal(expectedResult.Thread, actual.Thread);
        }
    }
}
