using System.Buffers.Binary;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Chats;

public sealed record DesktopProject(string Id, string Kind, string? HostId)
{
    public string? Name { get; init; }
}

public sealed record DesktopProjectSnapshot(DesktopProject[] Projects, IReadOnlyDictionary<string, string> Assignments);
public sealed record DesktopProjectAssignment(string? ProjectId);

public interface IDesktopProjectTools
{
    Task<DesktopProject[]> ProjectsAsync(string threadId, string turnId, CancellationToken ct);
    Task<bool> HasProjectAsync(string threadId, string projectId, string turnId, CancellationToken ct);
    Task<DesktopProjectAssignment?> ReadProjectAssignmentAsync(string threadId, string turnId, CancellationToken ct) =>
        Task.FromResult<DesktopProjectAssignment?>(null);
    Task<bool> AssignAsync(string threadId, string projectId, string turnId, string operationId, Func<Task> admit, CancellationToken ct);
}

public interface IDesktopArchiveTools
{
    Task ArchiveAsync(string threadId, string turnId, string operationId, Func<Task> admit, CancellationToken ct);
}

public interface IDesktopThreadActivityTool
{
    Task<string?> PhaseAsync(string threadId, string turnId, CancellationToken ct);
    Task<string?> LatestPhaseAsync(string threadId, string callerTurnId, CancellationToken ct) => PhaseAsync(threadId, callerTurnId, ct);
    Task<string?> ArchivePhaseAsync(string threadId, string turnId, CancellationToken ct) => PhaseAsync(threadId, turnId, ct);
    Task<string[]> ActiveThreadIdsAsync(string threadId, string turnId, CancellationToken ct) => Task.FromResult(Array.Empty<string>());
    Task<IReadOnlyDictionary<string, string>> ProjectAssignmentsAsync(string threadId, string turnId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
    Task<DesktopProjectSnapshot> ProjectHistoryAsync(string threadId, string turnId, CancellationToken ct) =>
        Task.FromException<DesktopProjectSnapshot>(new ApiFault(503, "desktop_projects_unavailable", "Desktop project history is unavailable.", true));
}

/// <summary>Audited app tools with bounded local requests and explicit admission.</summary>
public sealed class DesktopProjectTools(IDesktopIpcTransportFactory transport) : IDesktopProjectTools, IDesktopArchiveTools, IDesktopThreadActivityTool
{
    public const int MaximumFrameBytes = 1024 * 1024;
    private const int HistoryPageLimit = 50;
    private const int HistoryPageBudget = 3;
    private const int ProjectHistoryPageBudget = 20;
    private static ApiFault Unavailable() => new(503, "desktop_projects_unavailable", "Open Codex Desktop to synchronize this chat's project.", true);
    private static ApiFault Unknown() => new(504, "desktop_project_outcome_unknown", "The Desktop project update could not be confirmed. It will be checked without sending it again.");
    private static ApiFault ArchiveUnknown() => new(504, "command_outcome_unknown", "The Desktop archive operation could not be confirmed. Refresh the chat list before another operation.");

    public Task<string?> PhaseAsync(string threadId, string turnId, CancellationToken ct) =>
        ReadPhaseAsync(threadId, turnId, requireCallerTurn: true, forArchive: false, ct);

    public Task<string?> LatestPhaseAsync(string threadId, string callerTurnId, CancellationToken ct) =>
        ReadPhaseAsync(threadId, callerTurnId, requireCallerTurn: false, forArchive: false, ct);

    public Task<string?> ArchivePhaseAsync(string threadId, string turnId, CancellationToken ct) =>
        ReadPhaseAsync(threadId, turnId, requireCallerTurn: true, forArchive: true, ct);

