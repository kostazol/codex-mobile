using System.Text.Json;
using System.Text.Json.Serialization;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Commands;

public sealed record CommandEffect(CommandAction Action, ThreadSummary? Thread = null);
internal sealed record CommandFailure(int Status, string Code, string Message, bool Retryable = false)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? RequiredAction { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Additional { get; init; }
}
internal sealed record CommandOutcome(string Hash, CommandResult Result) : IReceipt
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? MessageSourceEpoch { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? RetryBeforeDispatch { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Diagnostic { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public CommandFailure? Failure { get; init; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Additional { get; init; }
}

/// <summary>Durable intent before dispatch, exact receipts after it, and persistence-only recovery.</summary>
public sealed class CommandJournal : IAsyncDisposable
{
    private readonly ReceiptStore<CommandOutcome> store;
    private readonly IReceiptArchive archive;
    private readonly SemaphoreSlim serial = new(1, 1);
    private readonly Dictionary<string, Task<CommandResult>> running = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CommandOutcome> settlements = new(StringComparer.Ordinal);
    private bool closing;
    public CommandJournal(IPrivateDocuments documents, IReceiptArchive archive)
    {
        this.archive = archive;
        store = new(documents, archive, "operations", Unavailable);
    }
    private static ApiFault Unavailable() => new(503, "operation_storage_unavailable", "The PC could not verify the operation journal. Check disk storage and retry this same operation.", true);
    private async Task CommitAsync(string key, CommandOutcome row)
    {
        try { await store.CommitAsync(key, row, candidate => running.ContainsKey(candidate) || settlements.ContainsKey(candidate)).ConfigureAwait(false); }
        catch { throw new ApiFault(503, "operation_storage_unavailable", "The PC could not save the operation. Retry this same operation after checking disk storage.", true); }
    }
    private async Task<CommandOutcome> SettleAsync(string key, CommandOutcome row)
    {
        row = ReceiptStore<CommandOutcome>.Snapshot(row);
        settlements[key] = row;
        await CommitAsync(key, row).ConfigureAwait(false); settlements.Remove(key);
        return row;
    }
    private static CommandResult Result(CommandOutcome row)
    {
        if (row.Failure is { } failure) throw new ApiFault(failure.Status, failure.Code, failure.Message, failure.Retryable) { RequiredAction = failure.RequiredAction };
        return ReceiptStore<CommandOutcome>.CopyResult(row.Result);
    }
    private async Task<(CommandOutcome? Row, Task<CommandResult>? Task)> ExistingAsync(string key, string hash, CommandAction action, Func<Task>? assertCurrent)
    {
        var row = await store.LookupAsync(key).ConfigureAwait(false);
        if (assertCurrent is not null) await assertCurrent().ConfigureAwait(false);
        if (row is not null && row.Hash != hash) throw new ApiFault(409, "operation_conflict", "This operation ID belongs to a different request.");
        if (running.TryGetValue(key, out var active)) return (null, active);
        if (settlements.TryGetValue(key, out var pending)) { await SettleAsync(key, pending).ConfigureAwait(false); return (pending, null); }
        return row is not null && !(action == CommandAction.RetryTurn && row.RetryBeforeDispatch == true && row.Failure is not null) ? (row, null) : (null, null);
    }
    public async Task<CommandResult> ExecuteAsync(string scope, string operationId, JsonElement payload, CommandAction action,
        Func<Task<CommandEffect>> work, Func<Task>? assertCurrent = null, CancellationToken cancellationToken = default,
        string? messageSourceEpoch = null)
    {
        var key = LegacyJson.Key(scope, operationId); var hash = LegacyJson.Revision(payload);
        Task<CommandResult>? task; TaskCompletionSource<CommandResult>? start = null; CommandOutcome? reservation = null;
        await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (closing) throw Unavailable();
            await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            var existing = await ExistingAsync(key, hash, action, assertCurrent).ConfigureAwait(false);
            if (existing.Row is not null) return Result(existing.Row);
            task = existing.Task;
            if (task is null)
            {
                if (assertCurrent is not null) await assertCurrent().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                reservation = new(hash, new(operationId, CommandState.Uncertain, action)) { MessageSourceEpoch = messageSourceEpoch };
                await CommitAsync(key, reservation).ConfigureAwait(false);
                start = new(TaskCreationOptions.RunContinuationsAsynchronously); task = start.Task; running[key] = task;
            }
        }
        finally { serial.Release(); }
        // Caller cancellation only stops waiting. The admitted owner action is
        // tracked through its completion source and always settles or stays unknown.
        if (start is not null) _ = CompleteAsync(key, reservation!, work, start);
        return await task!.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    // Unlike ExecuteAsync, a lookup can neither reserve an operation nor
    // publish a volatile settlement. It observes only committed receipts.
    public async Task<CommandResult?> ReadMessageReceiptAsync(string scope, string epoch, string operationId, JsonElement intent, CancellationToken ct)
    {
        var key = LegacyJson.Key(scope, operationId);
        var hash = LegacyJson.Revision(intent);
        await serial.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (closing) throw Unavailable();
            await store.LoadAsync(ct).ConfigureAwait(false);
            var row = await store.LookupAsync(key, ct).ConfigureAwait(false);
            if (row is null || row.MessageSourceEpoch != epoch || row.Hash != hash || row.Result.OperationId != operationId || row.Failure is not null ||
                row.Result.Status != CommandState.Accepted || row.Result.Action is not (CommandAction.Send or CommandAction.Steer or CommandAction.Queue))
                return null;
            return new CommandResult(operationId, CommandState.Accepted, row.Result.Action);
        }
        finally { serial.Release(); }
    }
    private async Task CompleteAsync(string key, CommandOutcome reservation, Func<Task<CommandEffect>> work, TaskCompletionSource<CommandResult> completion)
    {
        CommandResult? result = null; Exception? error = null;
        try { result = await PerformAsync(key, reservation, work).ConfigureAwait(false); }
        catch (Exception failure) { error = failure; }
        finally
        {
            await serial.WaitAsync().ConfigureAwait(false);
            try { running.Remove(key); } finally { serial.Release(); }
        }
        if (error is not null) completion.TrySetException(error); else completion.TrySetResult(result!);
    }
    private async Task<CommandResult> PerformAsync(string key, CommandOutcome reservation, Func<Task<CommandEffect>> work)
    {
        CommandOutcome outcome;
        try
        {
            var effect = await work().ConfigureAwait(false);
            outcome = reservation with { Result = new(reservation.Result.OperationId, CommandState.Accepted, effect.Action) { Thread = effect.Thread } };
        }
        catch (ApiFault failure) when (failure.Code != "command_outcome_unknown")
        {
            outcome = reservation with
            {
                RetryBeforeDispatch = failure is PreDispatchRetry && reservation.Result.Action == CommandAction.RetryTurn ? true : null,
                Failure = new(failure.Status, failure.Code, failure.Message, failure.Retryable) { RequiredAction = failure.RequiredAction }
            };
        }
        catch (ApiFault failure) when (failure.OwnerDiagnostic is "owner_transport" or "owner_error" or "owner_ack_invalid")
        { outcome = reservation with { Diagnostic = failure.OwnerDiagnostic }; }
        catch { return Result(reservation); }
        // Saving the owner outcome is deliberately outside the owner catch.
        await serial.WaitAsync().ConfigureAwait(false);
        try { outcome = await SettleAsync(key, outcome).ConfigureAwait(false); }
        finally { serial.Release(); }
        return Result(outcome);
    }
    public async Task<CommandResult?> ReplayTurnRetryAsync(string scope, string operationId, JsonElement payload,
        Func<Task>? assertCurrent = null, CancellationToken cancellationToken = default)
    {
        await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        (CommandOutcome? Row, Task<CommandResult>? Task) existing;
        try
        {
            if (closing) throw Unavailable(); await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            existing = await ExistingAsync(LegacyJson.Key(scope, operationId), LegacyJson.Revision(payload), CommandAction.RetryTurn, assertCurrent).ConfigureAwait(false);
        }
        finally { serial.Release(); }
        return existing.Task is not null ? await existing.Task.WaitAsync(cancellationToken).ConfigureAwait(false) : existing.Row is not null ? Result(existing.Row) : null;
    }
    public async Task<bool> IsRefusedAsync(string scope, string operationId, string payloadHash, CancellationToken cancellationToken = default)
    {
        var key = LegacyJson.Key(scope, operationId); await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (closing) return false;
            await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (running.ContainsKey(key) || settlements.ContainsKey(key)) return false;
            var row = await store.LookupAsync(key, cancellationToken).ConfigureAwait(false);
            return row?.Hash == payloadHash && row.Result.OperationId == operationId && row.Failure is { Status: >= 400 and < 600, Code: not "command_outcome_unknown" };
        }
        finally { serial.Release(); }
    }
    public async Task<bool> ReconcileQueueAsync(string scope, string operationId, JsonElement payload, CancellationToken cancellationToken = default)
    {
        var key = LegacyJson.Key(scope, operationId); await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (closing) throw Unavailable();
            await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            var row = settlements.GetValueOrDefault(key) ?? await store.LookupAsync(key, cancellationToken).ConfigureAwait(false);
            if (row is null || row.Result.Action != CommandAction.Queue || row.Failure is not null || running.ContainsKey(key)) return false;
            if (row.Hash != LegacyJson.Revision(payload)) throw new ApiFault(409, "operation_conflict", "This operation ID belongs to a different request.");
            if (row.Result.Status != CommandState.Accepted || settlements.ContainsKey(key)) await SettleAsync(key, row with { Result = row.Result with { Status = CommandState.Accepted } }).ConfigureAwait(false);
            return true;
        }
        finally { serial.Release(); }
    }
    public async Task<CommandResult> ConfirmRenameAsync(string scope, string operationId, JsonElement payload, Func<Task> assertCurrent, CancellationToken cancellationToken = default)
    {
        var key = LegacyJson.Key(scope, operationId); await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (closing) throw Unavailable();
            await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            var row = settlements.GetValueOrDefault(key) ?? await store.LookupAsync(key, cancellationToken).ConfigureAwait(false);
            await assertCurrent().ConfigureAwait(false);
            if (row is null || row.Hash != LegacyJson.Revision(payload) || row.Result.Action != CommandAction.Settings || row.Failure is not null || running.ContainsKey(key))
                throw new ApiFault(409, "operation_conflict", "The saved rename request no longer matches.");
            await SettleAsync(key, row with { Result = row.Result with { Status = CommandState.Accepted } }).ConfigureAwait(false);
            return Result(store.Hot(key));
        }
        finally { serial.Release(); }
    }
    private static void RequireArchiveIntent(string operationId, JsonElement payload)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (payload.ValueKind != JsonValueKind.Object || payload.EnumerateObject().Any(field => !names.Add(field.Name)) || names.Count != 4
            || !payload.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String || kind.GetString() != "archive"
            || !payload.TryGetProperty("epoch", out var epoch) || epoch.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(epoch.GetString())
            || !payload.TryGetProperty("thread", out var thread) || thread.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(thread.GetString())
            || !payload.TryGetProperty("operationId", out var operation) || operation.ValueKind != JsonValueKind.String || operation.GetString() != operationId)
            throw new ApiFault(409, "operation_conflict", "The saved archive request no longer matches.");
    }
    public async Task<CommandResult?> TryArchiveReceiptAsync(string scope, string operationId, JsonElement payload,
        Func<Task> assertCurrent, CancellationToken cancellationToken = default)
    {
        RequireArchiveIntent(operationId, payload);
        await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        (CommandOutcome? Row, Task<CommandResult>? Task) existing;
        try
        {
            if (closing) throw Unavailable(); await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            existing = await ExistingAsync(LegacyJson.Key(scope, operationId), LegacyJson.Revision(payload), CommandAction.Settings, assertCurrent).ConfigureAwait(false);
        }
        finally { serial.Release(); }
        var result = existing.Task is not null ? await existing.Task.WaitAsync(cancellationToken).ConfigureAwait(false) : existing.Row is not null ? Result(existing.Row) : null;
        if (result is not null && (result.Action != CommandAction.Settings || result.Thread is not null))
            throw new ApiFault(409, "operation_conflict", "The saved archive request no longer matches.");
        return result;
    }
    public async Task<CommandResult> ConfirmArchiveAsync(string scope, string operationId, JsonElement payload,
        Func<Task> assertCurrent, CancellationToken cancellationToken = default)
    {
        RequireArchiveIntent(operationId, payload);
        var key = LegacyJson.Key(scope, operationId); await serial.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (closing) throw Unavailable(); await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            var row = settlements.GetValueOrDefault(key) ?? await store.LookupAsync(key, cancellationToken).ConfigureAwait(false);
            await assertCurrent().ConfigureAwait(false);
            if (row is null || row.Hash != LegacyJson.Revision(payload) || row.Result.Action != CommandAction.Settings
                || row.Result.Thread is not null || row.Failure is not null || running.ContainsKey(key))
                throw new ApiFault(409, "operation_conflict", "The saved archive request no longer matches.");
            if (row.Result.Status == CommandState.Accepted) return Result(row);
            await SettleAsync(key, row with { Result = row.Result with { Status = CommandState.Accepted } }).ConfigureAwait(false);
            return Result(store.Hot(key));
        }
        finally { serial.Release(); }
    }
    public async ValueTask DisposeAsync()
    {
        Task<CommandResult>[] active;
        await serial.WaitAsync().ConfigureAwait(false);
        try { closing = true; active = running.Values.ToArray(); } finally { serial.Release(); }
        try { await Task.WhenAll(active).ConfigureAwait(false); } catch { /* durable reservations retain unresolved outcomes */ }
        await archive.DisposeAsync().ConfigureAwait(false);
    }
}
