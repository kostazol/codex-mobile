using System.Text.Json;
using System.Text.Json.Serialization;
using System.Runtime.ExceptionServices;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex.Catalog;
using CodexMobile.Infrastructure.Codex.Observation;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Chats;

public interface IChatProjectMemberships : IAsyncDisposable
{
    Task<DesktopProjectTarget> PrepareAsync(NativeReadScope scope, string projectId, CancellationToken ct);
    Task<DesktopProjectTarget> PrepareAsync(NativeReadScope scope, string nativeProjectId, string verifiedDesktopProjectId, CancellationToken ct) =>
        PrepareAsync(scope, nativeProjectId, ct);
    Task RecordAsync(NativeReadScope scope, DesktopProjectTarget target, string threadId, string operationId, CommandContext authority, CancellationToken ct);
}

/// <summary>Durable project intent for Mobile creations, applied by Desktop after the first real turn.</summary>
public sealed class DesktopProjectMemberships : IChatProjectMemberships
{
    public const string DocumentPath = "desktop-project-memberships.json";
    public const string AvailabilityDocumentPath = "desktop-project-availability.json";
    private const int MaximumRows = 1000;
    private sealed record Pending(string Epoch, string ThreadId, string NativeProjectId, string? DesktopProjectId, string OperationId, bool Dispatched = false, string? DesktopOwner = null,
        [property: JsonIgnore] bool AvailabilityAnnounced = false, [property: JsonIgnore] bool AvailabilityNeedsReadback = false);
    private sealed record Document(int Schema, Pending[] Rows);
    private sealed record Availability(string Epoch, string ThreadId, string OperationId, bool Reconciled = false);
    private sealed record AvailabilityDocument(int Schema, Availability[] Rows);
    private sealed record AliasTarget(DesktopProjectTarget Target, IReadOnlyDictionary<string, string> Aliases);
    private readonly NativeSourceContext source;
    private readonly IProjectStateReader state;
    private readonly IPrivateDocuments documents;
    private readonly IDesktopProjectTools tools;
    private readonly IDesktopThreadAvailability? availability;
    private readonly Action failed;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim storeGate = new(1, 1), syncGate = new(1, 1);
    private readonly NativeActionLifetime actions = new();
    private readonly TimeProvider clock;
    private readonly object workerGate = new();
    private Task worker = Task.CompletedTask;
    private bool started;
    private Dictionary<string, Pending> rows = new(StringComparer.Ordinal);
    private Dictionary<string, Availability> announcements = new(StringComparer.Ordinal);
    private bool loaded, poisoned;
    private int offset;

    public DesktopProjectMemberships(NativeSourceContext source, IProjectStateReader state, IPrivateDocuments documents, IDesktopProjectTools tools,
        TimeProvider clock, Action? failed = null, bool runWorker = true, IDesktopThreadAvailability? availability = null)
    {
        this.source = source; this.state = state; this.documents = documents; this.tools = tools; this.clock = clock; this.failed = failed ?? (() => { });
        this.availability = availability;
        if (runWorker) Start();
    }

    public void Start()
    {
        lock (workerGate)
        {
            if (lifetime.IsCancellationRequested) throw ApiFault.SourceChanged();
            if (!started) { started = true; worker = Task.Run(() => RunAsync(clock)); }
        }
    }

