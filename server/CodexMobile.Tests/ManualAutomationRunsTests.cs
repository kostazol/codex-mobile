using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Persistence;
using Xunit;

namespace CodexMobile.Tests;

public sealed class ManualAutomationRunsTests
{
    private const string Epoch = "synthetic-source-a";
    private const string Operation = "dbc1376d-f85a-4510-9c2a-a822d272dd65";
    private const long Created = 1797123456789L;

    private sealed class Space : IStorageSpaceProbe
    {
        public Task<BigInteger> AvailableBytesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(BigInteger.One << 40);
    }

    [Fact(Timeout = 30000)]
    public async Task RestartAndOfflineBackupPreserveOnlyThePrivateSourceScopedAssociations()
    {
        var ct = TestContext.Current.CancellationToken;
        using var home = new TestDirectory();
        var documents = new PrivateDocuments(home.Root);
        var runs = new ManualAutomationRuns(documents);
        await runs.RequireCapacityAsync(Epoch, ct);
        Assert.Empty(await runs.ReadAsync(Epoch, ct));
        Assert.Empty(Directory.GetFiles(home.Root));
        await runs.AddAsync(Epoch, "daily", "thread-1", Created, Operation, ct);
        await runs.AddAsync("source-b", "weekly", "thread-2", Created, Guid.NewGuid().ToString(), ct);
        var reopened = new ManualAutomationRuns(new PrivateDocuments(home.Root));
        Assert.Equal(new ManualAutomationRun("daily", "thread-1", Created), Assert.Single(await reopened.ReadAsync(Epoch, ct)));
        Assert.Equal("weekly", Assert.Single(await reopened.ReadAsync("source-b", ct)).TaskId);
        Assert.Empty(await reopened.ReadAsync("source-c", ct));
        var file = Assert.Single(Directory.GetFiles(home.Root));
        var bytes = await File.ReadAllBytesAsync(file, ct);
        Assert.DoesNotContain(Epoch, Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        using var json = JsonDocument.Parse(bytes);
        var row = json.RootElement.GetProperty("rows")[0];
        Assert.Equal(new[] { "createdAt", "operationId", "source", "taskId", "threadId" },
            row.EnumerateObject().Select(field => field.Name).Order(StringComparer.Ordinal));
        var backup = await new PrivateStateBackup(home.Root, new(new Space(), 0)).CreateAsync(ct);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(backup.BackupPath, "data", Path.GetFileName(file)), ct));
    }

    [Fact(Timeout = 30000)]
    public async Task RepeatedDeliveryPreservesTheOriginalLinkAndRejectsConflictingRebindings()
    {
        var ct = TestContext.Current.CancellationToken;
        var documents = new MemoryDocuments();
        var runs = new ManualAutomationRuns(documents);
        await runs.AddAsync(Epoch, "daily", "thread-1", Created, Operation, ct);
        var before = Assert.Single(documents.Data).Value;
        documents.RefuseWrites = true;
        await new ManualAutomationRuns(documents).AddAsync(Epoch, "daily", "thread-1", Created, Operation, ct);
        documents.RefuseWrites = false;
        await Unavailable(() => runs.AddAsync(Epoch, "daily", "thread-2", Created, Operation, ct));
        await Unavailable(() => runs.AddAsync(Epoch, "other", "thread-1", Created, Guid.NewGuid().ToString(), ct));
        Assert.Same(before, Assert.Single(documents.Data).Value);
        Assert.Single(await runs.ReadAsync(Epoch, ct));
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicationFailureRequiresAReadbackBeforeAnotherWrite(bool published)
    {
        var ct = TestContext.Current.CancellationToken;
        var documents = new MemoryDocuments();
        var runs = new ManualAutomationRuns(documents);
        await runs.AddAsync(Epoch, "daily", "first", Created, Operation, ct);
        documents.RefuseAfterPublication = published;
        documents.RefuseWrites = !published;
        await Unavailable(() => runs.AddAsync(Epoch, "daily", "uncertain", Created + 1, Guid.NewGuid().ToString(), ct));
        documents.RefuseAfterPublication = documents.RefuseWrites = false;
        await runs.AddAsync(Epoch, "daily", "third", Created + 2, Guid.NewGuid().ToString(), ct);
        var ids = (await new ManualAutomationRuns(documents).ReadAsync(Epoch, ct)).Select(row => row.ThreadId).ToArray();
        Assert.Contains("first", ids);
        Assert.Contains("third", ids);
        if (published) Assert.Contains("uncertain", ids);
        else Assert.DoesNotContain("uncertain", ids);
    }

    [Theory(Timeout = 30000)]
    [InlineData("invalid")]
    [InlineData("""{"schema":2,"rows":[]}""")]
    [InlineData("""{"schema":1,"rows":[null]}""")]
    [InlineData("""{"schema":1,"rows":[],"rows":[]}""")]
    [InlineData("""{"schema":1,"rows":[],"prompt":"unexpected"}""")]
    public async Task InvalidDocumentsBlockPreflightAndAreNeverReplaced(string content)
    {
        var ct = TestContext.Current.CancellationToken;
        var documents = new MemoryDocuments();
        var bytes = Encoding.UTF8.GetBytes(content);
        documents.Data[ManualAutomationRuns.DocumentPath] = bytes;
        var runs = new ManualAutomationRuns(documents);
        await Unavailable(() => runs.RequireCapacityAsync(Epoch, ct));
        await Unavailable(() => runs.ReadAsync(Epoch, ct));
        await Unavailable(() => runs.AddAsync(Epoch, "daily", "thread-1", Created, Operation, ct));
        Assert.Same(bytes, Assert.Single(documents.Data).Value);
    }

    [Fact(Timeout = 30000)]
    public async Task DuplicateLinksAndOversizedDocumentsCannotBeSilentlyRepaired()
    {
        var ct = TestContext.Current.CancellationToken;
        var documents = new MemoryDocuments();
        await new ManualAutomationRuns(documents).AddAsync(Epoch, "daily", "thread-1", Created, Operation, ct);
        using var valid = JsonDocument.Parse(Assert.Single(documents.Data).Value);
        var row = valid.RootElement.GetProperty("rows")[0];
        foreach (var bytes in new[]
        {
            JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, rows = new[] { row, row } }),
            new byte[5 * 1024 * 1024 + 1]
        })
        {
            documents.Data[ManualAutomationRuns.DocumentPath] = bytes;
            await Unavailable(() => new ManualAutomationRuns(documents).RequireCapacityAsync(Epoch, ct));
            Assert.Same(bytes, Assert.Single(documents.Data).Value);
        }
    }

    [Fact(Timeout = 30000)]
    public async Task FullStoreKeepsAllSourcesAndTheLastReservedSlotFitsMaximumLengthIdentifiers()
    {
        var ct = TestContext.Current.CancellationToken;
        var documents = new MemoryDocuments();
        var source = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("source-b")));
        var rows = Enumerable.Range(1, 9999).Select(i => new
        {
            source, taskId = new string('t', 128), threadId = i.ToString("D128"),
            createdAt = Created, operationId = Guid.NewGuid().ToString()
        });
        documents.Data[ManualAutomationRuns.DocumentPath] = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, rows });
        var runs = new ManualAutomationRuns(documents);
        await runs.RequireCapacityAsync(Epoch, ct);
        await runs.AddAsync(Epoch, new string('a', 128), new string('b', 128), Created, Operation, ct);
        var reopened = new ManualAutomationRuns(documents);
        Assert.Single(await reopened.ReadAsync(Epoch, ct));
        Assert.Equal(9999, (await reopened.ReadAsync("source-b", ct)).Length);
        var before = Assert.Single(documents.Data).Value;
        Assert.Equal("automation_runs_full", (await Assert.ThrowsAsync<ApiFault>(() => reopened.RequireCapacityAsync(Epoch, ct))).Code);
        Assert.Equal("automation_runs_full", (await Assert.ThrowsAsync<ApiFault>(() =>
            reopened.AddAsync("source-b", "daily", "thread-2", Created, Guid.NewGuid().ToString(), ct))).Code);
        Assert.Same(before, Assert.Single(documents.Data).Value);
        using var json = JsonDocument.Parse(before);
        Assert.Equal(10000, json.RootElement.GetProperty("rows").GetArrayLength());
    }

    private static async Task Unavailable(Func<Task> action)
    {
        var fault = await Assert.ThrowsAsync<ApiFault>(action);
        Assert.Equal(503, fault.Status);
        Assert.Equal("automation_runs_unavailable", fault.Code);
        Assert.False(fault.Retryable);
        Assert.Null(fault.InnerException);
    }
}
