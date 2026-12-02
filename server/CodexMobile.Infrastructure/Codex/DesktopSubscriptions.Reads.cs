using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class DesktopSubscriptions
{
    // Acquire current owner status before returning a catalog. This follows only
    // compact runtime snapshots; it never opens, resumes or reads chat history.
    public Task RefreshCatalogAsync(ThreadSummary[] threads, CancellationToken ct)
    {
        foreach (var thread in threads) Track(thread with { Phase = "unknown" });
        var connection = client.CaptureState();
        Interest[] entries;
        lock (gate) entries = threads.Select(thread => interests.GetValueOrDefault(thread.Id)).OfType<Interest>().Distinct().ToArray();
        return Task.WhenAll(entries.Select(async entry =>
        {
            await Follow(entry).WaitAsync(ct).ConfigureAwait(false);
            bool waiting;
            lock (gate) waiting = Active(entry) && entry.Generation == connection.Generation && entry.Owner is not null && entry.Summary is null;
            if (waiting) await WaitSummaryAsync(entry, connection.Generation, TimeSpan.FromMilliseconds(1000), false, ct).ConfigureAwait(false);
        }));
    }
    private static ApiFault StateUnavailable() => new(503, "desktop_state_unavailable", "The current session connection could not be confirmed. Refresh before sending.", true);
    private void Verify(long generation)
    {
        var current = client.CaptureState(); lock (gate) if (closed || !current.Available || current.Generation != generation) throw StateUnavailable();
    }
    private Interest Foreground(string id, DesktopConnectionState connection)
    {
        lock (gate)
        {
            if (closed) throw StateUnavailable();
            if (!interests.TryGetValue(id, out var entry))
            {
                if (interests.Count >= 32)
                {
                    var cold = interests.Values.MinBy(value => value.ForegroundOrder)!;
                    interests.Remove(cold.Thread.Id); Stop(cold); Invalidate(cold); ForgetFollowing(cold, connection);
                }
                entry = new(new(id, "Chat", clock.GetUtcNow().ToUnixTimeMilliseconds(), "unknown", false, null))
                { Unfollowing = cleanupByThread.GetValueOrDefault(id, Task.CompletedTask) };
                interests.Add(id, entry);
            }
            entry.ForegroundOrder = ++foregroundOrder; return entry;
        }
    }
    private async Task<JsonObject?> RecoverSummaryAsync(Interest entry, long generation, CancellationToken ct)
    {
        await entry.Fresh.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            RequireCompatible(entry.Thread.Id, generation);
            lock (gate) if (entry.Summary is not null) return Clone(entry.Summary);
            await Follow(entry).WaitAsync(ct).ConfigureAwait(false);
            RequireCompatible(entry.Thread.Id, generation);
            lock (gate)
            {
                if (!Active(entry) || entry.Generation != generation) throw StateUnavailable();
                if (entry.Summary is not null) return Clone(entry.Summary);
                // A previous failed follow can be in backoff. A foreground
                // read gets one fresh, serialized snapshot; polling a healthy
                // subscription does not refollow or download history again.
                Invalidate(entry); entry.Sequence++; entry.AcceptedSequence = -1; entry.HasRetry = false; entry.Attempts = 0;
            }
            await Follow(entry, true).WaitAsync(ct).ConfigureAwait(false);
            return Clone(await WaitSummaryAsync(entry, generation, TimeSpan.FromMilliseconds(2500), false, ct).ConfigureAwait(false));
        }
        finally { entry.Fresh.Release(); }
    }
    public async Task<DesktopOwnerObservation> OwnerSettingsAsync(string id, CancellationToken cancellationToken)
    {
        if (!Identifier(id)) throw ApiFault.InvalidRequest();
        var connection = client.CaptureState();
        if (!connection.Available) throw new ApiFault(503, "desktop_unavailable", "Open Codex Desktop and retry.");
        string? owner = null;
        Interest? previous; long previousOwnership, previousVersion, previousDiscovery;
        lock (gate)
        {
            previous = interests.GetValueOrDefault(id); previousOwnership = previous?.OwnershipVersion ?? -1;
            previousVersion = previous?.Version ?? -1; previousDiscovery = previous?.DiscoveryVersion ?? -1;
        }
        try
        {
            var discovered = await client.RequestAsync(DesktopOperation.DiscoverOwner, new { hostId = "local", conversationId = id }, null, cancellationToken, connection.Generation).ConfigureAwait(false);
            Verify(connection.Generation);
            if (DesktopStatusProjection.Text(discovered["resultType"]) != "success" || DesktopStatusProjection.Text(discovered["handledByClientId"]) is not { Length: > 0 and <= 2048 } found)
            {
                lock (gate)
                {
                    if (previous is not null && Active(previous) && previous.OwnershipVersion == previousOwnership &&
                        previous.Version == previousVersion && previous.DiscoveryVersion == previousDiscovery)
                    { ForgetFollowing(previous, connection); Invalidate(previous, true); }
                }
                throw StateUnavailable();
            }
            owner = found;
            var entry = Foreground(id, connection); long ownerVersion;
            lock (gate)
            {
                if (!Active(entry)) throw StateUnavailable();
                if (entry.Owner is not null && entry.Owner != owner)
                { ForgetFollowing(entry, connection); Invalidate(entry, true); entry.HasRetry = false; entry.Attempts = 0; }
                BindOwner(entry, owner, connection.Generation);
                ownerVersion = entry.OwnershipVersion;
            }
            RequireCompatible(id, connection.Generation, owner);
            var response = await client.RequestAsync(DesktopOperation.ReadModelSettings, new { conversationId = id }, owner, cancellationToken, connection.Generation).ConfigureAwait(false);
            Verify(connection.Generation);
            RequireCompatible(id, connection.Generation, owner);
            if (DesktopStatusProjection.Text(response["resultType"]) != "success" || response["result"] is not JsonObject body || body["settings"] is not JsonObject modelSettings) throw StateUnavailable();
            JsonObject? observed; int streamVersion;
            lock (gate)
            {
                interests.TryGetValue(id, out var current);
                if (!ReferenceEquals(current, entry) || entry.OwnershipVersion != ownerVersion || entry.Owner != owner) throw StateUnavailable();
                observed = entry.Generation == connection.Generation ? Clone(entry.Summary) : null;
                streamVersion = observed is null ? 0 : entry.StreamVersion;
            }
            if (observed is null)
            {
                await RecoverSummaryAsync(entry, connection.Generation, cancellationToken).ConfigureAwait(false);
                Verify(connection.Generation);
                lock (gate)
                {
                    if (!Active(entry) || entry.OwnershipVersion != ownerVersion || entry.Owner != owner) throw StateUnavailable();
                    observed = Clone(entry.Summary); streamVersion = observed is null ? 0 : entry.StreamVersion;
                }
            }
            var settings = (JsonObject)modelSettings.DeepClone();
            foreach (var pair in DesktopStatusProjection.Speed(observed?["latestThreadSettings"])) settings[pair.Key] = pair.Value?.DeepClone();
            if (DesktopStatusProjection.Collaboration(observed?["latestCollaborationMode"]) is { } collaboration) settings["collaborationModeObservation"] = collaboration;
            if (observed is not null) settings["permissionObservation"] = new JsonObject { ["current"] = observed["currentPermissions"]?.DeepClone(), ["latest"] = observed["latestThreadSettings"]?.DeepClone() };
            var mode = DesktopStatusProjection.Text(DesktopStatusProjection.Field(observed?["latestCollaborationMode"], "mode"));
            var activeTurn = (observed?["turns"] as JsonArray)?.LastOrDefault(turn => DesktopStatusProjection.Text(DesktopStatusProjection.Field(turn, "status")) == "inProgress");
            var selectedOwner = owner;
            return new(id, owner, settings, string.IsNullOrEmpty(mode) ? "default" : mode, DesktopStatusProjection.Text(DesktopStatusProjection.Field(activeTurn, "turnId")), connection.Generation, () =>
            {
                var state = client.CaptureState();
                lock (gate) return !closed && state.Available && state.Generation == connection.Generation && Active(entry) && entry.OwnershipVersion == ownerVersion && entry.Owner == selectedOwner;
            }, streamVersion, () =>
            {
                var state = client.CaptureState();
                lock (gate) return !closed && state.Available && state.Generation == connection.Generation && Active(entry) && entry.OwnershipVersion == ownerVersion && entry.Owner == selectedOwner &&
                    entry.Summary is not null && entry.StreamVersion == streamVersion;
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (DesktopCompatibilityFault)
        {
            Verify(connection.Generation);
            if (CompatibilityFailure(id, connection.Generation, owner) is { } current) throw current;
            throw StateUnavailable();
        }
        catch { if (owner is not null) throw StateUnavailable(); throw new ApiFault(409, "desktop_owner_unavailable", "No active session connection was found."); }
    }
    private async Task<JsonObject?> WaitSummaryAsync(Interest entry, long generation, TimeSpan budget, bool required, CancellationToken cancellationToken)
    {
        var started = clock.GetTimestamp();
        while (true)
        {
            var connection = client.CaptureState(); Task changed;
            lock (gate)
            {
                if (!connection.Available || connection.Generation != generation || !Active(entry)) { if (required) throw StateUnavailable(); return null; }
                if (CompatibilityFailure(entry, connection) is { } incompatible) throw incompatible;
                if (entry.Summary is not null) return entry.Summary;
                changed = entry.Changed.Task;
            }
            var remaining = budget - clock.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero) { if (required) throw StateUnavailable(); return null; }
            try { await changed.WaitAsync(remaining, clock, cancellationToken).ConfigureAwait(false); }
            catch (TimeoutException) { if (required) throw StateUnavailable(); return null; }
        }
    }
    public async Task<DesktopPendingObservation> PendingInputsAsync(string id, bool fresh, CancellationToken cancellationToken)
    {
        var owner = await OwnerSettingsAsync(id, cancellationToken).ConfigureAwait(false); Interest? entry;
        if (DesktopStatusProjection.Text(owner.Settings["resumeState"]) != "resumed") throw new ApiFault(409, "desktop_state_unavailable", "The session is not ready for a response.", true);
        lock (gate) interests.TryGetValue(id, out entry);
        if (entry is null) return new(owner.Owner, null, [], "unknown", false, () => false);
        bool refresh; lock (gate) refresh = fresh || entry.Summary?["requests"] is JsonArray requests && requests.Any(request => DesktopStatusProjection.Text(DesktopStatusProjection.Field(request, "method")) is null);
        if (refresh) await entry.Fresh.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (refresh)
            {
                await Follow(entry).WaitAsync(cancellationToken).ConfigureAwait(false);
                lock (gate) { if (!Active(entry)) throw StateUnavailable(); Invalidate(entry); entry.Sequence++; entry.AcceptedSequence = -1; entry.HasRetry = false; entry.Attempts = 0; }
                await Follow(entry, true).WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        await WaitSummaryAsync(entry, owner.Generation, TimeSpan.FromMilliseconds(2500), true, cancellationToken).ConfigureAwait(false);
        var connection = client.CaptureState();
        lock (gate)
        {
            if (!connection.Available || connection.Generation != owner.Generation || !Active(entry) || entry.Owner != owner.Owner || entry.Generation != owner.Generation || entry.Summary is not { } snapshot || DesktopStatusProjection.Text(snapshot["resumeState"]) != "resumed") throw StateUnavailable();
            var version = entry.Version;
            var requests = snapshot["requests"] is JsonArray current ? (JsonArray)current.DeepClone() : new();
            var active = DesktopStatusProjection.Text(DesktopStatusProjection.Field(snapshot["threadRuntimeStatus"], "type")) == "active" || snapshot["turns"] is JsonArray turns && turns.Any(turn => DesktopStatusProjection.Text(DesktopStatusProjection.Field(turn, "status")) == "inProgress");
            return new(owner.Owner, entry.Revision, requests, DesktopStatusProjection.Phase(snapshot), active, () => Current(entry, owner.Owner, owner.Generation, version));
        }
        }
        finally { if (refresh) entry.Fresh.Release(); }
    }
    public async Task<JsonObject?> TokenUsageAsync(ThreadSummary thread, CancellationToken cancellationToken)
    {
        Track(thread); Interest? entry; lock (gate) interests.TryGetValue(thread.Id, out entry);
        if (entry is null) return null;
        await Follow(entry).WaitAsync(cancellationToken).ConfigureAwait(false);
        var connection = client.CaptureState();
        var snapshot = await WaitSummaryAsync(entry, connection.Generation, TimeSpan.FromMilliseconds(700), false, cancellationToken).ConfigureAwait(false);
        return DesktopStatusProjection.TokenUsage(snapshot?["latestTokenUsageInfo"]);
    }
}
