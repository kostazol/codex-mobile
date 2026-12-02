using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using Xunit;

namespace CodexMobile.Tests;

public sealed class BranchJournalTests
{
    private static JsonElement Request(string? operation = null) => JsonSerializer.SerializeToElement(new BranchRequest(operation ?? Guid.NewGuid().ToString(), "fixture-turn", "fixture-message"), ApiJson.Wire);
    private static ThreadSummary Destination() => new("fixture-destination", "Synthetic fork", 10, "idle", false, null);

    [Fact]
    public async Task UnknownForkWithoutDestinationNeverDispatchesAgainAfterRestart()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var input = Request(); var ct = TestContext.Current.CancellationToken; var forks = 0;
        async Task<ThreadSummary> Work(BranchCheckpoints checkpoints, ThreadSummary? known)
        { Assert.Null(known); await checkpoints.Dispatch(); forks++; throw new IOException("Synthetic lost fork acknowledgement."); }
        await using (var journal = new BranchJournal(documents, archive))
            Assert.Equal(CommandState.Uncertain, (await journal.ExecuteAsync("device", "account", "source", input, Work, cancellationToken: ct)).Status);
        await using var restarted = new BranchJournal(documents, archive);
        Assert.Equal(CommandState.Uncertain, (await restarted.ExecuteAsync("device", "account", "source", input, Work, cancellationToken: ct)).Status); Assert.Equal(1, forks);
        Assert.Equal("operation_conflict", (await Assert.ThrowsAsync<ApiFault>(() => restarted.ExecuteAsync("device", "different-account", "source", input, Work, cancellationToken: ct))).Code);
    }

    [Fact]
    public async Task DurableDestinationResumesOnlyReadbackAndPreservesUnknownUntilConfirmed()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var input = Request(); var ct = TestContext.Current.CancellationToken; var forks = 0; var confirms = 0; var ready = false;
        async Task<ThreadSummary> Work(BranchCheckpoints checkpoints, ThreadSummary? known)
        {
            if (known is null) { await checkpoints.Dispatch(); forks++; known = Destination(); await checkpoints.Created(known); }
            confirms++; if (!ready) throw new IOException("Synthetic context verification outage."); return known;
        }
        await using (var journal = new BranchJournal(documents, archive))
        { var result = await journal.ExecuteAsync("device", "account", "source", input, Work, cancellationToken: ct); Assert.Equal(CommandState.Uncertain, result.Status); Assert.Equal(Destination(), result.Thread); }
        ready = true;
        await using var restarted = new BranchJournal(documents, archive);
        Assert.Equal(CommandState.Accepted, (await restarted.ExecuteAsync("device", "account", "source", input, Work, cancellationToken: ct)).Status);
        Assert.Equal(1, forks); Assert.Equal(2, confirms);
        await restarted.ExecuteAsync("device", "account", "source", input, Work, cancellationToken: ct); Assert.Equal(2, confirms);
    }

    [Fact]
    public async Task FailedDestinationCheckpointRetainsItForPersistenceOnlyRetry()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var input = Request(); var ct = TestContext.Current.CancellationToken; var forks = 0; var fail = true;
        async Task<ThreadSummary> Work(BranchCheckpoints checkpoints, ThreadSummary? known)
        {
            if (known is null)
            {
                await checkpoints.Dispatch(); forks++; known = Destination(); if (fail) documents.RefuseWrites = true;
                await checkpoints.Created(known);
            }
            return known;
        }
        await using var journal = new BranchJournal(documents, archive);
        Assert.Equal("branch_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("device", "account", "source", input, Work, cancellationToken: ct))).Code);
        Assert.Equal(1, forks); documents.RefuseWrites = false; fail = false;
        Assert.Equal(CommandState.Accepted, (await journal.ExecuteAsync("device", "account", "source", input, Work, cancellationToken: ct)).Status); Assert.Equal(1, forks);
    }

    [Fact]
    public async Task FailingDispatchCheckpointDoesNotAuthorizeAFork()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var input = Request(); var ct = TestContext.Current.CancellationToken; var forks = 0; var fail = true;
        async Task<ThreadSummary> Work(BranchCheckpoints checkpoints, ThreadSummary? known)
        {
            if (fail) documents.RefuseWrites = true;
            await checkpoints.Dispatch(); forks++; var result = Destination(); await checkpoints.Created(result); return result;
        }
        await using var journal = new BranchJournal(documents, archive);
        await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("device", "account", "source", input, Work, cancellationToken: ct)); Assert.Equal(0, forks);
        documents.RefuseWrites = false; fail = false;
        Assert.Equal(CommandState.Accepted, (await journal.ExecuteAsync("device", "account", "source", input, Work, cancellationToken: ct)).Status); Assert.Equal(1, forks);
    }

    [Fact]
    public async Task SharedForkRequestsCoalesceAndKnownOwnerRefusalRemainsDurable()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var input = Request(); var ct = TestContext.Current.CancellationToken; var calls = 0;
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<ThreadSummary> Work(BranchCheckpoints checkpoints, ThreadSummary? known)
        { await checkpoints.Dispatch(); calls++; await finish.Task.WaitAsync(ct); throw new ApiFault(409, "session_in_use", "Synthetic known owner refusal."); }
        await using var journal = new BranchJournal(documents, archive);
        var first = journal.ExecuteAsync("device", "account", "source", input, Work, cancellationToken: ct);
        var second = journal.ExecuteAsync("device", "account", "source", input, Work, cancellationToken: ct);
        Assert.Equal(1, calls); finish.SetResult();
        Assert.Equal("session_in_use", (await Assert.ThrowsAsync<ApiFault>(() => first)).Code);
        Assert.Equal("session_in_use", (await Assert.ThrowsAsync<ApiFault>(() => second)).Code);
        await using var restarted = new BranchJournal(documents, archive);
        Assert.Equal("session_in_use", (await Assert.ThrowsAsync<ApiFault>(() => restarted.ExecuteAsync("device", "account", "source", input, Work, cancellationToken: ct))).Code); Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ActiveForkSaturationKeepsTheNewDispatchAndDestinationCheckpointHot()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var ct = TestContext.Current.CancellationToken;
        await using var journal = new BranchJournal(documents, archive);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var inputs = Enumerable.Range(0, 256).Select(_ => Request()).ToArray();
        async Task<ThreadSummary> Held(BranchCheckpoints checkpoints, ThreadSummary? known)
        { await release.Task.WaitAsync(ct); await checkpoints.Dispatch(); var destination = Destination(); await checkpoints.Created(destination); return destination; }
        var tasks = inputs.Select(input => journal.ExecuteAsync("device", "account", "source", input, Held, cancellationToken: ct)).ToArray();
        try
        {
            var fresh = Request(); var forks = 0;
            async Task<ThreadSummary> Work(BranchCheckpoints checkpoints, ThreadSummary? known)
            { forks++; await checkpoints.Dispatch(); var destination = Destination(); await checkpoints.Created(destination); return destination; }
            documents.RefuseWrites = true;
            await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("device", "account", "source", fresh, Work, cancellationToken: ct));
            Assert.Equal(0, forks); Assert.False(archive.Rows.ContainsKey(LegacyJson.Key("device", fresh.GetProperty("operationId").GetString()!)));
            documents.RefuseWrites = false;
            Assert.Equal(CommandState.Accepted, (await journal.ExecuteAsync("device", "account", "source", fresh, Work, cancellationToken: ct)).Status); Assert.Equal(1, forks);
            foreach (var input in inputs) Assert.False(archive.Rows.ContainsKey(LegacyJson.Key("device", input.GetProperty("operationId").GetString()!)));
            release.SetResult(); await Task.WhenAll(tasks);
            using var snapshot = JsonDocument.Parse(documents.Data["branches.json"]);
            Assert.True(snapshot.RootElement.GetProperty("rows").EnumerateObject().Count() <= 256);
            await journal.ExecuteAsync("device", "account", "source", fresh, Work, cancellationToken: ct); Assert.Equal(1, forks);
        }
        finally { release.TrySetResult(); await Task.WhenAll(tasks); }
    }

    [Fact]
    public async Task PublishedDestinationWithLostDurabilityAckCanOnlyResumeReadback()
    {
        var documents = new MemoryDocuments(); var archive = new MemoryArchive(); var input = Request(); var ct = TestContext.Current.CancellationToken; var forks = 0;
        async Task<ThreadSummary> Work(BranchCheckpoints checkpoints, ThreadSummary? known)
        {
            if (known is null)
            {
                await checkpoints.Dispatch(); forks++; known = Destination(); documents.RefuseAfterPublication = true;
                await checkpoints.Created(known);
            }
            return known;
        }
        await using (var journal = new BranchJournal(documents, archive))
            Assert.Equal("branch_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => journal.ExecuteAsync("device", "account", "source", input, Work, cancellationToken: ct))).Code);
        documents.RefuseAfterPublication = false;
        await using var restarted = new BranchJournal(documents, archive);
        Assert.Equal(CommandState.Accepted, (await restarted.ExecuteAsync("device", "account", "source", input, Work, cancellationToken: ct)).Status); Assert.Equal(1, forks);
    }
}