    private async Task<string?> ReadPhaseAsync(string threadId, string callerTurnId, bool requireCallerTurn, bool forArchive, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var response = await CallAsync("read_thread", threadId, callerTurnId, Guid.NewGuid().ToString(),
                new { threadId, hostId = "local", turnLimit = 1, includeOutputs = false, maxOutputCharsPerItem = 0 },
                null, timeout.Token).ConfigureAwait(false);
            var body = Content(response);
            var thread = Field(body, "thread");
            var turns = Field(body, "turns");
            var schema = Field(body, "schemaVersion");
            if (schema.ValueKind != JsonValueKind.Number || !schema.TryGetInt32(out var version) || version != 1 || Text(Field(thread, "id")) != threadId ||
                Text(Field(thread, "kind")) != "codex" || Text(Field(thread, "hostId")) != "local" ||
                turns.ValueKind != JsonValueKind.Array || turns.GetArrayLength() != 1 ||
                Text(Field(turns[0], "id")) is not { } observedTurn || !Identifier(observedTurn)
                || requireCallerTurn && observedTurn != callerTurnId)
                return null;

            var runtime = Field(thread, "status");
            var phase = Text(Field(runtime, "type"));
            var status = Text(Field(turns[0], "status"));
            var flags = Field(runtime, "activeFlags");
            if (status is "completed" or "failed" or "interrupted" && (phase == "idle" || forArchive && phase == "notLoaded"))
            {
                if (forArchive && flags.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) &&
                    (flags.ValueKind != JsonValueKind.Array || flags.GetArrayLength() != 0)) return null;
                return phase;
            }
            if (phase != "active" || status != "inProgress") return null;
            return flags.ValueKind == JsonValueKind.Array && flags.EnumerateArray().Any(flag =>
                Text(flag) is "waitingOnApproval" or "waitingOnUserInput" or "waitingForInput") ? "waiting" : "running";
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (ApiFault error) when (error.Code == "desktop_projects_unavailable") { return null; }
        catch (JsonException) { return null; }
    }

    public async Task ArchiveAsync(string threadId, string turnId, string operationId, Func<Task> admit, CancellationToken ct)
    {
        ApiFault? admissionFailure = null;
        async Task AdmitArchive()
        {
            try { await admit().ConfigureAwait(false); }
            catch (ApiFault failure) { admissionFailure = failure; throw; }
        }

        JsonElement response;
        try
        {
            response = await CallAsync("set_thread_archived", threadId, turnId, operationId,
                new { threadId, source = "codex", hostId = "local", archived = true }, AdmitArchive, ct).ConfigureAwait(false);
        }
        catch (ApiFault) when (admissionFailure is not null) { throw admissionFailure; }
        catch (ApiFault failure) when (failure.Code == "desktop_project_outcome_unknown") { throw ArchiveUnknown(); }
        catch (ApiFault failure) when (failure.Code == "desktop_projects_unavailable")
        { throw new ApiFault(503, "archive_unavailable", "Desktop archive is waiting for a supported local app connection.", true, failure); }

        var message = Message(response);
        if (Field(response, "success").ValueKind == JsonValueKind.False && message == "Unsupported dynamic tool: set_thread_archived")
            throw DesktopCompatibilityFault.ArchiveHandler();
        if (Field(response, "success").ValueKind == JsonValueKind.False &&
            (message == "The task is not available in the sidebar." ||
             message == $"No Codex thread found for threadId: {threadId}. Hosts without a readable match: local"))
            throw new ApiFault(409, "archive_unavailable", "Desktop could not archive this chat through the current app connection.", true);
        try
        {
            var body = Content(response);
            if (Text(Field(body, "threadId")) != threadId || Field(body, "archived").ValueKind != JsonValueKind.True)
                throw ArchiveUnknown();
        }
        catch { throw ArchiveUnknown(); }
    }

