using System.Text.Json;
using System.Text.Json.Serialization;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Commands;

public sealed record BranchCheckpoints(Func<Task> Dispatch, Func<ThreadSummary, Task> Created);
internal sealed record BranchFailure(int Status, string Code, string Message)
{
    [JsonExtensionData] public Dictionary<string, JsonElement>? Additional { get; init; }
}
internal sealed record BranchOutcome(string Hash, bool Dispatched, CommandResult Result) : IReceipt
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public BranchFailure? Failure { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Additional { get; init; }
}

/// <summary>Persists fork intent, dispatch and destination before separate context verification.</summary>
public sealed class BranchJournal : IAsyncDisposable
{
    private readonly ReceiptStore<BranchOutcome> store;
    private readonly IReceiptArchive archive;
    private readonly SemaphoreSlim serial = new(1, 1);
    private readonly Dictionary<string, Task<CommandResult>> running = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BranchOutcome> settlements = new(StringComparer.Ordinal);
    private bool closing;
    public BranchJournal(IPrivateDocuments documents, IReceiptArchive archive)
    { this.archive = archive; store = new(documents, archive, "branches", Unavailable); }
    private static ApiFault Unavailable() => new(503, "branch_storage_unavailable", "The PC could not verify the fork journal. Check disk storage and retry this same operation.", true);
    private async Task CommitAsync(string key, BranchOutcome row)
    {
        try { await store.CommitAsync(key, row, candidate => running.ContainsKey(candidate) || settlements.ContainsKey(candidate)).ConfigureAwait(false); }
        catch { throw new ApiFault(503, "branch_storage_unavailable", "The PC could not save this fork operation. Check disk storage and retry the same operation.", true); }
    }
    private async Task SettleAsync(string key, BranchOutcome row)
    { row = ReceiptStore<BranchOutcome>.Snapshot(row); settlements[key] = row; await CommitAsync(key, row).ConfigureAwait(false); settlements.Remove(key); }
    private static CommandResult Result(BranchOutcome row)
    {
        if (row.Failure is { } failure) throw new ApiFault(failure.Status, failure.Code, failure.Message);
        return ReceiptStore<BranchOutcome>.CopyResult(row.Result);
    }
    public async Task<CommandResult> ExecuteAsync(string scope, string epoch, string sourceId, JsonElement request,
        Func<BranchCheckpoints, ThreadSummary?, Task<ThreadSummary>> work, Func<Task>? assertCurrent = null, CancellationToken cancellationToken = default)
    {
        // Retain the original validated request order for the legacy hash. Typed
        // reserialization could change the identity of an old mobile operation.
        var input = request.Deserialize<BranchRequest>(ApiJson.Requests) ?? throw ApiFault.InvalidRequest();
        var key = LegacyJson.Key(scope, input.OperationId);
        var hashInput = new System.Text.Json.Nodes.JsonObject { ["epoch"] = epoch, ["sourceId"] = sourceId, ["request"] = LegacyJson.Own(request) };
        using var hashDocument = JsonDocument.Parse(LegacyJson.Stringify(hashInput), new JsonDocumentOptions { MaxDepth = 128 });
        var hash = LegacyJson.Revision(hashDocument.RootElement);
        Task<CommandResult>? task; TaskCompletionSource<CommandResult>? start = null;
        await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (closing) throw Unavailable(); await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            var old = await store.LookupAsync(key, cancellationToken).ConfigureAwait(false);
            if (assertCurrent is not null) await assertCurrent().ConfigureAwait(false);
            if (old is not null && old.Hash != hash) throw new ApiFault(409, "operation_conflict", "This operation ID belongs to another branch request.");
            if (!running.TryGetValue(key, out task))
            {
                if (settlements.TryGetValue(key, out var pending)) await SettleAsync(key, pending).ConfigureAwait(false);
                var row = await store.LookupAsync(key, cancellationToken).ConfigureAwait(false);
                if (assertCurrent is not null) await assertCurrent().ConfigureAwait(false);
                if (row is not null && (row.Failure is not null || row.Result.Status == CommandState.Accepted || row.Dispatched && row.Result.Thread is null)) return Result(row);
                cancellationToken.ThrowIfCancellationRequested();
                if (row is null) await CommitAsync(key, new(hash, false, new(input.OperationId, CommandState.Uncertain, CommandAction.Branch))).ConfigureAwait(false);
                else if (!store.ContainsHot(key)) await CommitAsync(key, row).ConfigureAwait(false);
                start = new(TaskCreationOptions.RunContinuationsAsynchronously); task = start.Task; running[key] = task;
            }
        }
        finally { serial.Release(); }
        if (start is not null) _ = CompleteAsync(key, work, start);
        return await task!.WaitAsync(cancellationToken).ConfigureAwait(false);
    }
    private async Task CompleteAsync(string key, Func<BranchCheckpoints, ThreadSummary?, Task<ThreadSummary>> work, TaskCompletionSource<CommandResult> completion)
    {
        CommandResult? result = null; Exception? error = null;
        try { result = await PerformAsync(key, work).ConfigureAwait(false); }
        catch (Exception failure) { error = failure; }
        finally
        {
            await serial.WaitAsync().ConfigureAwait(false);
            try { running.Remove(key); } finally { serial.Release(); }
        }
        if (error is not null) completion.TrySetException(error); else completion.TrySetResult(result!);
    }
    private async Task<CommandResult> PerformAsync(string key, Func<BranchCheckpoints, ThreadSummary?, Task<ThreadSummary>> work)
    {
        try
        {
            ThreadSummary? known;
            await serial.WaitAsync().ConfigureAwait(false);
            try { known = ReceiptStore<BranchOutcome>.CopyResult(store.Hot(key).Result).Thread; }
            finally { serial.Release(); }
            var checkpoints = new BranchCheckpoints(async () =>
            {
                await serial.WaitAsync().ConfigureAwait(false);
                try
                {
                    var row = store.Hot(key);
                    if (row.Dispatched) throw new ApiFault(409, "branch_already_dispatched", "This fork was already dispatched.");
                    await CommitAsync(key, row with { Dispatched = true }).ConfigureAwait(false);
                }
                finally { serial.Release(); }
            }, async thread =>
            {
                await serial.WaitAsync().ConfigureAwait(false);
                try { var row = store.Hot(key); await SettleAsync(key, row with { Result = row.Result with { Thread = thread } }).ConfigureAwait(false); }
                finally { serial.Release(); }
            });
            var result = await work(checkpoints, known).ConfigureAwait(false);
            await serial.WaitAsync().ConfigureAwait(false);
            try { var row = store.Hot(key); await SettleAsync(key, row with { Result = row.Result with { Status = CommandState.Accepted, Thread = result } }).ConfigureAwait(false); }
            finally { serial.Release(); }
        }
        catch (Exception failure)
        {
            if (failure is ApiFault { Code: "branch_storage_unavailable" }) throw;
            await serial.WaitAsync().ConfigureAwait(false);
            try
            {
                var row = store.Hot(key);
                if (failure is ApiFault fault && (!row.Dispatched || row.Result.Thread is null && (failure is BranchNotDispatched || fault.Code is "command_rejected" or "session_in_use")))
                {
                    await SettleAsync(key, row with { Failure = new(fault.Status, fault.Code, fault.Message) }).ConfigureAwait(false);
                    throw;
                }
                // A missing destination stays unknown forever. A durably known
                // destination can retry only its verification/setup path.
            }
            finally { serial.Release(); }
        }
        await serial.WaitAsync().ConfigureAwait(false);
        try { return Result(store.Hot(key)); } finally { serial.Release(); }
    }
    public async ValueTask DisposeAsync()
    {
        Task<CommandResult>[] active;
        await serial.WaitAsync().ConfigureAwait(false);
        try { closing = true; active = running.Values.ToArray(); } finally { serial.Release(); }
        try { await Task.WhenAll(active).ConfigureAwait(false); } catch { /* unresolved destinations remain durably uncertain */ }
        await archive.DisposeAsync().ConfigureAwait(false);
    }
}
