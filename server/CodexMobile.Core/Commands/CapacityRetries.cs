using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.History;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Status;

namespace CodexMobile.Core.Commands;

/// <summary>Schedules exact-turn overload retries; the command journal owns dispatch deduplication.</summary>
public sealed class CapacityRetries(IPrivateDocuments documents, ICodexSource source, SourceBoundary boundary,
    DeviceAuthorization authorization, CommandAdmission admission, TurnRetry turns, TimeProvider clock,
    UsageLimitAutoSettings settings, LazyHistoryIndex? history = null)
{
    private const string Document = "capacity-retries.json";
    private readonly SemaphoreSlim processGate = new(1, 1);
    private readonly SemaphoreSlim gate = new(1, 1);
    private Dictionary<string, Watch>? watches;
    private string? discoveryEpoch, olderCursor;
    private long nextDiscoveryAt;
    private readonly Dictionary<string, long> nextObservationAt = new(StringComparer.Ordinal);

    private sealed record Watch(string ThreadId, string TurnId, string Epoch, string AccountEpoch, string? Owner,
        string Status, int FailureCount, long DueAt, long UpdatedAt, bool Attempted = false);

    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    public bool CanWatch => source is ICapacityRetrySource { SupportsCapacityRetry: true };

    public static TimeSpan DelayAfter(int previousRetries) => previousRetries switch
    {
        <= 0 => TimeSpan.FromSeconds(30),
        1 => TimeSpan.FromMinutes(1),
        2 => TimeSpan.FromMinutes(3),
        _ => TimeSpan.FromMinutes(5)
    };

    public async Task ProcessAsync(CancellationToken ct)
    {
        if (source is not ICapacityRetrySource { SupportsCapacityRetry: true } capacity) return;
        var setting = await settings.ReadAsync(ct).ConfigureAwait(false);
        if (!setting.Enabled) return;
        await processGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!settings.IsCurrent(setting)) return;
            var epoch = await boundary.EnsureAsync(ct).ConfigureAwait(false);
            if (Now >= nextDiscoveryAt)
            {
                nextDiscoveryAt = Now + (long)TimeSpan.FromSeconds(15).TotalMilliseconds;
                try { await DiscoverAsync(capacity, epoch, setting, ct).ConfigureAwait(false); }
                catch (ApiFault error) when (error.Code != "capacity_retry_storage_unavailable")
                { olderCursor = null; }
            }
            Watch[] pending;
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try { pending = (await LoadAsync(ct).ConfigureAwait(false)).Values.Where(row => row.Status is "waiting" or "awaiting").ToArray(); }
            finally { gate.Release(); }

            foreach (var watch in pending)
            {
                ct.ThrowIfCancellationRequested();
                if (!settings.IsCurrent(setting)) return;
                if (!InScope(watch, epoch)) { await UpdateAsync(watch, watch with { Status = "stale", UpdatedAt = Now }, ct); continue; }
                if (watch.Status == "awaiting")
                {
                    if (nextObservationAt.GetValueOrDefault(watch.ThreadId) > Now) continue;
                    nextObservationAt[watch.ThreadId] = Now + (long)TimeSpan.FromSeconds(15).TotalMilliseconds;
                    await ObserveOutcomeAsync(watch, capacity, ct).ConfigureAwait(false);
                }
                else if (Now >= watch.DueAt || watch.Attempted)
                    await RetryAsync(watch, capacity, setting, ct).ConfigureAwait(false);
            }
        }
        finally { processGate.Release(); }
    }

    private async Task DiscoverAsync(ICapacityRetrySource source, string epoch, UsageLimitAutoSetting setting, CancellationToken ct)
    {
        if (discoveryEpoch != epoch) { discoveryEpoch = epoch; olderCursor = null; }
        var head = await source.DiscoverCapacityFailuresAsync(epoch, null, ct).ConfigureAwait(false);
        var cursor = olderCursor;
        var older = cursor is null ? null : await source.DiscoverCapacityFailuresAsync(epoch, cursor, ct).ConfigureAwait(false);
        olderCursor = older is null ? head.NextCursor : older.NextCursor == cursor ? null : older.NextCursor;
        foreach (var candidate in head.Candidates.Concat(older?.Candidates ?? []).Distinct())
        {
            if (!settings.IsCurrent(setting)) return;
            TurnRetry.Validate(candidate.ThreadId, candidate.TurnId);
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var all = await LoadAsync(ct).ConfigureAwait(false);
                var current = Current(all, candidate.ThreadId, epoch);
                if (current is not null && (current.Status is "waiting" or "awaiting" || current.TurnId == candidate.TurnId)) continue;
                var watch = new Watch(candidate.ThreadId, candidate.TurnId, epoch, authorization.Identity.AccountEpoch,
                    candidate.Owner, "waiting", 0, Now + (long)DelayAfter(0).TotalMilliseconds, Now);
                await SaveAsync(all, candidate.ThreadId, watch).ConfigureAwait(false);
            }
            finally { gate.Release(); }
        }
    }

    private async Task RetryAsync(Watch watch, ICapacityRetrySource capacity, UsageLimitAutoSetting setting, CancellationToken ct)
    {
        try
        {
            var context = admission.CaptureHost(watch.Epoch, () => settings.RequireCurrent(setting));
            if (await turns.ReadCapacityRetryReceiptAsync(watch.ThreadId, watch.TurnId, context, ct).ConfigureAwait(false) is { } receipt)
            {
                await SettleAsync(watch, receipt).ConfigureAwait(false);
                return;
            }
            if (Now < watch.DueAt) return;
            var observation = await capacity.ObserveCapacityRetryAsync(watch.ThreadId, watch.TurnId, watch.Epoch, ct).ConfigureAwait(false);
            if (observation.State != CapacityRetryState.SameFailure || observation.TurnId != watch.TurnId || observation.Owner != watch.Owner)
            {
                await UpdateAsync(watch, watch with { Status = "stale", UpdatedAt = Now }, ct);
                return;
            }
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var all = await LoadAsync(ct).ConfigureAwait(false);
                if (!ReferenceEquals(all.GetValueOrDefault(watch.ThreadId), watch)) return;
                if (!watch.Attempted)
                {
                    var attempted = watch with { Attempted = true, UpdatedAt = Now };
                    await SaveAsync(all, watch.ThreadId, attempted).ConfigureAwait(false);
                    watch = attempted;
                }
            }
            finally { gate.Release(); }
            // Once admitted, the journal must settle even if the worker is stopping.
            ct.ThrowIfCancellationRequested();
            var result = await turns.ExecuteAsync(watch.ThreadId, watch.TurnId, context, CancellationToken.None).ConfigureAwait(false);
            await SettleAsync(watch, result).ConfigureAwait(false);
        }
        catch (ApiFault error) when (error.Code is "turn_retry_stale" or "turn_continuation_stale" or "not_supported" || error.Status is 403 or 404)
        { await UpdateAsync(watch, watch with { Status = "stale", UpdatedAt = Now }, CancellationToken.None).ConfigureAwait(false); }
        catch (ApiFault error) when (error.Code == "source_changed") { }
        catch (ApiFault error) when (error.Code == "capacity_retry_storage_unavailable") { throw; }
        catch (ApiFault error) when (error.Retryable || error.Status >= 500) { }
        catch (ApiFault)
        { await UpdateAsync(watch, watch with { Status = "stale", UpdatedAt = Now }, CancellationToken.None).ConfigureAwait(false); }
    }

    private async Task ObserveOutcomeAsync(Watch watch, ICapacityRetrySource capacity, CancellationToken ct)
    {
        try
        {
            var outcome = await capacity.ObserveCapacityRetryAsync(watch.ThreadId, watch.TurnId, watch.Epoch, ct).ConfigureAwait(false);
            if (outcome.Owner != watch.Owner) outcome = outcome with { State = CapacityRetryState.Stale };
            switch (outcome.State)
            {
                case CapacityRetryState.SameFailure:
                case CapacityRetryState.Awaiting:
                    return;
                case CapacityRetryState.Overloaded when outcome.TurnId is { } id && id != watch.TurnId:
                    TurnRetry.Validate(watch.ThreadId, id);
                    await UpdateAsync(watch, watch with { TurnId = id, Status = "waiting", FailureCount = watch.FailureCount + 1,
                        DueAt = Now + (long)DelayAfter(watch.FailureCount + 1).TotalMilliseconds,
                        UpdatedAt = Now, Attempted = false }, ct).ConfigureAwait(false);
                    return;
                case CapacityRetryState.Succeeded:
                    await UpdateAsync(watch, watch with { Status = "succeeded", UpdatedAt = Now }, ct).ConfigureAwait(false);
                    return;
                default:
                    await UpdateAsync(watch, watch with { Status = "stale", UpdatedAt = Now }, ct).ConfigureAwait(false);
                    return;
            }
        }
        catch (ApiFault error) when (error.Code == "source_changed" || error.Retryable || error.Status >= 500) { }
        catch (ApiFault)
        { await UpdateAsync(watch, watch with { Status = "stale", UpdatedAt = Now }, CancellationToken.None).ConfigureAwait(false); }
    }

    private Task SettleAsync(Watch watch, CommandResult result)
    {
        if (result.Status == CommandState.Accepted) history?.Invalidate(watch.ThreadId);
        return UpdateAsync(watch, watch with { Status = result.Status == CommandState.Accepted ? "awaiting" : "uncertain",
            UpdatedAt = Now }, CancellationToken.None);
    }

    private async Task UpdateAsync(Watch old, Watch next, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var all = await LoadAsync(ct).ConfigureAwait(false);
            if (ReferenceEquals(all.GetValueOrDefault(old.ThreadId), old))
            {
                await SaveAsync(all, old.ThreadId, next).ConfigureAwait(false);
                nextObservationAt.Remove(old.ThreadId);
            }
        }
        finally { gate.Release(); }
    }

    private Watch? Current(Dictionary<string, Watch> all, string id, string epoch) =>
        all.TryGetValue(id, out var watch) && InScope(watch, epoch) ? watch : null;
    private bool InScope(Watch watch, string epoch) => watch.Epoch == epoch && watch.AccountEpoch == authorization.Identity.AccountEpoch;

    private async Task<Dictionary<string, Watch>> LoadAsync(CancellationToken ct)
    {
        if (watches is not null) return watches;
        try
        {
            var rows = await documents.ReadStreamAsync(Document, async (stream, token) =>
                await JsonSerializer.DeserializeAsync<Watch[]>(stream, ApiJson.Wire, token).ConfigureAwait(false)
                    ?? throw new InvalidDataException("Invalid capacity retry document."), ct).ConfigureAwait(false) ?? [];
            if (rows.Any(row => row is null || !ValidId(row.ThreadId) || !ValidId(row.TurnId) ||
                string.IsNullOrEmpty(row.Epoch) || string.IsNullOrEmpty(row.AccountEpoch) ||
                row.Owner is { Length: > 256 } || row.FailureCount is < 0 or > 1000000 ||
                row.Status is not ("waiting" or "awaiting" or "succeeded" or "uncertain" or "stale")) ||
                rows.Select(row => row.ThreadId).Distinct(StringComparer.Ordinal).Count() != rows.Length)
                throw new InvalidDataException("Invalid capacity retry document.");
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
        try { await documents.WriteAsync(Document, JsonSerializer.SerializeToUtf8Bytes(next.Values, ApiJson.Wire)).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw StorageUnavailable(error); }
        watches = next;
    }

    private static ApiFault StorageUnavailable(Exception error) => new(503, "capacity_retry_storage_unavailable",
        "The PC could not read or save capacity retries. Check PC storage and retry.", true, error);
}
