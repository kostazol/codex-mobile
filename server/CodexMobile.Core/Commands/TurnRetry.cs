using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.History;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Commands;

public sealed record CommandContext(string Epoch, string Scope, Func<Task> Admit, Action Check, Action? DispatchCheck = null)
{
    // Host stopping forbids new bytes, but cannot invalidate an acknowledged
    // effect while its durable receipt is still being settled/read back.
    public void RequireDispatch() { Check(); DispatchCheck?.Invoke(); }
}

/// <summary>Captured device/source authority, independent of a request or its disconnected caller.</summary>
public sealed class CommandAdmission(SourceBoundary source, DeviceAuthorization authorization, CommandRuntime? runtime = null)
{
    public CommandContext CaptureHost(string epoch, Action verifySetting)
    {
        var host = authorization.Identity.AccountEpoch;
        var snapshot = source.CaptureSnapshot(epoch);
        void Check()
        {
            snapshot?.RequireCurrent();
            if (authorization.Identity.AccountEpoch != host) throw ApiFault.SourceChanged();
        }
        async Task Admit() { await source.RequireCommandAsync(epoch, CancellationToken.None).ConfigureAwait(false); Check(); }
        void CheckDispatch() { runtime?.RequireOpen(); verifySetting(); }
        Check(); return new(epoch, host, Admit, Check, CheckDispatch);
    }
    // Trusted PC recovery names an existing paired device; it neither borrows
    // nor creates a phone access token, and still observes explicit revocation.
    public CommandContext CapturePairedDevice(string epoch, string device)
    {
        var boundary = authorization.Identity.AccountEpoch + ":" + device; var snapshot = source.CaptureSnapshot(epoch);
        void Check()
        {
            snapshot?.RequireCurrent();
            if (authorization.Identity.AccountEpoch + ":" + device != boundary || !authorization.Devices().Any(value => value.Id == device)) throw ApiFault.SourceChanged();
        }
        async Task Admit() { await source.RequireCommandAsync(epoch, CancellationToken.None).ConfigureAwait(false); Check(); }
        Check(); return new(epoch, boundary, Admit, Check, runtime is null ? null : runtime.RequireOpen);
    }
    public CommandContext Capture(string epoch, string device, string accessToken)
    {
        var boundary = authorization.Identity.AccountEpoch + ":" + device;
        var snapshot = source.CaptureSnapshot(epoch);
        void Check()
        {
            snapshot?.RequireCurrent();
            if (authorization.Authorize(accessToken) != device || authorization.Identity.AccountEpoch + ":" + device != boundary) throw ApiFault.SourceChanged();
        }
        async Task Admit() { await source.RequireCommandAsync(epoch, CancellationToken.None).ConfigureAwait(false); Check(); }
        Check(); return new(epoch, boundary, Admit, Check, runtime is null ? null : runtime.RequireOpen);
    }
}

public interface ITurnRetrySource
{
    Task<Func<Action, Task>> PrepareTurnRetryAsync(string id, string turnId, string epoch, CancellationToken ct);
    Task<Func<Action, Task>> PrepareTurnContinuationAsync(string id, string turnId, string epoch, CancellationToken ct) =>
        Task.FromException<Func<Action, Task>>(new ApiFault(501, "not_supported", "Continuing an interrupted turn is unavailable for this session."));
    Task<Func<Action, Task>> PrepareManualUsageLimitContinuationAsync(string id, string turnId, string epoch, CancellationToken ct) =>
        Task.FromException<Func<Action, Task>>(new ApiFault(501, "not_supported", "Continuing a quota-failed turn is unavailable for this session."));
}

/// <summary>Durable receipts for capacity retries and interrupted continuations across paired devices.</summary>
public sealed class TurnRetry(ITurnRetrySource source, CommandJournal journal)
{
    private const string UsageLimitContinuation = "continue_after_usage_limit";

    public static void Validate(string id, string turnId) => ActivityDetailQuery.Validate(id, turnId, "_");
    public Task<CommandResult> ExecuteAsync(string id, string turnId, CommandContext context, CancellationToken ct, bool continueInterrupted = false) =>
        ExecuteAsync(id, turnId, context, ct, continueInterrupted ? "continue_interrupted_turn" : "retry_turn", continueInterrupted
            ? source.PrepareTurnContinuationAsync : source.PrepareTurnRetryAsync);

    public Task<CommandResult> ContinueAfterUsageLimitAsync(string id, string turnId, CommandContext context,
        IUsageLimitContinuationSource usage, CancellationToken ct, string? quotaAuthority = null) =>
        ExecuteAsync(id, turnId, context, ct, UsageLimitContinuation,
            (thread, turn, epoch, token) => usage.PrepareUsageLimitContinuationAsync(thread, turn, epoch, token, quotaAuthority));

    public Task<CommandResult> ContinueUsageLimitManuallyAsync(string id, string turnId, CommandContext context, CancellationToken ct) =>
        ExecuteAsync(id, turnId, context, ct, UsageLimitContinuation, source.PrepareManualUsageLimitContinuationAsync);

    public Task<CommandResult?> ReadUsageLimitContinuationReceiptAsync(string id, string turnId, CommandContext context, CancellationToken ct) =>
        ReplayAsync(id, turnId, context, ct, UsageLimitContinuation);

    public Task<CommandResult?> ReadCapacityRetryReceiptAsync(string id, string turnId, CommandContext context, CancellationToken ct) =>
        ReplayAsync(id, turnId, context, ct, "retry_turn");

    private static JsonElement Intent(string id, string turnId, string kind)
    {
        Validate(id, turnId);
        return JsonSerializer.SerializeToElement(new { thread = id, turnId, kind }, ApiJson.Wire);
    }

    private Task<CommandResult?> ReplayAsync(string id, string turnId, CommandContext context, CancellationToken ct, string kind)
    {
        var intent = Intent(id, turnId, kind);
        return ReplayAsync(context.Epoch + ":turn-retry", LegacyJson.Revision(intent), intent, context, ct);
    }

    private async Task<CommandResult?> ReplayAsync(string scope, string operation, JsonElement intent, CommandContext context, CancellationToken ct)
    {
        var result = await journal.ReplayTurnRetryAsync(scope, operation, intent, context.Admit, ct).ConfigureAwait(false);
        await context.Admit().ConfigureAwait(false);
        return result;
    }

    private async Task<CommandResult> ExecuteAsync(string id, string turnId, CommandContext context, CancellationToken ct, string kind,
        Func<string, string, string, CancellationToken, Task<Func<Action, Task>>> prepare)
    {
        var intent = Intent(id, turnId, kind);
        var operation = LegacyJson.Revision(intent);
        var scope = context.Epoch + ":turn-retry";
        if (await ReplayAsync(scope, operation, intent, context, ct).ConfigureAwait(false) is { } prior) return prior;
        Func<Action, Task> dispatch;
        try
        {
            dispatch = await prepare(id, turnId, context.Epoch, ct).ConfigureAwait(false);
        }
        catch
        {
            // Another device may have admitted the same intent during preparation.
            if (await ReplayAsync(scope, operation, intent, context, ct).ConfigureAwait(false) is { } concurrent) return concurrent;
            throw;
        }
        return await journal.ExecuteAsync(scope, operation, intent, CommandAction.RetryTurn, async () =>
        {
            try { await context.Admit().ConfigureAwait(false); }
            catch (Exception error) { throw PreDispatchRetry.From(error); }
            await dispatch(context.RequireDispatch).ConfigureAwait(false); return new(CommandAction.RetryTurn);
        }, context.Admit, ct).ConfigureAwait(false);
    }
}