    public async Task<DesktopProject[]> ProjectsAsync(string threadId, string turnId, CancellationToken ct)
    {
        var result = await CallAsync("list_projects", threadId, turnId, Guid.NewGuid().ToString(), new { }, null, ct).ConfigureAwait(false);
        var body = Content(result);
        if (Field(body, "schemaVersion") is not { ValueKind: JsonValueKind.Number } schema || !schema.TryGetInt32(out var version) || version != 2 ||
            Field(body, "projects") is not { ValueKind: JsonValueKind.Array } rows || rows.GetArrayLength() > 400) throw Unavailable();
        return rows.EnumerateArray().Select(row =>
        {
            var id = Text(Field(row, "projectId")); var kind = Text(Field(row, "projectKind")); var host = Text(Field(row, "hostId"));
            if (id is null || !Identifier(id) || kind is not ("local" or "remote" or "chatgpt")) throw Unavailable();
            return new DesktopProject(id, kind, host) { Name = Text(Field(row, "label")) };
        }).ToArray();
    }

    public async Task<IReadOnlyDictionary<string, string>> ProjectAssignmentsAsync(string threadId, string turnId, CancellationToken ct) =>
        (await ProjectHistoryAsync(threadId, turnId, ct).ConfigureAwait(false)).Assignments;

    public async Task<DesktopProjectSnapshot> ProjectHistoryAsync(string threadId, string turnId, CancellationToken ct)
    {
        DesktopProject[] projects;
        try { projects = await ProjectsAsync(threadId, turnId, ct).ConfigureAwait(false); }
        catch (JsonException) { throw Unavailable(); }
        try
        {
            var local = projects.GroupBy(project => project.Id, StringComparer.Ordinal)
                .Where(group => group.Count() == 1 && group.First() is { Kind: "local", HostId: "local" })
                .Select(group => group.First()).ToArray();
            var localIds = local.Select(project => project.Id).ToHashSet(StringComparer.Ordinal);
            var membership = new Dictionary<string, string?>(StringComparer.Ordinal);
            var cursors = new HashSet<string>(StringComparer.Ordinal);
            string? cursor = null;
            for (var page = 0; page < ProjectHistoryPageBudget; page++)
            {
                var (threads, next) = await HistoryPageAsync(threadId, turnId, cursor, cursors, ct).ConfigureAwait(false);
                foreach (var row in threads.EnumerateArray())
                {
                    if (Text(Field(row, "kind")) != "codex" || Text(Field(row, "hostId")) != "local") continue;
                    var id = Text(Field(row, "id"))!;
                    var candidate = Text(Field(row, "projectId"));
                    var projectId = candidate is not null && localIds.Contains(candidate) ? candidate : null;
                    if (!membership.TryAdd(id, projectId) && membership[id] != projectId) throw Unavailable();
                }
                if (next is null)
                    return new(local, membership.Where(pair => pair.Value is not null)
                        .ToDictionary(pair => pair.Key, pair => pair.Value!, StringComparer.Ordinal));
                cursor = next;
            }
            throw Unavailable();
        }
        catch (Exception error) when (error is JsonException or ApiFault { Code: "desktop_projects_unavailable" })
        {
            throw new ApiFault(503, "desktop_project_history_incomplete", "Desktop project history could not be read completely.", true);
        }
    }

    public async Task<bool> HasProjectAsync(string threadId, string projectId, string turnId, CancellationToken ct)
    {
        if (!Identifier(projectId)) throw ApiFault.InvalidRequest();
        return (await ReadProjectAssignmentAsync(threadId, turnId, ct).ConfigureAwait(false))?.ProjectId == projectId;
    }

