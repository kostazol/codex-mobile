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
}

/// <summary>Durable receipts for capacity retries and interrupted continuations across paired devices.</summary>
public sealed class TurnRetry(ITurnRetrySource source, CommandJournal journal)
{
    public static void Validate(string id, string turnId) => ActivityDetailQuery.Validate(id, turnId, "_");
    public async Task<CommandResult> ExecuteAsync(string id, string turnId, CommandContext context, CancellationToken ct, bool continueInterrupted = false)
    {
        Validate(id, turnId);
        var intent = JsonSerializer.SerializeToElement(new { thread = id, turnId, kind = continueInterrupted ? "continue_interrupted_turn" : "retry_turn" }, ApiJson.Wire);
        var operation = LegacyJson.Revision(intent); var scope = context.Epoch + ":turn-retry";
        async Task<CommandResult?> Replay()
        {
            var result = await journal.ReplayTurnRetryAsync(scope, operation, intent, context.Admit, ct).ConfigureAwait(false);
            await context.Admit().ConfigureAwait(false); return result;
        }
        if (await Replay().ConfigureAwait(false) is { } prior) return prior;
        Func<Action, Task> dispatch;
        try
        {
            dispatch = await (continueInterrupted
                ? source.PrepareTurnContinuationAsync(id, turnId, context.Epoch, ct)
                : source.PrepareTurnRetryAsync(id, turnId, context.Epoch, ct)).ConfigureAwait(false);
        }
        catch
        {
            // Another device may have admitted the same intent during preparation.
            if (await Replay().ConfigureAwait(false) is { } concurrent) return concurrent;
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
