using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.History;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Status;

/// <summary>Tracks eligible quota failures for this PC. The command journal owns each dispatch receipt.</summary>
public sealed class UsageLimitContinuations(IPrivateDocuments documents, ICodexSource source, SourceBoundary boundary,
    DeviceAuthorization authorization, CommandAdmission admission, TurnRetry turns, TimeProvider clock,
    UsageLimitAutoSettings settings, LazyHistoryIndex? history = null)
{
    private const string Document = "usage-limit-continuations.json";
    private const int TerminalLimit = 64;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly HashSet<string> dispatching = new(StringComparer.Ordinal);
    private Dictionary<string, Watch>? watches;
    private string? discoveryEpoch, olderCursor;

    private sealed record Watch(string ThreadId, string TurnId, string Epoch, string AccountEpoch,
        string Status, long? ResetAt, long UpdatedAt, bool Attempted = false, string? QuotaAuthority = null,
        bool ObservedExhaustion = false, bool RequireObservedExhaustion = false, bool Canceled = false);

    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    public bool CanWatch => source is IUsageLimitContinuationSource;

    public async Task<UsageLimitContinuationPage> ReadAsync(string id, string epoch, CancellationToken ct)
    {
        TurnRetry.Validate(id, "_");
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = await LoadAsync(ct).ConfigureAwait(false);
            return Page(Current(all, id, epoch));
        }
        finally { gate.Release(); }
    }

    public async Task<UsageLimitContinuationPage> ScheduleAsync(string id, string turnId, CommandContext context, CancellationToken ct)
    {
        TurnRetry.Validate(id, turnId);
        if (source is not IUsageLimitContinuationSource usage || !source.Capabilities.UsageLimitContinuation)
            throw new ApiFault(501, "not_supported", "Continuing after a usage limit is unavailable for this source.");
        var setting = await settings.ReadAsync(ct).ConfigureAwait(false);
        settings.RequireCurrent(setting);
        return Page(await TrackAsync(new(id, turnId), context, setting, usage, ct, explicitlyScheduled: true).ConfigureAwait(false));
    }

    public async Task<UsageLimitContinuationPage> CancelAsync(string id, string turnId, CommandContext context, CancellationToken ct)
    {
        TurnRetry.Validate(id, turnId);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = await LoadAsync(ct).ConfigureAwait(false);
            context.RequireDispatch();
            var current = Current(all, id, context.Epoch);
            if (current is null || current.TurnId != turnId || current.Status != "waiting") return Page(current);
            if (dispatching.Contains(id)) throw Busy();
            // Stale stays readable by an older Bridge after a rollback. The private
            // cancellation flag keeps discovery from starting this exact turn again.
            await SaveAsync(all, id, current with { Status = "stale", Canceled = true, ResetAt = null, UpdatedAt = Now }).ConfigureAwait(false);
            return new(null);
        }
        finally { gate.Release(); }
    }

    public async Task ProcessAsync(CancellationToken ct)
    {
        if (source is not IUsageLimitContinuationSource usage) return;
        var setting = await settings.ReadAsync(ct).ConfigureAwait(false);
        if (!setting.Enabled) return;
        var epoch = await boundary.EnsureAsync(ct).ConfigureAwait(false);
        if (source.Capabilities.UsageLimitContinuation)
        {
            try { await DiscoverAsync(usage, epoch, setting, ct).ConfigureAwait(false); }
            catch (ApiFault error) when (error.Code != "usage_limit_storage_unavailable")
            {
                olderCursor = null;
                // A failed catalog read must leave existing watches serviceable.
            }
        }
        Watch[] pending;
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try { pending = (await LoadAsync(ct).ConfigureAwait(false)).Values.Where(row => row.Status == "waiting").ToArray(); }
        finally { gate.Release(); }
        if (pending.Length == 0) return;

        foreach (var watch in pending)
        {
            ct.ThrowIfCancellationRequested();
            if (!settings.IsCurrent(setting)) return;
            if (!InScope(watch, epoch) || !source.Capabilities.UsageLimitContinuation)
            {
                await UpdateAsync(watch, "stale", null, ct).ConfigureAwait(false);
                continue;
            }
            await ProcessAsync(watch, usage, setting, ct).ConfigureAwait(false);
        }
    }

    private async Task DiscoverAsync(IUsageLimitContinuationSource usage, string epoch, UsageLimitAutoSetting setting, CancellationToken ct)
    {
        if (discoveryEpoch != epoch) { discoveryEpoch = epoch; olderCursor = null; }
        var head = await usage.DiscoverUsageLimitFailuresAsync(epoch, null, ct).ConfigureAwait(false);
        var cursor = olderCursor;
        var older = cursor is null ? null : await usage.DiscoverUsageLimitFailuresAsync(epoch, cursor, ct).ConfigureAwait(false);
        olderCursor = older is null ? head.NextCursor : older.NextCursor == cursor ? null : older.NextCursor;
        foreach (var target in head.Candidates.Concat(older?.Candidates ?? []).Distinct())
        {
            if (!settings.IsCurrent(setting)) return;
            try
            {
                var context = admission.CaptureHost(epoch, () => settings.RequireCurrent(setting));
                await TrackAsync(target, context, setting, usage, ct).ConfigureAwait(false);
            }
            catch (ApiFault error) when (error.Code is "source_changed" or "usage_limit_auto_disabled") { return; }
            catch (ApiFault error) when (error.Code != "usage_limit_storage_unavailable")
            {
                // Another chat can still be eligible when this one changes.
            }
        }
    }

    private async Task<Watch> TrackAsync(UsageLimitCandidate target, CommandContext context, UsageLimitAutoSetting setting,
        IUsageLimitContinuationSource usage, CancellationToken ct, bool explicitlyScheduled = false)
    {
        var (id, turnId) = target;
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = await LoadAsync(ct).ConfigureAwait(false);
            if (Current(all, id, context.Epoch) is { } prior && prior.TurnId == turnId &&
                (!prior.Canceled || !explicitlyScheduled)) return prior;
        }
        finally { gate.Release(); }

        var readiness = await usage.CheckUsageLimitContinuationAsync(id, turnId, context.Epoch, ct).ConfigureAwait(false);
        await context.Admit().ConfigureAwait(false);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            context.RequireDispatch();
            settings.RequireCurrent(setting);
            var all = await LoadAsync(ct).ConfigureAwait(false);
            var prior = Current(all, id, context.Epoch);
            if (prior?.TurnId == turnId && (!prior.Canceled || !explicitlyScheduled)) return prior;
            if (dispatching.Contains(id)) throw Busy();
            var next = new Watch(id, turnId, context.Epoch, authorization.Identity.AccountEpoch, "waiting",
                FutureReset(readiness.ResetAt), Now, Attempted: prior?.TurnId == turnId && prior.Attempted,
                QuotaAuthority: readiness.QuotaAuthority,
                ObservedExhaustion: readiness.Allowed == false,
                RequireObservedExhaustion: prior?.Status is "resumed" or "uncertain" || prior?.Attempted == true);
            await SaveAsync(all, id, next).ConfigureAwait(false);
            return next;
        }
        finally { gate.Release(); }
    }

    private async Task ProcessAsync(Watch watch, IUsageLimitContinuationSource usage, UsageLimitAutoSetting setting, CancellationToken ct)
    {
        var claimed = false;
        try
        {
            var context = admission.CaptureHost(watch.Epoch, () => settings.RequireCurrent(setting));
            if (watch.Attempted &&
                await turns.ReadUsageLimitContinuationReceiptAsync(watch.ThreadId, watch.TurnId, context, ct).ConfigureAwait(false) is { } receipt)
            {
                await SettleAsync(watch, receipt).ConfigureAwait(false);
                return;
            }
            var readiness = await usage.CheckUsageLimitContinuationAsync(watch.ThreadId, watch.TurnId, watch.Epoch, ct).ConfigureAwait(false);
            if (watch.QuotaAuthority != readiness.QuotaAuthority)
            {
                await UpdateAsync(watch, "stale", null, ct).ConfigureAwait(false);
                return;
            }
            // A key/pool snapshot is a measurement, not an ordinary-usage
            // permission. Observe its exhausted state before trying once.
            if (readiness.Allowed != true || (watch.QuotaAuthority is not null || watch.RequireObservedExhaustion) && !watch.ObservedExhaustion)
            {
                await UpdateAsync(watch, "waiting", FutureReset(readiness.ResetAt), ct,
                    watch.ObservedExhaustion || readiness.Allowed == false).ConfigureAwait(false);
                return;
            }
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (!settings.IsCurrent(setting)) return;
                if (!ReferenceEquals(watches!.GetValueOrDefault(watch.ThreadId), watch) || !dispatching.Add(watch.ThreadId)) return;
                claimed = true;
                if (!watch.Attempted)
                {
                    var attempted = watch with { Attempted = true };
                    await SaveAsync(watches!, watch.ThreadId, attempted).ConfigureAwait(false);
                    watch = attempted;
                }
            }
            finally { gate.Release(); }

            // The journal drains admitted work and keeps unknown outcomes fenced. Do
            // not abandon its result or the in-flight watch when the timer stops.
            ct.ThrowIfCancellationRequested();
            var result = await turns.ContinueAfterUsageLimitAsync(watch.ThreadId, watch.TurnId, context, usage,
                CancellationToken.None, watch.QuotaAuthority).ConfigureAwait(false);
            await SettleAsync(watch, result).ConfigureAwait(false);
        }
        catch (ApiFault error) when (error.Code is "turn_continuation_stale" or "usage_limit_authority_changed" or "not_supported" || error.Status is 403 or 404)
        {
            await UpdateAsync(watch, "stale", null, ct).ConfigureAwait(false);
        }
        catch (ApiFault error) when (error.Code == "source_changed")
        {
            // A transient native reconnect may retain the same source epoch. The
            // outer reconciliation discards changed epochs and revoked devices.
        }
        catch (ApiFault error) when (error.Code == "usage_limit_storage_unavailable") { throw; }
        catch (ApiFault error) when (error.Retryable || error.Status >= 500) { }
        catch (ApiFault)
        {
            await UpdateAsync(watch, "stale", null, ct).ConfigureAwait(false);
        }
        finally
        {
            if (claimed)
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try { dispatching.Remove(watch.ThreadId); }
                finally { gate.Release(); }
            }
        }
    }

    private Task SettleAsync(Watch watch, CommandResult result)
    {
        if (result.Status == CommandState.Accepted) history?.Invalidate(watch.ThreadId);
        return UpdateAsync(watch, result.Status == CommandState.Accepted ? "resumed" : "uncertain", null, CancellationToken.None);
    }

    private async Task UpdateAsync(Watch watch, string status, long? resetAt, CancellationToken ct, bool? observedExhaustion = null)
    {
        var exhausted = observedExhaustion ?? watch.ObservedExhaustion;
        if (watch.Status == status && watch.ResetAt == resetAt && watch.ObservedExhaustion == exhausted) return;
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = watches!;
            if (ReferenceEquals(all.GetValueOrDefault(watch.ThreadId), watch))
                await SaveAsync(all, watch.ThreadId, watch with
                {
                    Status = status, ResetAt = resetAt, UpdatedAt = Now, ObservedExhaustion = exhausted
                }).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private Watch? Current(Dictionary<string, Watch> all, string id, string epoch) =>
        all.TryGetValue(id, out var watch) && InScope(watch, epoch) ? watch : null;

    private bool InScope(Watch watch, string epoch) => watch.Epoch == epoch && watch.AccountEpoch == authorization.Identity.AccountEpoch;
    private long? FutureReset(long? resetAt) => resetAt > Now ? resetAt : null;
    private UsageLimitContinuationPage Page(Watch? watch) => new(watch is null || watch.Canceled ? null :
        new(watch.ThreadId, watch.TurnId, watch.Status, FutureReset(watch.ResetAt)));

    private async Task<Dictionary<string, Watch>> LoadAsync(CancellationToken ct)
    {
        if (watches is not null) return watches;
        try
        {
            var rows = await documents.ReadStreamAsync(Document, async (stream, token) =>
                await JsonSerializer.DeserializeAsync<Watch[]>(stream, ApiJson.Wire, token).ConfigureAwait(false)
                    ?? throw new InvalidDataException("Invalid usage-limit continuation document."), ct).ConfigureAwait(false) ?? [];
            if (rows.Any(row => row is null ||
                !ValidId(row.ThreadId) || !ValidId(row.TurnId) || string.IsNullOrEmpty(row.Epoch) ||
                string.IsNullOrEmpty(row.AccountEpoch) ||
                row.Status is not ("waiting" or "resumed" or "uncertain" or "stale")))
                throw new InvalidDataException("Invalid usage-limit continuation document.");
            return watches = rows.ToDictionary(row => row.ThreadId, StringComparer.Ordinal);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        { throw StorageUnavailable(error); }
    }

    private static bool ValidId(string? value) => value is { Length: > 0 and <= 128 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

    private async Task SaveAsync(Dictionary<string, Watch> all, string id, Watch watch)
    {
        var next = new Dictionary<string, Watch>(all, StringComparer.Ordinal) { [id] = watch };
        foreach (var old in next.Values.Where(row => row.Status != "waiting" && !row.Canceled).OrderByDescending(row => row.UpdatedAt)
            .Skip(TerminalLimit).ToArray())
            next.Remove(old.ThreadId);
        try { await documents.WriteAsync(Document, JsonSerializer.SerializeToUtf8Bytes(next.Values, ApiJson.Wire)).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw StorageUnavailable(error); }
        watches = next;
    }

    private static ApiFault Busy() => new(409, "usage_limit_continuation_busy", "The PC is already starting this continuation. Refresh the chat.", true);
    private static ApiFault StorageUnavailable(Exception error) => new(503, "usage_limit_storage_unavailable",
        "The PC could not read or save usage-limit continuations. Check PC storage and retry.", true, error);
}
