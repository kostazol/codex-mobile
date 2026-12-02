using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Queues;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class QueueDocuments : IPrivateDocuments
{
    private readonly object gate = new();
    private byte[]? bytes;
    internal byte[]? Bytes { get { lock (gate) return bytes?.ToArray(); } set { lock (gate) bytes = value?.ToArray(); } }
    internal int Writes;
    internal HashSet<int> FailAfter = [];
    internal Func<int, Task>? BeforeWrite;
    public Task<byte[]?> ReadAsync(string path, int maximumBytes, CancellationToken ct = default)
    { Assert.Equal("mobile-queue.json", path); var value = Bytes; if (value?.Length > maximumBytes) throw new InvalidDataException(); return Task.FromResult(value); }
    public async Task WriteAsync(string path, ReadOnlyMemory<byte> value, CancellationToken ct = default)
    {
        Assert.Equal("mobile-queue.json", path); var count = Interlocked.Increment(ref Writes); if (BeforeWrite is { } before) await before(count);
        Bytes = value.ToArray();
        if (FailAfter.Contains(count)) throw new IOException("Synthetic acknowledgement loss after atomic publication");
    }
}

public sealed class CoreQueueLifetimeTests
{
    private static JsonElement Json(string value) { using var doc = JsonDocument.Parse(value); return doc.RootElement.Clone(); }
    private static JsonObject Row(string id, string thread = "chat") => SavedQueueFixture.Row("phone", thread, new(id, "Original", null, null, [], []));
    private static JsonElement[] Items(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(item => item.Clone()).ToArray();
    private static string[] Ids(JsonElement page) => Items(page).Select(item => item.GetProperty("id").GetString()!).ToArray();
    [Fact(Timeout = 30000)]
    public async Task LegacyQueueLostPublicationAcknowledgementCannotBeOverwrittenByTheNextMutation()
    {
        var ct = TestContext.Current.CancellationToken;
        var docs = new QueueDocuments { Bytes = SavedQueueFixture.State(Row("first"), Row("second", "other")), FailAfter = [2] };
        await using var queue = new LegacyMobileQueue(docs);
        var first = SavedQueueFixture.Remove("first", await queue.PageAsync("phone", "chat", ct), "remove-first");
        var second = SavedQueueFixture.Remove("second", await queue.PageAsync("phone", "other", ct), "remove-second");
        Assert.Equal("queue_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => queue.RemoveAsync("phone", "chat", first, ct: ct))).Code);
        Assert.Empty(Ids(await queue.RemoveAsync("phone", "other", second, ct: ct)));
        Assert.Empty(Ids(await queue.RemoveAsync("phone", "chat", first, ct: ct)));
        await using var reopened = new LegacyMobileQueue(docs);
        Assert.Empty(Ids(await reopened.PageAsync("phone", "chat", ct)));
        Assert.Empty(Ids(await reopened.PageAsync("phone", "other", ct)));
    }
    [Fact(Timeout = 30000)]
    public async Task LegacyQueueUnacknowledgedDispatchReservationIsQuarantinedWithoutOwnerReplay()
    {
        var ct = TestContext.Current.CancellationToken; var docs = new QueueDocuments { Bytes = SavedQueueFixture.State(Row("first")), FailAfter = [2] }; var sends = 0; await using var queue = new LegacyMobileQueue(docs);
        await Assert.ThrowsAnyAsync<Exception>(() => queue.RecoverAsync("phone", "chat", "first", _ => { sends++; return Task.CompletedTask; }, ct: ct));
        var entry = Assert.Single(Items(await queue.PageAsync("phone", "chat", ct))); Assert.Equal("uncertain", entry.GetProperty("state").GetString()); Assert.False(entry.GetProperty("canSendNow").GetBoolean()); Assert.Equal(0, sends);
        await Assert.ThrowsAsync<ApiFault>(() => queue.RecoverAsync("phone", "chat", "first", _ => { sends++; return Task.CompletedTask; }, ct: ct)); Assert.Equal(0, sends);
    }
    [Fact(Timeout = 30000)]
    public async Task LegacyQueueCallerCancellationAndDisposalJoinTheAdmittedDeliverySettlement()
    {
        var ct = TestContext.Current.CancellationToken; var docs = new QueueDocuments { Bytes = SavedQueueFixture.State(Row("first")) }; var queue = new LegacyMobileQueue(docs);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sending = queue.RecoverAsync("phone", "chat", "first", async _ => { entered.TrySetResult(); await release.Task; }, ct: caller.Token);
        try
        {
            await entered.Task.WaitAsync(ct); caller.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
            var stopping = queue.DisposeAsync().AsTask(); Assert.Same(stopping, queue.DisposeAsync().AsTask()); Assert.False(stopping.IsCompleted);
            Assert.Equal("queue_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => queue.PageAsync("phone", "chat", ct))).Code);
            release.TrySetResult(); await stopping; await using var reopened = new LegacyMobileQueue(docs); Assert.Empty(Items(await reopened.PageAsync("phone", "chat", ct)));
        }
        finally { release.TrySetResult(); await queue.DisposeAsync(); }
    }
    [Fact(Timeout = 30000)]
    public async Task LegacyQueuePostDeliveryStorageFailureStaysUnknownAndRepairsWithoutRedispatch()
    {
        var ct = TestContext.Current.CancellationToken; var docs = new QueueDocuments { Bytes = SavedQueueFixture.State(Row("first")), FailAfter = [3] }; await using var queue = new LegacyMobileQueue(docs); var sends = 0;
        var fault = await Assert.ThrowsAsync<ApiFault>(() => queue.RecoverAsync("phone", "chat", "first", _ => { sends++; return Task.CompletedTask; }, ct: ct)); Assert.Equal("command_outcome_unknown", fault.Code); Assert.Equal(504, fault.Status);
        Assert.Empty(Items(await queue.PageAsync("phone", "chat", ct))); Assert.Equal(1, sends);
        await Assert.ThrowsAsync<ApiFault>(() => queue.RecoverAsync("phone", "chat", "first", _ => { sends++; return Task.CompletedTask; }, ct: ct)); Assert.Equal(1, sends);
        await using var reopened = new LegacyMobileQueue(docs); Assert.Empty(Items(await reopened.PageAsync("phone", "chat", ct)));
    }
    [Fact(Timeout = 30000)]
    public async Task LegacyQueueQueuedMutationRechecksDeviceAuthorityAfterTheDurableWriter()
    {
        var ct = TestContext.Current.CancellationToken; var docs = new QueueDocuments { Bytes = SavedQueueFixture.State(Row("first"), Row("second")) };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        docs.BeforeWrite = async count => { if (count == 2) { entered.TrySetResult(); await release.Task; } }; await using var queue = new LegacyMobileQueue(docs); var authorized = true;
        var page = await queue.PageAsync("phone", "chat", ct);
        var first = queue.RemoveAsync("phone", "chat", SavedQueueFixture.Remove("first", page, "remove-first"), ct: ct); Task<JsonElement>? second = null;
        try
        {
            await entered.Task.WaitAsync(ct); second = queue.RemoveAsync("phone", "chat", SavedQueueFixture.Remove("second", page, "remove-second"), () => authorized ? Task.CompletedTask : Task.FromException(new ApiFault(401, "unauthorized", "Synthetic revoked device")), ct);
            authorized = false; release.TrySetResult(); await first; Assert.Equal("unauthorized", (await Assert.ThrowsAsync<ApiFault>(() => second)).Code); Assert.Equal(["second"], Ids(await queue.PageAsync("phone", "chat", ct)));
        }
        finally { release.TrySetResult(); await first.ContinueWith(_ => { }, ct); if (second is not null) await second.ContinueWith(_ => { }, ct); }
    }
    [Fact(Timeout = 30000)]
    public async Task LegacyQueueMalformedPauseOrReceiptStateIsPreservedUntilExplicitRepair()
    {
        var ct = TestContext.Current.CancellationToken;
        foreach (var raw in new[] { "{\"schema\":1,\"rows\":[],\"receipts\":{},\"paused\":[23]}", "{\"schema\":1,\"rows\":[],\"receipts\":{\"key\":23}}" })
        {
            var bytes = Encoding.UTF8.GetBytes(raw); var docs = new QueueDocuments { Bytes = bytes }; await using var queue = new LegacyMobileQueue(docs);
            await Assert.ThrowsAsync<InvalidDataException>(() => queue.PageAsync("phone", "chat", ct)); Assert.Equal(bytes, docs.Bytes); Assert.Equal(0, docs.Writes);
            docs.Bytes = Encoding.UTF8.GetBytes("{\"schema\":1,\"rows\":[],\"receipts\":{},\"unknown\":true}"); Assert.Empty(Items(await queue.PageAsync("phone", "chat", ct))); Assert.Contains("\"unknown\":true", Encoding.UTF8.GetString(docs.Bytes!));
        }
    }
    [Fact(Timeout = 30000)]
    public async Task LegacyQueueCanceledWaiterOwnsItsJsonDocumentUntilAdmittedRemovalFinishes()
    {
        var ct = TestContext.Current.CancellationToken; var docs = new QueueDocuments { Bytes = SavedQueueFixture.State(Row("first"), Row("second", "other")) };
        await using var queue = new LegacyMobileQueue(docs); var page = await queue.PageAsync("phone", "chat", ct);
        var other = await queue.PageAsync("phone", "other", ct);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        docs.BeforeWrite = async count => { if (count == 2) { entered.TrySetResult(); await release.Task; } };
        var holding = queue.RemoveAsync("phone", "other", SavedQueueFixture.Remove("second", other, "remove-second"), ct: ct);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var input = JsonDocument.Parse(SavedQueueFixture.Remove("first", page, "remove-first").GetRawText());
        try
        {
            await entered.Task.WaitAsync(ct); Func<Task> admission = () => { admitted.TrySetResult(); return Task.CompletedTask; };
            var changing = queue.RemoveAsync("phone", "chat", input.RootElement, admission, caller.Token);
            caller.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => changing); input.Dispose(); release.TrySetResult(); await holding; await admitted.Task.WaitAsync(ct);
            Assert.Empty(Items(await queue.PageAsync("phone", "chat", ct)));
        }
        finally { release.TrySetResult(); await holding.ContinueWith(_ => { }, ct); }
    }
    [Fact(Timeout = 30000)]
    public async Task SharedQueueShutdownFencesAMutationWaitingOnItsNativeReadWithoutClosingSharedJournals()
    {
        var ct = TestContext.Current.CancellationToken; var docs = new MemoryDocuments(); await using var legacy = new LegacyMobileQueue(docs); await using var journal = new CommandJournal(docs, new MemoryArchive()); await using var claims = new QueueClaims(docs); var shared = new SharedQueue(legacy, journal, claims);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var block = false; var mutations = 0;
        var host = new SharedQueueHost(async _ => { if (block) { entered.TrySetResult(); await release.Task; } return Json("{\"schemaVersion\":1,\"threadId\":\"chat\",\"items\":[],\"revision\":\"native\",\"observedAt\":0}"); }, (_, _, _) => { mutations++; return Task.CompletedTask; }, (_, _, _) => Task.CompletedTask, () => Task.CompletedTask);
        var page = await shared.PageAsync("phone", "chat", host, ct); block = true; var request = JsonSerializer.SerializeToElement(new { operationId = "operation", action = "remove", expectedRevision = page.GetProperty("revision").GetString(), itemId = "native" }); var change = shared.MutateAsync("phone", "chat", request, host, ct);
        try
        {
            await entered.Task.WaitAsync(ct); var stopping = shared.DisposeAsync().AsTask(); Assert.False(stopping.IsCompleted); release.TrySetResult(); Assert.Equal("queue_storage_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => change)).Code); await stopping; Assert.Equal(0, mutations);
            Assert.Empty(await claims.PageAsync("phone", "chat", ct: ct)); Assert.Empty(Items(await legacy.PageAsync("phone", "chat", ct)));
        }
        finally { release.TrySetResult(); await shared.DisposeAsync(); }
    }
    [Fact(Timeout = 30000)]
    public async Task SharedQueueIndependentReadsAndDuplicateReceiptsSurviveACanceledMutationWaiter()
    {
        var ct = TestContext.Current.CancellationToken; var docs = new MemoryDocuments(); await using var legacy = new LegacyMobileQueue(docs); await using var journal = new CommandJournal(docs, new MemoryArchive()); await using var claims = new QueueClaims(docs); await using var shared = new SharedQueue(legacy, journal, claims);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var mutations = 0; var revision = "native";
        var host = new SharedQueueHost(_ => Task.FromResult(JsonSerializer.SerializeToElement(new { schemaVersion = 1, threadId = "chat", items = Array.Empty<object>(), revision, observedAt = 0 })), async (_, _, _) => { Interlocked.Increment(ref mutations); entered.TrySetResult(); await release.Task; revision = "changed"; }, (_, _, _) => Task.CompletedTask, () => Task.CompletedTask);
        var page = await shared.PageAsync("phone", "chat", host, ct); var request = JsonSerializer.SerializeToElement(new { operationId = "operation", action = "edit", expectedRevision = page.GetProperty("revision").GetString(), itemId = "native", text = "Edited" }); using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var change = shared.MutateAsync("phone", "chat", request, host, caller.Token);
        try
        {
            await entered.Task.WaitAsync(ct); caller.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => change);
            var during = await shared.PageAsync("phone", "chat", host, ct); Assert.Equal(page.GetProperty("revision").GetString(), during.GetProperty("revision").GetString()); Assert.Equal(1, mutations);
            var replay = shared.MutateAsync("phone", "chat", request, host, ct); release.TrySetResult(); var delivered = await replay; Assert.Equal(1, mutations); Assert.NotEqual(during.GetProperty("revision").GetString(), delivered.GetProperty("revision").GetString());
            _ = await shared.MutateAsync("phone", "chat", request, host, ct); Assert.Equal(1, mutations);
        }
        finally { release.TrySetResult(); }
    }
}