    public async Task<DesktopProjectAssignment?> ReadProjectAssignmentAsync(string threadId, string turnId, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(8));
        var cursors = new HashSet<string>(StringComparer.Ordinal); string? cursor = null;
        try
        {
            for (var page = 0; page < HistoryPageBudget; page++)
            {
                var (threads, next) = await HistoryPageAsync(threadId, turnId, cursor, cursors, timeout.Token).ConfigureAwait(false);
                var matches = threads.EnumerateArray().Where(row => Text(Field(row, "id")) == threadId).ToArray();
                if (matches.Length > 1) return null;
                if (matches.Length == 1)
                {
                    if (Text(Field(matches[0], "kind")) != "codex" || Text(Field(matches[0], "hostId")) != "local") return null;
                    var assigned = Field(matches[0], "projectId");
                    if (assigned.ValueKind == JsonValueKind.Null) return new(null);
                    return Text(assigned) is { } assignedId && Identifier(assignedId) ? new(assignedId) : null;
                }
                if (next is null) return null;
                cursor = next;
            }
            return null;
        }
        catch (JsonException) { throw Unavailable(); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw Unavailable(); }
    }

    public async Task<string[]> ActiveThreadIdsAsync(string threadId, string turnId, CancellationToken ct)
    {
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        const int activeLimit = 32;
        try
        {
            for (var page = 0; page < HistoryPageBudget; page++)
            {
                var (threads, next) = await HistoryPageAsync(threadId, turnId, cursor, cursors, ct).ConfigureAwait(false);
                foreach (var row in threads.EnumerateArray())
                {
                    if (Text(Field(row, "kind")) != "codex" || Text(Field(row, "hostId")) != "local" ||
                        Text(Field(row, "status")) != "active") continue;
                    var id = Text(Field(row, "id"))!;
                    if (seen.Add(id)) ids.Add(id);
                    if (ids.Count == activeLimit) return ids.ToArray();
                }
                if (next is null) break;
                cursor = next;
            }
        }
        catch (JsonException) { return []; }
        catch (ApiFault error) when (error.Code == "desktop_projects_unavailable") { return []; }
        return ids.ToArray();
    }

    private async Task<(JsonElement Threads, string? NextCursor)> HistoryPageAsync(string threadId, string turnId, string? cursor,
        HashSet<string> cursors, CancellationToken ct)
    {
        var arguments = new Dictionary<string, object?> { ["mode"] = "history", ["source"] = "codex", ["hostId"] = "local", ["archived"] = false, ["limit"] = HistoryPageLimit };
        if (cursor is not null) arguments["cursor"] = cursor;
        var body = Content(await CallAsync("list_threads", threadId, turnId, Guid.NewGuid().ToString(), arguments, null, ct).ConfigureAwait(false));
        var threads = Field(body, "threads");
        if (threads.ValueKind != JsonValueKind.Array || threads.GetArrayLength() > HistoryPageLimit ||
            threads.EnumerateArray().Any(row => row.ValueKind != JsonValueKind.Object || Text(Field(row, "id")) is not { } id || !Identifier(id))) throw Unavailable();
        var next = Field(body, "nextCursor");
        if (next.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return (threads, null);
        if (next.ValueKind != JsonValueKind.String || next.GetString() is not { Length: > 0 and <= 8192 } value || !cursors.Add(value)) throw Unavailable();
        return (threads, value);
    }

    public async Task<bool> AssignAsync(string threadId, string projectId, string turnId, string operationId, Func<Task> admit, CancellationToken ct)
    {
        if (!Identifier(projectId)) throw ApiFault.InvalidRequest();
        var response = await CallAsync("move_thread_to_project", threadId, turnId, operationId,
            new { threadId, source = "codex", hostId = "local", projectId }, admit, ct).ConfigureAwait(false);
        // These exact lookup refusals precede any membership write. A newly
        // materialized first turn can still be absent from Desktop discovery.
        var message = Message(response);
        if (Field(response, "success").ValueKind == JsonValueKind.False &&
            (message == "The task is not available in the sidebar." ||
             message == $"No Codex thread found for threadId: {threadId}. Hosts without a readable match: local")) return false;
        try
        {
            var body = Content(response);
            if (Text(Field(body, "source")) != "codex" || Text(Field(body, "hostId")) != "local" ||
                Text(Field(body, "threadId")) != threadId || Text(Field(body, "projectId")) != projectId) throw Unknown();
        }
        catch { throw Unknown(); }
        return true;
    }

    private static string? Message(JsonElement response)
    {
        var items = Field(response, "contentItems");
        return items.ValueKind == JsonValueKind.Array && items.GetArrayLength() == 1 && Text(Field(items[0], "type")) == "inputText"
            ? Text(Field(items[0], "text")) : null;
    }
    private static JsonElement Content(JsonElement response)
    {
        if (Field(response, "success").ValueKind != JsonValueKind.True || Message(response) is not { } text) throw Unavailable();
        using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 }); return document.RootElement.Clone();
    }
    private async Task<JsonElement> CallAsync(string tool, string threadId, string turnId, string operationId, object arguments, Func<Task>? admit, CancellationToken ct)
    {
        if (!Identifier(threadId) || !Identifier(turnId) || !Guid.TryParse(operationId, out _)) throw ApiFault.InvalidRequest();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(8));
        var dispatched = false;
        try
        {
            await using var stream = await transport.ConnectAsync(timeout.Token).ConfigureAwait(false);
            var id = Guid.NewGuid().ToString();
            var payload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                id, jsonrpc = "2.0", method = "tools/call",
                @params = new { arguments, callerSource = "codex", callId = (tool == "set_thread_archived" ? "mobile-archive-" : "mobile-project-") + operationId, hostId = "local", @namespace = "codex_app", threadId, tool, turnId }
            }, ApiJson.Wire);
            if (payload.Length > MaximumFrameBytes) throw Unavailable();
            var frame = new byte[payload.Length + 4]; BinaryPrimitives.WriteInt32LittleEndian(frame, payload.Length); payload.CopyTo(frame, 4);
            if (admit is not null) await admit().ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested(); dispatched = true;
            await stream.WriteAsync(frame, timeout.Token).ConfigureAwait(false);
            var header = new byte[4]; await stream.ReadExactlyAsync(header, timeout.Token).ConfigureAwait(false);
            var length = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (length is <= 0 or > MaximumFrameBytes) throw Unavailable();
            var bytes = new byte[length]; await stream.ReadExactlyAsync(bytes, timeout.Token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 64 }); var reply = document.RootElement;
            if (Text(Field(reply, "id")) != id || Text(Field(reply, "jsonrpc")) != "2.0" || Field(reply, "error").ValueKind != JsonValueKind.Undefined ||
                Field(reply, "result").ValueKind != JsonValueKind.Object) throw Unavailable();
            return Field(reply, "result").Clone();
        }
        catch (Exception) when (admit is not null && dispatched) { throw Unknown(); }
        catch (ApiFault failure) when (!dispatched && failure.Code is "source_changed" or "server_closing" or "device_revoked" or "access_expired") { throw; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { throw Unavailable(); }
    }
}

/// <summary>Current-user Desktop endpoint discovery. Never starts or changes Desktop.</summary>
public sealed class DesktopProjectToolsTransport(string codexHome) : IDesktopIpcTransportFactory
{
    public Task<Stream> ConnectAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new ApiFault(503, "desktop_projects_unavailable", "Desktop project synchronization is waiting for a supported local endpoint.", true);
        string[] names;
        try
        {
            names = Directory.EnumerateFiles(@"\\.\pipe\", "codex-app-tools-*")
                .Select(Path.GetFileName).Where(name => name is not null && Guid.TryParseExact(name["codex-app-tools-".Length..], "D", out _)).Take(2).ToArray()!;
        }
        catch { throw new ApiFault(503, "desktop_projects_unavailable", "Open Codex Desktop to synchronize this chat's project.", true); }
        if (names.Length != 1) throw new ApiFault(503, "desktop_projects_unavailable", "A single local Codex Desktop endpoint is required for project synchronization.", true);
        return new DesktopIpcTransportFactory(codexHome, names[0]).ConnectAsync(ct);
    }
}
