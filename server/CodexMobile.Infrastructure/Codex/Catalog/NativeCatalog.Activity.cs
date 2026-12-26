using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Queues;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public sealed partial class NativeCatalog
{
    private static readonly TimeSpan DiscoveryBudget = TimeSpan.FromSeconds(2);
    private const int IdleQueueReadLimit = 2;
    private readonly SemaphoreSlim idleQueueReads = new(IdleQueueReadLimit, IdleQueueReadLimit);
    // Parallel page loads share one budget, leaving capacity for interactive
    // requests even when each page has four phase readers ready.
    private readonly SemaphoreSlim metadataReads = new(8, 8);
    private sealed record ExternalCatalogStatus(Dictionary<string, string> Phases, HashSet<string> Queued);
    // Native observations may retain an earlier phase between background reads.
    // The catalog already has bounded fresh native rows. Only the separate
    // Desktop observations can contribute independent catalog authority.
    private ThreadSummary[] CatalogObservations() => observations is SessionThreadObservations ? [] : observations.Observed();
    private static bool Child(JsonElement row) => CatalogCodec.Field(CatalogCodec.Field(row, "source"), "subAgent").ValueKind != JsonValueKind.Undefined;
    internal static bool Interactive(JsonElement row) => CatalogCodec.Text(CatalogCodec.Field(row, "source")) is "cli" or "vscode" or "appServer";
    private static bool OptionalReadFailure(ApiFault error) => error.Status == 503 && error.Code is "codex_read_failed" or "codex_unavailable" or "source_busy";
    private async Task<JsonElement[]> LoadedAsync(NativeReadScope scope, CancellationToken ct = default,
        IReadOnlySet<string>? wanted = null)
    {
        using var budget = new CancellationTokenSource(DiscoveryBudget, clock);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, budget.Token, ct);
        JsonElement result;
        try { result = await context.ReadAsync(scope, "thread/loaded/list", new { limit = 32 }, canceled.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !lifetime.IsCancellationRequested && !ct.IsCancellationRequested) { context.Check(scope); return []; }
        catch (ApiFault error) when (OptionalReadFailure(error)) { context.Check(scope); return []; }
        var data = CatalogCodec.Field(result, "data");
        if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > 32)
            throw new ApiFault(502, "source_budget_exceeded", "Loaded chat discovery exceeded its source budget.");
        var ids = data.EnumerateArray().Select(CatalogCodec.Text).ToArray();
        if (ids.Any(id => id is null || !CatalogCodec.Identifier(id)) || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
            throw new ApiFault(502, "catalog_source_invalid", "Codex supplied invalid loaded chat identities.");
        var candidates = ids.Select(id => id!).Where(id => wanted is null || wanted.Contains(id)).ToArray();
        var rows = await MetadataAsync(scope, candidates, canceled.Token).ConfigureAwait(false);
        // Keep the ordinary interactive catalog boundary. Child executions
        // remain discoverable through their parent's subagent view.
        return rows.Where(thread => Child(thread) || Interactive(thread)).ToArray();
    }

    private async Task<JsonElement[]> MetadataAsync(NativeReadScope scope, string[] ids, CancellationToken cancellationToken, bool desktopCandidates = false)
    {
        var rows = new JsonElement?[ids.Length]; var admittedBytes = 0;
        // Only the read stage's deadline is optional. Keep Parallel's lifetime
        // separate so expiry cannot mask an observed identity or budget failure.
        await Parallel.ForEachAsync(Enumerable.Range(0, ids.Length), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = lifetime.Token }, async (index, _) =>
        {
            if (cancellationToken.IsCancellationRequested) { lifetime.Token.ThrowIfCancellationRequested(); context.Check(scope); return; }
            JsonElement metadata;
            try
            {
                await metadataReads.WaitAsync(cancellationToken).ConfigureAwait(false);
                try { metadata = await context.ReadAsync(scope, "thread/read", new { threadId = ids[index], includeTurns = false }, cancellationToken).ConfigureAwait(false); }
                finally { metadataReads.Release(); }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && !lifetime.IsCancellationRequested) { context.Check(scope); return; }
            catch (ApiFault error) when (OptionalReadFailure(error) || desktopCandidates && error.Status == 400 && error.Code == "codex_read_failed") { context.Check(scope); return; }
            var bytes = CatalogCodec.Bytes(metadata);
            if (bytes > 1024 * 1024 || Interlocked.Add(ref admittedBytes, bytes) > 4 * 1024 * 1024)
                throw new ApiFault(502, "source_budget_exceeded", "Chat discovery metadata exceeded its source budget.");
            var thread = CatalogCodec.Field(metadata, "thread");
            if (CatalogCodec.Text(CatalogCodec.Field(thread, "id")) != ids[index])
            {
                if (desktopCandidates) return;
                throw new ApiFault(502, "catalog_source_invalid", "Chat discovery metadata did not match its identity.");
            }
            if (desktopCandidates)
            {
                try { CatalogCodec.Thread(thread); }
                catch (ApiFault error) when (error.Code == "catalog_source_invalid") { return; }
            }
            rows[index] = thread.Clone();
        }).ConfigureAwait(false);
        lifetime.Token.ThrowIfCancellationRequested(); context.Check(scope);
        return rows.OfType<JsonElement>().ToArray();
    }

    private async Task<(JsonElement[] Rows, Dictionary<string, string> Phases)> DiscoverExternalActivityAsync(NativeReadScope scope,
        JsonElement[] known, ThreadSummary[] priority, CancellationToken ct = default)
    {
        var capacity = 32 - priority.Length;
        if (desktop is null || capacity == 0) return ([], []);
        var seeds = known.Where(Interactive).Select(row => CatalogCodec.Text(CatalogCodec.Field(row, "id")))
            .OfType<string>().Where(CatalogCodec.Identifier).Distinct(StringComparer.Ordinal).Take(3).ToArray();
        if (seeds.Length == 0) return ([], []);
        var priorityIds = priority.Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
        using var budget = new CancellationTokenSource(DiscoveryBudget, clock);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, budget.Token, ct);
        try
        {
            var listed = await desktop.ExternalActiveThreadIdsAsync(scope, seeds, canceled.Token).ConfigureAwait(false);
            // Recheck a recent row if its first observation did not establish
            // activity. List membership alone supplies no active state.
            var candidates = listed.Where(id => CatalogCodec.Identifier(id) && !priorityIds.Contains(id))
                .Distinct(StringComparer.Ordinal).Take(10).ToArray();
            var metadata = await MetadataAsync(scope, candidates, canceled.Token, desktopCandidates: true).ConfigureAwait(false);
            var confirmed = (await ExternalActivityAsync(scope, metadata.Where(Interactive).ToArray(), canceled.Token, includeIdleQueues: false).ConfigureAwait(false)).Phases;
            var rows = metadata.Where(row => confirmed.GetValueOrDefault(CatalogCodec.Text(CatalogCodec.Field(row, "id"))!)
                is "running" or "waiting").Take(capacity).ToArray();
            return (rows, confirmed);
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !lifetime.IsCancellationRequested && !ct.IsCancellationRequested) { context.Check(scope); return ([], []); }
        catch (ApiFault error) when (OptionalReadFailure(error) || error.Code == "source_budget_exceeded") { context.Check(scope); return ([], []); }
    }

    private async Task<ThreadSummary[]> RefreshFilteredAsync(NativeReadScope scope, ThreadSummary[] rows,
        SessionThreadObservations.CatalogRead? observation,
        IReadOnlyDictionary<string, string>? loadedPhases = null)
    {
        // Membership and cursors remain pinned. Activity belongs to this visible
        // page, not to the thirty-second metadata scan or five-minute snapshot.
        using var budget = new CancellationTokenSource(DiscoveryBudget, clock);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, budget.Token);
        var ids = rows.Select(row => row.Id).Where(id => loadedPhases?.ContainsKey(id) != true).ToArray();
        var native = await MetadataAsync(scope, ids, canceled.Token).ConfigureAwait(false);
        await observations.RefreshCatalogAsync(rows.Select(row => row with { Phase = "unknown" }).ToArray(), scope.Version, lifetime.Token).ConfigureAwait(false);
        context.Check(scope);
        var phases = native.ToDictionary(row => CatalogCodec.Text(CatalogCodec.Field(row, "id"))!, SessionThreadObservations.Phase, StringComparer.Ordinal);
        // A missed optional read has no authority to clear a known activity.
        // An exact notLoaded reply, on the other hand, really means unknown.
        if (observation is not null && phases.Count != ids.Length)
            observation.Missing.UnionWith(ids.Where(id => !phases.ContainsKey(id)));
        var external = await ExternalActivityAsync(scope, native, canceled.Token).ConfigureAwait(false);
        var live = CatalogObservations().ToDictionary(row => row.Id, StringComparer.Ordinal);
        return rows.Select(row =>
        {
            var observed = live.GetValueOrDefault(row.Id);
            var phase = observed?.Phase is "idle" or "running" or "waiting" ? observed.Phase
                : external.Phases.GetValueOrDefault(row.Id) ?? loadedPhases?.GetValueOrDefault(row.Id)
                    ?? phases.GetValueOrDefault(row.Id, "unknown");
            return CatalogCodec.Copy(row) with { Phase = phase, Queued = observed?.Queued == true || external.Queued.Contains(row.Id) };
        }).ToArray();
    }

    private async Task<ExternalCatalogStatus> ExternalActivityAsync(NativeReadScope scope, JsonElement[] rows,
        CancellationToken cancellationToken = default, bool includeIdleQueues = true)
    {
        if (desktop is null) return new([], []);
        using var budget = new CancellationTokenSource(DiscoveryBudget, clock);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, budget.Token, cancellationToken);
        var live = CatalogObservations().Where(row => row.Phase is "running" or "waiting" or "idle").Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
        var unloaded = rows.Where(row => !Child(row))
            .Select(row => (Id: CatalogCodec.Text(CatalogCodec.Field(row, "id")), Thread: row))
            .Where(row => row.Id is not null && CatalogCodec.Identifier(row.Id) && !live.Contains(row.Id))
            // Exact loaded reads precede list rows for the same ID.
            .DistinctBy(row => row.Id, StringComparer.Ordinal)
            .Where(row => CatalogCodec.Text(CatalogCodec.Field(CatalogCodec.Field(row.Thread, "status"), "type")) == "notLoaded")
            .Take(10).ToArray();
        var phases = new string?[unloaded.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, unloaded.Length), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = lifetime.Token }, async (index, _) =>
        {
            if (canceled.IsCancellationRequested) return;
            var row = unloaded[index];
            try { phases[index] = await desktop.ExternalPhaseAsync(row.Id!, scope, row.Thread, null, canceled.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (canceled.IsCancellationRequested && !lifetime.IsCancellationRequested) { }
            catch (ApiFault error) when (OptionalReadFailure(error) || error.Status == 400 && error.Code == "codex_read_failed") { }
        }).ConfigureAwait(false);
        var current = unloaded.Select((row, index) => (Id: row.Id!, Phase: phases[index]))
            .Where(row => row.Phase is "running" or "waiting" or "idle").ToDictionary(row => row.Id, row => row.Phase!, StringComparer.Ordinal);
        var queued = includeIdleQueues
            ? await Task.WhenAll(current.Where(row => row.Value == "idle").Take(IdleQueueReadLimit)
                .Select(row => ReadIdleQueueAsync(scope, row.Key, canceled.Token))).ConfigureAwait(false)
            : [];
        context.Check(scope);
        return new(current, queued.OfType<string>().ToHashSet(StringComparer.Ordinal));
    }

    private async Task<string?> ReadIdleQueueAsync(NativeReadScope scope, string id, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || !idleQueueReads.Wait(0)) return null;
        try
        {
            var queue = await context.ReadAsync(scope, "thread/queue/list", new { threadId = id, limit = 1 }, ct).ConfigureAwait(false);
            var cursor = CatalogCodec.Field(queue, "nextCursor");
            if (cursor.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) &&
                CatalogCodec.Text(cursor) is not { Length: > 0 and <= 8192 }) return null;
            // One current shared row proves queue presence. Keep the queue
            // payload and any absent or unavailable evidence out of the catalog.
            return NativeQueueProjection.Source(queue).Length == 1 ? id : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && !lifetime.IsCancellationRequested) { return null; }
        catch (ApiFault error) when (OptionalReadFailure(error) || error.Code == "source_budget_exceeded" ||
            error.Status == 400 && error.Code == "codex_read_failed") { return null; }
        finally { idleQueueReads.Release(); }
    }

    private Task RefreshObservationsAsync(NativeReadScope scope, JsonElement[] rows)
    {
        if (observations is SessionThreadObservations) return Task.CompletedTask;
        var observed = CatalogObservations();
        var candidates = rows.Where(row => !Child(row)).Select(row =>
        {
            var thread = CatalogCodec.Thread(row);
            return new ThreadSummary(thread.Id, thread.Title, thread.UpdatedAt, "unknown", false, null);
        }).Concat(observed.Where(row => row.Phase is "running" or "waiting" || row.Queued)).Concat(observed)
            .GroupBy(row => row.Id, StringComparer.Ordinal).Select(group => group.First()).Take(32).ToArray();
        return observations.RefreshCatalogAsync(candidates, scope.Version, lifetime.Token);
    }

    private ThreadSummary[] Project(JsonElement[] rows, ExternalCatalogStatus? external,
        IReadOnlyDictionary<string, string>? loadedPhases)
    {
        var live = CatalogObservations().ToDictionary(thread => thread.Id, StringComparer.Ordinal);
        return rows.Where(row => !Child(row)).Select(row =>
        {
            var thread = CatalogCodec.Thread(row); var observed = live.GetValueOrDefault(thread.Id);
            var phase = observed?.Phase is "idle" or "running" or "waiting" ? observed.Phase
                : external?.Phases.GetValueOrDefault(thread.Id) ?? loadedPhases?.GetValueOrDefault(thread.Id)
                    ?? SessionThreadObservations.Phase(row);
            var queued = observed?.Queued == true || external?.Queued.Contains(thread.Id) == true;
            return new ThreadSummary(thread.Id, thread.Title, thread.UpdatedAt, phase, queued, null);
        }).ToArray();
    }

    private ThreadSummary[] Priority(JsonElement[] native, ExternalCatalogStatus? external = null,
        IReadOnlyDictionary<string, string>? loadedPhases = null)
    {
        var children = native.Where(Child).Select(row => CatalogCodec.Text(CatalogCodec.Field(row, "id"))).ToHashSet(StringComparer.Ordinal);
        var rows = CatalogObservations().Concat(Project(native, external, loadedPhases)).GroupBy(row => row.Id, StringComparer.Ordinal).Select(group => group.Last())
            .Where(row => !children.Contains(row.Id) && (row.Phase is "running" or "waiting" || row.Queued)).OrderByDescending(row => row.UpdatedAt).ToArray();
        if (rows.Length > 32) throw new ApiFault(502, "source_budget_exceeded", "Active chat discovery exceeded its response budget.");
        return rows;
    }
}