    private static ApiFault StorageUnavailable() => new(503, "project_membership_storage_unavailable", "The PC could not save this chat's project synchronization. Check storage before creating another chat.", true);
    private async Task LoadAsync(CancellationToken ct)
    {
        if (poisoned) throw StorageUnavailable();
        if (loaded) return;
        try
        {
            var bytes = await documents.ReadAsync(DocumentPath, 1024 * 1024, ct).ConfigureAwait(false);
            if (bytes is not null)
            {
                var document = JsonSerializer.Deserialize<Document>(bytes, ApiJson.Requests);
                if (document is not { Schema: 1 } || document.Rows is null || document.Rows.Length > MaximumRows) throw StorageUnavailable();
                var restored = new Dictionary<string, Pending>(StringComparer.Ordinal);
                foreach (var row in document.Rows)
                {
                    if (row is null || !Identifier(row.ThreadId) || !Identifier(row.NativeProjectId) || row.DesktopProjectId is not null && !Identifier(row.DesktopProjectId) ||
                        row.DesktopOwner is not null && (row.DesktopOwner.Length != 64 || !row.DesktopOwner.All(char.IsAsciiHexDigit)) ||
                        string.IsNullOrEmpty(row.Epoch) || row.Epoch.Length > 128 || row.Epoch.Any(char.IsControl) || !Guid.TryParse(row.OperationId, out _) || !restored.TryAdd(row.ThreadId, row)) throw StorageUnavailable();
                }
                rows = restored;
            }
            var availabilityBytes = await documents.ReadAsync(AvailabilityDocumentPath, 1024 * 1024, ct).ConfigureAwait(false);
            if (availabilityBytes is not null)
            {
                var document = JsonSerializer.Deserialize<AvailabilityDocument>(availabilityBytes, ApiJson.Requests);
                if (document is not { Schema: 1 } || document.Rows is null || document.Rows.Length > MaximumRows) throw StorageUnavailable();
                var restored = new Dictionary<string, Availability>(StringComparer.Ordinal);
                foreach (var item in document.Rows)
                {
                    if (item is null || !Identifier(item.ThreadId) || string.IsNullOrEmpty(item.Epoch) || item.Epoch.Length > 128 ||
                        item.Epoch.Any(char.IsControl) || !Guid.TryParse(item.OperationId, out _) || !restored.TryAdd(item.ThreadId, item)) throw StorageUnavailable();
                }
                announcements = restored.Where(item => rows.TryGetValue(item.Key, out var row) && row.Epoch == item.Value.Epoch && row.OperationId == item.Value.OperationId)
                    .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
                foreach (var item in announcements.Values)
                    rows[item.ThreadId] = rows[item.ThreadId] with { AvailabilityAnnounced = true, AvailabilityNeedsReadback = !item.Reconciled };
            }
            loaded = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { throw StorageUnavailable(); }
    }
    private async Task SaveAsync(Dictionary<string, Pending> next, CancellationToken ct)
    {
        if (poisoned) throw StorageUnavailable();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, next.Values.ToArray()), ApiJson.Wire);
        if (next.Count > MaximumRows || bytes.Length > 1024 * 1024) throw StorageUnavailable();
        try { await documents.WriteAsync(DocumentPath, bytes, ct).ConfigureAwait(false); }
        catch { poisoned = true; throw StorageUnavailable(); }
        rows = next;
    }
    private async Task ChangeAsync(Pending expected, Pending? replacement, CancellationToken ct, Action? verify = null)
    {
        await storeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await LoadAsync(ct).ConfigureAwait(false);
            if (!rows.TryGetValue(expected.ThreadId, out var current) || current != expected) throw ApiFault.SourceChanged();
            var next = new Dictionary<string, Pending>(rows, StringComparer.Ordinal);
            if (replacement is null) next.Remove(expected.ThreadId); else next[expected.ThreadId] = replacement;
            verify?.Invoke();
            await SaveAsync(next, ct).ConfigureAwait(false);
        }
        finally { storeGate.Release(); }
    }

    private async Task<Pending> StoreAvailabilityAsync(Pending expected, bool announced, bool reconciled, CancellationToken ct)
    {
        await storeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await LoadAsync(ct).ConfigureAwait(false);
            if (!rows.TryGetValue(expected.ThreadId, out var current) || current != expected) throw ApiFault.SourceChanged();
            var next = announcements.Where(item => rows.TryGetValue(item.Key, out var row) && row.Epoch == item.Value.Epoch && row.OperationId == item.Value.OperationId)
                .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal);
            if (announced) next[expected.ThreadId] = new(expected.Epoch, expected.ThreadId, expected.OperationId, reconciled);
            else next.Remove(expected.ThreadId);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new AvailabilityDocument(1, next.Values.ToArray()), ApiJson.Wire);
            if (next.Count > MaximumRows || bytes.Length > 1024 * 1024) throw StorageUnavailable();
            try { await documents.WriteAsync(AvailabilityDocumentPath, bytes, ct).ConfigureAwait(false); }
            catch { poisoned = true; throw StorageUnavailable(); }
            announcements = next;
            var updated = expected with { AvailabilityAnnounced = announced, AvailabilityNeedsReadback = announced && !reconciled };
            rows[expected.ThreadId] = updated;
            return updated;
        }
        finally { storeGate.Release(); }
    }

    public Task<DesktopProjectTarget> PrepareAsync(NativeReadScope scope, string projectId, CancellationToken ct) =>
        PrepareCoreAsync(scope, projectId, null, ct);

    public Task<DesktopProjectTarget> PrepareAsync(NativeReadScope scope, string nativeProjectId, string verifiedDesktopProjectId, CancellationToken ct) =>
        PrepareCoreAsync(scope, nativeProjectId, verifiedDesktopProjectId, ct);

    private Task<DesktopProjectTarget> PrepareCoreAsync(NativeReadScope scope, string nativeProjectId, string? desktopProjectId, CancellationToken ct) => actions.Run(async owned =>
    {
        source.Check(scope);
        var saved = await state.ReadAsync(owned).ConfigureAwait(false);
        var target = desktopProjectId is null ? DesktopProjectIdentity.Resolve(saved, state.ProfileHome, nativeProjectId, scope.AccountId)
            : (await ReadAliasAsync(scope, saved, nativeProjectId, desktopProjectId, owned).ConfigureAwait(false))?.Target ?? throw DesktopProjectIdentity.Unavailable();
        await source.RequireAsync(scope, owned).ConfigureAwait(false);
        if (desktopProjectId is not null && scope.VerifiedLocalCodexLb &&
            !DesktopProjectIdentity.MatchesAliasProfile(saved, await state.ReadAsync(owned).ConfigureAwait(false), scope, target.DesktopOwner))
            throw DesktopProjectIdentity.Unavailable();
        await storeGate.WaitAsync(owned).ConfigureAwait(false);
        try { await LoadAsync(owned).ConfigureAwait(false); if (rows.Count >= MaximumRows) throw StorageUnavailable(); }
        finally { storeGate.Release(); }
        return target;
    }, ct);

    private async Task<AliasTarget?> ReadAliasAsync(NativeReadScope scope, JsonElement saved, string nativeProjectId, string desktopProjectId, CancellationToken ct)
    {
        try
        {
            var aliases = await NativeProjectIndex.ReadNativeAliasesAsync(source, scope, saved, state.ProfileHome, ct).ConfigureAwait(false);
            var target = DesktopProjectIdentity.ResolveAlias(saved, nativeProjectId, desktopProjectId, aliases, scope);
            return target is null ? null : new(target, aliases!);
        }
        catch (ApiFault error) when (error.Code == "projects_unavailable") { return null; }
    }

    private static bool HasExactLocalProject(DesktopProject[] projects, DesktopProjectTarget target, AliasTarget? alias)
    {
        var local = projects.Where(project => project is { Kind: "local", HostId: "local" });
        return local.Count(project => project.Id == target.DesktopProjectId) == 1 && (alias is null ||
            projects.Count(project => project.Id == target.DesktopProjectId) == 1 &&
            !local.Any(project => project.Id != target.DesktopProjectId && alias.Aliases.GetValueOrDefault(project.Id) == target.NativeProjectId));
    }

    public async Task RecordAsync(NativeReadScope scope, DesktopProjectTarget target, string threadId, string operationId, CommandContext authority, CancellationToken ct)
    {
        await actions.Run(async owned =>
        {
            if (!Identifier(threadId) || !Guid.TryParse(operationId, out _)) throw ApiFault.InvalidRequest();
            if (!Identifier(target.NativeProjectId) || target.DesktopProjectId is not null && !Identifier(target.DesktopProjectId)) throw ApiFault.InvalidRequest();
            await source.RequireAsync(scope, owned).ConfigureAwait(false); await authority.Admit().ConfigureAwait(false);
            await storeGate.WaitAsync(owned).ConfigureAwait(false);
            try
            {
                await LoadAsync(owned).ConfigureAwait(false); source.Check(scope); authority.Check(); actions.RequireOpen();
                var row = new Pending(scope.Epoch, threadId, target.NativeProjectId, target.DesktopProjectId, operationId, DesktopOwner: target.DesktopOwner);
                if (rows.TryGetValue(threadId, out var existing)) { if (existing with { Dispatched = false, AvailabilityAnnounced = false, AvailabilityNeedsReadback = false } != row) throw ApiFault.SourceChanged(); return true; }
                var next = new Dictionary<string, Pending>(rows, StringComparer.Ordinal) { [threadId] = row };
                await SaveAsync(next, owned).ConfigureAwait(false);
            }
            finally { storeGate.Release(); }
            return true;
        }, ct).ConfigureAwait(false);
    }

    public async Task SynchronizeAsync(CancellationToken ct)
    {
        await actions.Run(async owned =>
        {
            if (!await syncGate.WaitAsync(0, owned).ConfigureAwait(false)) return true;
            try
            {
                Pending[] pending;
                await storeGate.WaitAsync(owned).ConfigureAwait(false);
                try { await LoadAsync(owned).ConfigureAwait(false); pending = rows.Values.ToArray(); }
                finally { storeGate.Release(); }
                if (pending.Length == 0) return true;
                var epoch = await source.IdentityAsync(owned).ConfigureAwait(false); var scope = source.Capture(epoch);
                var start = offset % pending.Length; offset = (start + Math.Min(4, pending.Length)) % pending.Length;
                ExceptionDispatchInfo? unavailable = null;
                foreach (var row in pending.Skip(start).Concat(pending.Take(start)).Take(4))
                {
                    if (row.Epoch != epoch) continue;
                    owned.ThrowIfCancellationRequested();
                    try { await SynchronizeOneAsync(scope, row, owned).ConfigureAwait(false); }
                    catch (ApiFault error) when (error.Retryable && !owned.IsCancellationRequested &&
                        error.Code is "desktop_projects_unavailable" or "desktop_unavailable")
                    {
                        // A Desktop lookup or availability failure can be specific to this chat.
                        unavailable ??= ExceptionDispatchInfo.Capture(error);
                    }
                }
                unavailable?.Throw();
                return true;
            }
            finally { syncGate.Release(); }
        }, ct).ConfigureAwait(false);
    }

    private async Task SynchronizeOneAsync(NativeReadScope scope, Pending row, CancellationToken ct)
    {
        var saved = await state.ReadAsync(ct).ConfigureAwait(false);
        if (row.AvailabilityNeedsReadback && availability is not null)
        {
            if (!DesktopProjectIdentity.MatchesCurrentOwner(saved, scope.AccountId, row.DesktopOwner)) return;
            if (!await availability.ReconcileAsync(scope, row.ThreadId, ct).ConfigureAwait(false))
            { await ChangeAsync(row, null, ct).ConfigureAwait(false); return; }
            row = await StoreAvailabilityAsync(row, true, true, ct).ConfigureAwait(false);
            saved = await state.ReadAsync(ct).ConfigureAwait(false);
        }
        // Existing documents retain the exact two IDs. On accountless or unmigrated
        // profiles, require independent fresh Desktop and native evidence each time.
        var requireDisplay = row.DesktopProjectId is not null && (scope.AccountId is null ||
            Field(saved, "thread-project-assignments").ValueKind == JsonValueKind.Undefined ||
            Field(saved, "local-projects").ValueKind == JsonValueKind.Undefined);
        var alias = requireDisplay ? await ReadAliasAsync(scope, saved, row.NativeProjectId, row.DesktopProjectId!, ct).ConfigureAwait(false) : null;
        var target = requireDisplay ? alias?.Target : DesktopProjectIdentity.Resolve(saved, state.ProfileHome, row.NativeProjectId, scope.AccountId);
        if (target?.DesktopProjectId is null) return;
        if ((requireDisplay || row.DesktopOwner is not null) && row.DesktopOwner != target.DesktopOwner) return;
        if (row.DesktopProjectId is null)
        {
            var resolved = row with { DesktopProjectId = target.DesktopProjectId, DesktopOwner = target.DesktopOwner };
            await ChangeAsync(row, resolved, ct).ConfigureAwait(false); row = resolved;
        }
        if (target.DesktopProjectId != row.DesktopProjectId) return;
        var desktopProjectId = target.DesktopProjectId;
        if (DesktopProjectIdentity.HasAssignment(saved, row.ThreadId, desktopProjectId, out _, allowMissing: requireDisplay))
        {
            // A saved assignment or explicit projectless decision is newer user
            // intent. Confirm the matching one, and never overwrite another one.
            await ChangeAsync(row, null, ct).ConfigureAwait(false); return;
        }
        var thread = await NativeThreadReads.Metadata(source, scope, row.ThreadId, ct).ConfigureAwait(false);
        if (!MatchesProjectThread(thread, row.NativeProjectId))
        { await ChangeAsync(row, null, ct).ConfigureAwait(false); return; }
        var turns = await source.ReadAsync(scope, "thread/turns/list", new { threadId = row.ThreadId, limit = 1, sortDirection = "desc", itemsView = "summary" }, ct).ConfigureAwait(false);
        var data = Field(turns, "data");
        if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() > 1) throw new InvalidDataException("Invalid project eligibility read.");
        if (data.GetArrayLength() == 0) return;
        var turnId = Text(Field(data[0], "id")); if (turnId is null || !Identifier(turnId)) throw new InvalidDataException("Invalid project eligibility read.");
        if (requireDisplay)
        {
            var displayed = await tools.ReadProjectAssignmentAsync(row.ThreadId, turnId, ct).ConfigureAwait(false);
            if (displayed is null) return;
            if (displayed.ProjectId is not null)
            {
                // A confirmed target or a newer authoritative Desktop assignment
                // both retire this intent. Never try to replace an assigned row.
                if (scope.VerifiedLocalCodexLb)
                {
                    var projectsForReadback = await tools.ProjectsAsync(row.ThreadId, turnId, ct).ConfigureAwait(false);
                    if (!HasExactLocalProject(projectsForReadback, target, alias) ||
                        !DesktopProjectIdentity.MatchesAliasProfile(saved, await state.ReadAsync(ct).ConfigureAwait(false), scope, target.DesktopOwner)) return;
                }
                await source.RequireAsync(scope, ct).ConfigureAwait(false);
                await ChangeAsync(row, null, ct, () => source.Check(scope)).ConfigureAwait(false);
                return;
            }
            if (row.Dispatched) return;
        }
        else if (row.Dispatched)
        {
            // Current Desktop versions can confirm membership without updating
            // the legacy profile assignment. This path only reads the result.
            if (!await tools.HasProjectAsync(row.ThreadId, desktopProjectId, turnId, ct).ConfigureAwait(false)) return;
            var latest = await state.ReadAsync(ct).ConfigureAwait(false);
            if (DesktopProjectIdentity.Resolve(latest, state.ProfileHome, row.NativeProjectId, scope.AccountId) != target) return;
            var currentThread = await NativeThreadReads.Metadata(source, scope, row.ThreadId, ct).ConfigureAwait(false);
            if (Text(Field(currentThread, "projectId")) != row.NativeProjectId) return;
            await source.RequireAsync(scope, ct).ConfigureAwait(false);
            await ChangeAsync(row, null, ct, () => { source.Check(scope); actions.RequireOpen(); }).ConfigureAwait(false);
            return;
        }
        var projects = await tools.ProjectsAsync(row.ThreadId, turnId, ct).ConfigureAwait(false);
        if (!HasExactLocalProject(projects, target, alias)) return;
        var reserved = row with { Dispatched = true }; var admitted = false; var reservedBeforeWire = false; var returned = false;
        try
        {
            // Desktop call IDs identify one invocation, including known no-effect
            // refusals. Keep the creation operation in the durable row, but give
            // every safe attempt a fresh call ID. The persisted dispatched fence
            // below still forbids any retry after an uncertain outcome/restart.
            var accepted = await tools.AssignAsync(row.ThreadId, desktopProjectId, turnId, Guid.NewGuid().ToString(), async () =>
            {
                var latest = await state.ReadAsync(ct).ConfigureAwait(false);
                var currentAlias = requireDisplay ? await ReadAliasAsync(scope, latest, row.NativeProjectId, desktopProjectId, ct).ConfigureAwait(false) : null;
                var currentTarget = requireDisplay ? currentAlias?.Target : DesktopProjectIdentity.Resolve(latest, state.ProfileHome, row.NativeProjectId, scope.AccountId);
                if (currentTarget != target || DesktopProjectIdentity.HasAssignment(latest, row.ThreadId, desktopProjectId, out _, allowMissing: requireDisplay))
                    throw ApiFault.SourceChanged();
                var current = await NativeThreadReads.Metadata(source, scope, row.ThreadId, ct).ConfigureAwait(false);
                if (!MatchesProjectThread(current, row.NativeProjectId)) throw ApiFault.SourceChanged();
                await source.RequireAsync(scope, ct).ConfigureAwait(false);
                if (requireDisplay)
                {
                    var currentProjects = await tools.ProjectsAsync(row.ThreadId, turnId, ct).ConfigureAwait(false);
                    if (!HasExactLocalProject(currentProjects, target, currentAlias) ||
                        await tools.ReadProjectAssignmentAsync(row.ThreadId, turnId, ct).ConfigureAwait(false) is not { ProjectId: null })
                        throw ApiFault.SourceChanged();
                    var confirmedProfile = await state.ReadAsync(ct).ConfigureAwait(false);
                    if (!DesktopProjectIdentity.MatchesAliasProfile(latest, confirmedProfile, scope, target.DesktopOwner) ||
                        DesktopProjectIdentity.HasAssignment(confirmedProfile, row.ThreadId, desktopProjectId, out _, allowMissing: true))
                        throw ApiFault.SourceChanged();
                }
                await ChangeAsync(row, reserved, ct).ConfigureAwait(false);
                reservedBeforeWire = true;
                source.Check(scope); actions.RequireOpen(); admitted = true;
            }, ct).ConfigureAwait(false);
            returned = true;
            if (!admitted) throw new InvalidDataException("Desktop writer omitted admission.");
            if (accepted)
            {
                // For a freshly recovered alias, settle only on exact Desktop
                // readback. A later worker pass can read the result without replay.
                if (!requireDisplay) await ChangeAsync(reserved, null, ct).ConfigureAwait(false);
            }
            else
            {
                await ChangeAsync(reserved, row, ct).ConfigureAwait(false);
                if (!requireDisplay && !row.AvailabilityAnnounced && availability is not null)
                    await AnnounceAvailabilityAsync(scope, row, target, ct).ConfigureAwait(false);
            }
        }
        catch (ApiFault error) when (error.Code == "desktop_project_outcome_unknown") { failed(); }
        catch (ApiFault error) when (!returned && reservedBeforeWire && error.Code is "source_changed" or "desktop_projects_unavailable" or "server_closing")
        {
            await ChangeAsync(reserved, row, CancellationToken.None).ConfigureAwait(false); throw;
        }
        catch (OperationCanceledException) when (!returned && reservedBeforeWire)
        {
            await ChangeAsync(reserved, row, CancellationToken.None).ConfigureAwait(false); throw;
        }
        // Before-wire connection/source failures have no Desktop effect and can
        // be tried after reconnection. The persisted reservation stays unknown
        // when its final publication or its native dispatch cannot be established.
    }

    private static bool MatchesProjectThread(JsonElement thread, string nativeProjectId) =>
        Text(Field(thread, "projectId")) == nativeProjectId && !UsageProjection.Truthy(Field(thread, "archived")) &&
        !UsageProjection.Truthy(Field(thread, "ephemeral")) && Field(thread, "parentThreadId").ValueKind != JsonValueKind.String;

    private async Task AnnounceAvailabilityAsync(NativeReadScope scope, Pending row, DesktopProjectTarget target, CancellationToken ct)
    {
        var announced = row; var admitted = false; bool available;
        try
        {
            available = await availability!.AnnounceAsync(scope, row.ThreadId, async () =>
            {
                var latest = await state.ReadAsync(ct).ConfigureAwait(false);
                if (DesktopProjectIdentity.Resolve(latest, state.ProfileHome, row.NativeProjectId, scope.AccountId) != target ||
                    DesktopProjectIdentity.HasAssignment(latest, row.ThreadId, row.DesktopProjectId!, out _)) throw ApiFault.SourceChanged();
                var thread = await NativeThreadReads.Metadata(source, scope, row.ThreadId, ct).ConfigureAwait(false);
                if (Text(Field(thread, "projectId")) != row.NativeProjectId) throw ApiFault.SourceChanged();
                await source.RequireAsync(scope, ct).ConfigureAwait(false); source.Check(scope); actions.RequireOpen();
                announced = await StoreAvailabilityAsync(row, true, false, ct).ConfigureAwait(false);
                admitted = true;
            }, ct).ConfigureAwait(false);
        }
        catch (DesktopAvailabilityNotDispatched error)
        {
            if (admitted) await StoreAvailabilityAsync(announced, false, false, CancellationToken.None).ConfigureAwait(false);
            ExceptionDispatchInfo.Capture(error.InnerException!).Throw();
            throw;
        }
        if (available && !admitted) throw new InvalidDataException("Desktop availability omitted admission.");
        if (available) await StoreAvailabilityAsync(announced, true, true, ct).ConfigureAwait(false);
        else await ChangeAsync(admitted ? announced : row, null, ct).ConfigureAwait(false);
    }

    private async Task RunAsync(TimeProvider clock)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(lifetime.Token).ConfigureAwait(false))
                try { await SynchronizeAsync(lifetime.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
                catch (ApiFault error) when (error.Code is "source_changed" or "desktop_projects_unavailable" or "desktop_unavailable" or "codex_disconnected" or "codex_unavailable") { }
                catch { failed(); }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        Task running;
        lock (workerGate) { lifetime.Cancel(); running = worker; }
        await actions.DisposeAsync().ConfigureAwait(false); await running.ConfigureAwait(false);
    }
}
