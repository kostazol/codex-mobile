using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Queues;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Bounded, generation-scoped native RPC. Reconnect never replays a request.</summary>
public sealed partial class NativeRpc(IRpcTransportFactory factory, TimeProvider clock,
    NativeRpcMode mode = NativeRpcMode.Shared, LocalAccountAuthority? localAccount = null,
    bool preserveUnhandledServerRequests = false, LocalCodexLbAuthority? localCodexLb = null) : IAsyncDisposable
{
    public const int MaximumFrameBytes = 16 * 1024 * 1024;
    public const int MaximumItemPageFrameBytes = 64 * 1024 * 1024;
    private static readonly HashSet<string> ReadMethods = new(StringComparer.Ordinal)
    {
        "account/read", "account/rateLimits/read", "thread/list", "thread/read", "thread/turns/list", "thread/items/list",
        "model/list", "plugin/installed", "configRequirements/read", "config/read", "thread/loaded/list", "thread/goal/get", "thread/queue/list",
        "thread/items/read", "project/list", "project/read", "experimentalFeature/list"
    };
    private static readonly IReadOnlyDictionary<NativeCommand, string> CommandMethods = new Dictionary<NativeCommand, string>
    {
        [NativeCommand.UnsubscribeThread] = "thread/unsubscribe",
        [NativeCommand.ArchiveThread] = "thread/archive",
        [NativeCommand.RevertThread] = "thread/revert",
        [NativeCommand.CreateThread] = "thread/start", [NativeCommand.ForkThread] = "thread/fork", [NativeCommand.RenameThread] = "thread/name/set",
        [NativeCommand.ResumeThread] = "thread/resume", [NativeCommand.UpdateSettings] = "thread/settings/update", [NativeCommand.StartTurn] = "turn/start",
        [NativeCommand.SteerTurn] = "turn/steer", [NativeCommand.InterruptTurn] = "turn/interrupt", [NativeCommand.SetGoal] = "thread/goal/set",
        [NativeCommand.ClearGoal] = "thread/goal/clear", [NativeCommand.AddQueueItem] = "thread/queue/add", [NativeCommand.UpdateQueueItem] = "thread/queue/update",
        [NativeCommand.DeleteQueueItem] = "thread/queue/delete", [NativeCommand.ReorderQueue] = "thread/queue/reorder", [NativeCommand.StartQueuedTurn] = "thread/queue/start"
    };
    private readonly object lifecycle = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly ReconnectBackoff retry = new(clock);
    private Task<Connection>? connecting;
    private Connection? current;
    private long nextId;
    private bool closed;
    private string phase = "waiting";
    private long generation;
    private long observerFailures;
    private readonly Dictionary<Connection, Task> retiring = [];
    private Task? disposal;
    private readonly object metricsGate = new();
    private long rpcBytes, reads;
    private double rpcMs;
    public CodexMobile.Contracts.SourceMetrics Metrics { get { lock (metricsGate) return new(rpcBytes, 0, reads, rpcMs); } }
    public string Phase { get { lock (lifecycle) return phase; } }
    public NativeConnectionState CaptureState() { lock (lifecycle) return new(generation, !closed && (phase is "ready" or "account-sync") && current is { Abort.IsCancellationRequested: false }); }
    public long ObserverFailures => Interlocked.Read(ref observerFailures);
    public event Action<RpcNotification>? Notification;
    public event Action? Disconnected;

    private sealed record AccountRoute(string Epoch, bool ProviderOnly);

    private sealed class Connection(IRpcTransport transport) : IAsyncDisposable
    {
        public long Generation { get; set; }
        public IRpcTransport Transport { get; } = transport;
        public ConcurrentDictionary<long, Pending> Pending { get; } = new();
        public SemaphoreSlim Write { get; } = new(1, 1);
        public SemaphoreSlim Slots { get; } = new(OrdinaryLimit, OrdinaryLimit);
        public SemaphoreSlim Identity { get; } = new(IdentityReserve, IdentityReserve);
        public CancellationTokenSource Abort { get; } = new();
        public Task Reader { get; set; } = Task.CompletedTask;
        public Task<bool>? AccountSync { get; set; }
        public string? AccountRevision { get; set; }
        public bool LocalCodexLbHomeVerified { get; set; }
        public AccountRoute? AccountRoute;
        public double RefreshAfter { get; set; }
        public ConcurrentDictionary<long, Task> ServerRequests { get; } = new();
        public PendingQuestionTracker Questions { get; } = new();
        private readonly object cleanupLock = new();
        private Task? cleanup, transportCleanup;
        public void Fail(ApiFault readFailure)
        {
            Abort.Cancel();
            foreach (var row in Pending) if (Pending.TryRemove(row.Key, out var pending)) pending.Reply.TrySetException(pending.Command && pending.Dispatching ? UnknownCommand() : readFailure);
        }
        public ValueTask DisposeAsync() => new(CloseAsync(Unavailable()));
        public Task CloseAsync(ApiFault reason)
        {
            lock (cleanupLock) return cleanup ??= CloseCoreAsync(reason);
        }
        private async Task CloseCoreAsync(ApiFault reason)
        {
            try { await StopTransportAsync(reason).ConfigureAwait(false); }
            finally { await Task.WhenAll(ServerRequests.Values).ConfigureAwait(false); }
        }
        public Task StopTransportAsync(ApiFault reason)
        { lock (cleanupLock) return transportCleanup ??= StopTransportCoreAsync(reason); }
        private async Task StopTransportCoreAsync(ApiFault reason)
        { try { Fail(reason); } finally { await Transport.DisposeAsync().ConfigureAwait(false); } }
    }
    private sealed class Pending(bool command, string method, string? emptyThread, string? queueItem, string? expectedTurn, long started)
    {
        public long Started { get; } = started;
        public int MetricsRecorded;
        public bool Command { get; } = command;
        public bool Dispatching { get; set; }
        public string Method { get; } = method;
        public string? EmptyThread { get; } = emptyThread;
        public string? QueueItem { get; } = queueItem;
        public string? ExpectedTurn { get; } = expectedTurn;
        public TaskCompletionSource<JsonElement> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static ApiFault Unavailable() => new(503, "codex_disconnected", "The Codex connection is unavailable. Reconnection is automatic; uncertain operations must be checked before retrying.", true);
    private static ApiFault UnknownCommand() => new(504, "command_outcome_unknown", "The session operation could not be confirmed. Check delivery before retrying.");

    private static ApiFault CommandRefusal(Pending pending, int code, string detail)
    {
        // Match only the App Server's explicit pre-mutation refusals.
        if (pending.Method == CommandMethods[NativeCommand.RevertThread])
        {
            if (code is -32601 or -32602 ||
                code == -32600 && detail is "ephemeral threads do not support thread/revert" or "thread/revert only supports paginated threads")
                return new ApiFault(501, "edit_revert_refused", "The App Server does not support editing this chat history.");
            // Revert can shut down a live runtime before returning a native
            // error. The remaining error codes cannot prove non-delivery.
            return UnknownCommand();
        }
        if (code == -32600 && pending.Method == CommandMethods[NativeCommand.UpdateQueueItem] &&
            pending.QueueItem is { Length: > 0 } item && detail == $"queued submission not found: {item}")
            return new ApiFault(409, "queue_item_unavailable", "The queued message was already removed or consumed.");
        if (code == -32600 && pending.Method == CommandMethods[NativeCommand.ReorderQueue] &&
            detail == "queue reorder must include every queued submission exactly once")
            return new ApiFault(409, "queue_conflict", "The queue changed. Refresh before changing its order.");
        if (code == -32600 && pending.ExpectedTurn is { Length: > 0 } expected && SteerTargetChanged(detail, expected))
            return new ApiFault(409, "session_state_changed", "The running turn changed. Refresh the session.");
        return new ApiFault(409, detail.Contains("already has an active writer", StringComparison.OrdinalIgnoreCase) ? "session_in_use" : "command_rejected",
            "The session server rejected the operation. Refresh the session before retrying.")
        {
            OwnerDiagnostic = pending.Method == CommandMethods[NativeCommand.StartTurn] && code is -32600 or -32601 or -32602
                ? "native_start_refused" : null
        };
    }

    private static bool SteerTargetChanged(string detail, string expected)
    {
        if (detail == "no active turn to steer") return true;
        var prefix = $"expected active turn id `{expected}` but found `";
        if (detail.Length <= prefix.Length + 1 || !detail.StartsWith(prefix, StringComparison.Ordinal) || !detail.EndsWith('`')) return false;
        var actual = detail.AsSpan(prefix.Length, detail.Length - prefix.Length - 1);
        return actual.Length is > 0 and <= 128 && !actual.Contains('`') && !actual.SequenceEqual(expected);
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await ConnectedAsync(cancellationToken).ConfigureAwait(false);
    }
    private async Task<Connection> ConnectedAsync(CancellationToken cancellationToken)
    {
        Task<Connection> task;
        lock (lifecycle)
        {
            if (closed) throw Unavailable();
            if (phase is "ready" or "account-sync" && current is { } live && !live.Abort.IsCancellationRequested) return live;
            if (connecting is null)
            {
                if (!retry.Allowed) throw new ApiFault(503, "codex_unavailable", "Waiting to reconnect to Codex.", true);
                if (retiring.Count >= 16) throw new ApiFault(503, "source_busy", "Previous native connections are still closing. Retry shortly.", true);
                // Task.Run avoids a synchronous factory failure publishing an
                // already-faulted task after the cleanup cleared connecting.
                connecting = Task.Run(ConnectAsync, lifetime.Token);
            }
            task = connecting;
        }
        try { return await task.WaitAsync(cancellationToken).ConfigureAwait(false); }
        finally { lock (lifecycle) if (ReferenceEquals(task, connecting) && task.IsCompleted) connecting = null; }
    }
    private async Task<Connection> ConnectAsync()
    {
        Connection? connection = null;
        try
        {
            lock (lifecycle) { if (closed) throw Unavailable(); phase = "connecting"; }
            var transport = await factory.ConnectAsync(lifetime.Token).ConfigureAwait(false);
            connection = new(transport);
            lock (lifecycle)
            {
                if (closed) throw Unavailable();
                connection.Generation = ++generation; current = connection; phase = "handshake";
                // Publish the owned reader task before it can retire this generation.
                connection.Reader = Task.Run(() => ReceiveAsync(connection));
            }
            object capabilities = mode == NativeRpcMode.Shared && preserveUnhandledServerRequests
                ? new { experimentalApi = true, requiredHumanApproval = true }
                : new { experimentalApi = true };
            var initialize = await DispatchAsync(connection, "initialize",
                new { clientInfo = new { name = "codex-mobile-observer", version = "1.0" }, capabilities },
                false, lifetime.Token).ConfigureAwait(false);
            if (initialize.ValueKind != JsonValueKind.Object || !initialize.TryGetProperty("userAgent", out var agent) ||
                agent.ValueKind != JsonValueKind.String || !CodexProviderIdentity.IsUserAgent(agent.GetString()))
                throw new ApiFault(502, "codex_protocol_error", "Invalid app-server initialization response.");
            connection.LocalCodexLbHomeVerified = ConfirmLocalCodexLbHome(initialize);
            if (LocalCodexLbOnly && !connection.LocalCodexLbHomeVerified) throw LocalCodexLbHomeMismatch();
            await WriteAsync(connection, JsonSerializer.SerializeToUtf8Bytes(new { method = "initialized" }, ApiJson.Wire), lifetime.Token).ConfigureAwait(false);
            lock (lifecycle)
            {
                if (closed || !ReferenceEquals(current, connection) || connection.Abort.IsCancellationRequested) throw Unavailable();
                retry.Reset(); phase = "ready";
            }
            return connection;
        }
        catch
        {
            if (connection is not null) await DisconnectAsync(connection, Unavailable()).ConfigureAwait(false);
            else lock (lifecycle) if (!closed) { phase = "waiting"; retry.Failed(); }
            throw;
        }
    }

    public Task<JsonElement> ReadAsync(string method, object? parameters, CancellationToken cancellationToken, long? expectedGeneration = null)
    {
        if (!ReadMethods.Contains(method) || mode == NativeRpcMode.ManagedAccountReader && method != "account/read") throw new ApiFault(403, "rpc_forbidden", "This adapter only permits audited read methods.");
        return InvokeAsync(method, parameters ?? new { }, false, cancellationToken, expectedGeneration);
    }
    public Task<JsonElement> CommandAsync(NativeCommand command, object parameters, CancellationToken cancellationToken, long? expectedGeneration = null, Action? verify = null)
        => CommandAsync(command, parameters, cancellationToken, expectedGeneration, verify, verifiedLocalCodexLb: false);

    internal Task<JsonElement> CommandAsync(NativeCommand command, object parameters, CancellationToken cancellationToken, long? expectedGeneration, Action? verify, bool verifiedLocalCodexLb)
    {
        if (mode == NativeRpcMode.ManagedAccountReader) throw new ApiFault(403, "rpc_forbidden", "The managed sign-in reader cannot command sessions.");
        if ((LocalCodexLbOnly || verifiedLocalCodexLb) && UsesCodexLbModel(command))
            return CommandLocalCodexLbAsync(command, parameters, cancellationToken, expectedGeneration, verify);
        return InvokeAsync(CommandMethods[command], parameters, true, cancellationToken, expectedGeneration, verify);
    }
    private async Task<JsonElement> InvokeAsync(string method, object parameters, bool command, CancellationToken cancellationToken, long? expectedGeneration = null, Action? verify = null)
    {
        if (expectedGeneration is { } expected)
        { var state = CaptureState(); if (!state.Available || state.Generation != expected) throw ApiFault.SourceChanged(); }
        var connection = await ConnectedAsync(cancellationToken).ConfigureAwait(false);
        if (expectedGeneration is { } selected && connection.Generation != selected) throw ApiFault.SourceChanged();
        return await DispatchAsync(connection, method, parameters, command, cancellationToken, verify).ConfigureAwait(false);
    }
    private enum Admission { Ordinary, Identity, IdentityRead }
    private async Task<JsonElement> DispatchAsync(Connection connection, string method, object parameters, bool command,
        CancellationToken cancellationToken, Action? verify = null, Admission admission = Admission.Ordinary)
    {
        // Only internal identity checks can use the reserve. Public reads (even account/read) stay bounded.
        var dedicated = admission != Admission.Ordinary && connection.Identity.Wait(0, cancellationToken);
        if (!dedicated && !connection.Slots.Wait(0, cancellationToken))
        {
            Count(admission == Admission.Ordinary ? "ordinary.rejected" : "identity.rejected", true);
            throw new ApiFault(503, "source_busy", "Too many local reads are pending.", true)
            {
                OwnerDiagnostic = admission == Admission.IdentityRead && !command ? "identity_capacity" : null
            };
        }
        try
        {
            if (!dedicated) lock (loadGate) peakOrdinary = Math.Max(peakOrdinary, OrdinaryInUse(connection));
            return await DispatchAdmittedAsync(connection, method, parameters, command, cancellationToken, verify).ConfigureAwait(false);
        }
        finally { (dedicated ? connection.Identity : connection.Slots).Release(); }
    }
    private async Task<JsonElement> DispatchAdmittedAsync(Connection connection, string method, object parameters, bool command, CancellationToken cancellationToken, Action? verify = null)
    {
        var id = Interlocked.Increment(ref nextId);
        using var document = JsonDocument.Parse(NativeJson.Serialize(parameters), new JsonDocumentOptions { MaxDepth = 128 }); var input = document.RootElement;
        var emptyThread = method == "thread/turns/list" && input.TryGetProperty("threadId", out var thread) ? thread.GetString() : null;
        var queueItem = method == CommandMethods[NativeCommand.UpdateQueueItem] && input.TryGetProperty("queuedSubmissionId", out var target) &&
            target.ValueKind == JsonValueKind.String ? target.GetString() : null;
        var expectedTurn = method == CommandMethods[NativeCommand.SteerTurn] && input.TryGetProperty("expectedTurnId", out var turn) &&
            turn.ValueKind == JsonValueKind.String ? turn.GetString() : null;
        var pending = new Pending(command, method, emptyThread, queueItem, expectedTurn, clock.GetTimestamp());
        try
        {
            var bytes = NativeJson.Serialize(new { id, method, @params = input });
            if (bytes.Length > MaximumFrameBytes) throw new ApiFault(413, "source_budget_exceeded", "Native request exceeded the local frame budget.");
            if (!connection.Pending.TryAdd(id, pending)) throw new InvalidOperationException("RPC identity collision.");
            lock (metricsGate) reads++;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, connection.Abort.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(method switch
            {
                ComposerSampleMethod => 31,
                "plugin/installed" or "account/rateLimits/read" or "configRequirements/read" => 3,
                _ => 12
            }));
            await WriteAsync(connection, bytes, deadline.Token, () => { verify?.Invoke(); pending.Dispatching = true; }).ConfigureAwait(false);
            return await pending.Reply.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (pending.Dispatching && command) { throw UnknownCommand(); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { throw Unavailable(); }
        catch (Exception failure) when (failure is IOException or System.Net.WebSockets.WebSocketException)
        {
            await DisconnectAsync(connection, Unavailable()).ConfigureAwait(false);
            throw command && pending.Dispatching ? UnknownCommand() : Unavailable();
        }
        finally
        {
            connection.Pending.TryRemove(id, out _);
            // A failed request must not hand control to a replacement while its
            // retired proxy or native request handlers are still alive.
            if (connection.Abort.IsCancellationRequested) await connection.CloseAsync(Unavailable()).ConfigureAwait(false);
        }
    }
    private async Task WriteAsync(Connection connection, byte[] bytes, CancellationToken cancellationToken, Action? admit = null)
    {
        await connection.Write.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (connection.Abort.IsCancellationRequested) throw Unavailable();
            cancellationToken.ThrowIfCancellationRequested(); admit?.Invoke();
            try { await connection.Transport.SendAsync(bytes, cancellationToken).ConfigureAwait(false); }
            catch
            {
                // Retirement is inside the writer: no queued request may append
                // bytes to a canceled/failed JSONL prefix. Server reply writers
                // wait for transport closure only, never their own handler task.
                Retire(connection, Unavailable());
                await connection.StopTransportAsync(Unavailable()).ConfigureAwait(false); throw;
            }
        }
        finally { connection.Write.Release(); }
    }
    private async Task ReceiveAsync(Connection connection)
    {
        try
        {
            while (!connection.Abort.IsCancellationRequested)
            {
                var bytes = await connection.Transport.ReceiveAsync(connection.Abort.Token).ConfigureAwait(false);
                if (bytes.Length > MaximumItemPageFrameBytes) throw new ApiFault(502, "source_budget_exceeded", "Codex response exceeded the local frame budget.");
                using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 128 });
                var message = document.RootElement;
                // Only these exact outstanding reads can receive larger frames.
                // Item pages are reduced by the source adapter. A large queue
                // reply is rejected without retiring unrelated native work.
                if (bytes.Length > MaximumFrameBytes && (message.TryGetProperty("method", out _) ||
                    !message.TryGetProperty("id", out var largeId) || !largeId.TryGetInt64(out var largeNumber) ||
                    !connection.Pending.TryGetValue(largeNumber, out var largeRead) || largeRead.Command ||
                    largeRead.Method is not ("thread/items/list" or "thread/queue/list")))
                    throw new ApiFault(502, "source_budget_exceeded", "Codex response exceeded the local frame budget.");
                if (message.TryGetProperty("method", out var method))
                {
                    if (method.ValueKind != JsonValueKind.String) throw new JsonException();
                    var name = method.GetString()!;
                    if (message.TryGetProperty("id", out var requestId))
                    {
                        // An error reply can settle a request also awaiting Desktop's response.
                        if (mode == NativeRpcMode.Shared && preserveUnhandledServerRequests &&
                            (name != AccountRefreshMethod || UsesLocalCodexLb(connection)))
                        {
                            if (name is UserInputMethod or ConfirmationMethod or FilePermissionMethod or CommandApprovalMethod)
                                ObservePendingQuestion(connection, name, requestId, message);
                            continue;
                        }
                        // Never block the response reader on a native request:
                        // refreshing may itself need replies on this connection.
                        StartServerRequest(connection, name, requestId.Clone(), message.TryGetProperty("params", out var requestParameters) ? requestParameters.Clone() : null);
                    }
                    else
                    {
                        var notification = new RpcNotification(name, message.TryGetProperty("params", out var parameters) ? parameters.Clone() : null);
                        lock (lifecycle)
                        {
                            // Serialize observation publication with retiring the
                            // generation. A callback captured before disconnect
                            // must not arrive after a replacement has published.
                            if (!closed && ReferenceEquals(current, connection))
                                try
                                {
                                    if (mode == NativeRpcMode.Shared && preserveUnhandledServerRequests)
                                        connection.Questions.Observe(notification);
                                    Notification?.Invoke(notification);
                                }
                                catch { Interlocked.Increment(ref observerFailures); }
                        }
                    }
                    continue;
                }
                if (!message.TryGetProperty("id", out var identity) || !identity.TryGetInt64(out var id) || !connection.Pending.TryGetValue(id, out var pending)) continue;
                if (Interlocked.Exchange(ref pending.MetricsRecorded, 1) == 0)
                    lock (metricsGate) { rpcBytes += bytes.Length; rpcMs += Math.Max(0, clock.GetElapsedTime(pending.Started).TotalMilliseconds); }
                if (bytes.Length > MaximumFrameBytes && pending.Method == "thread/queue/list")
                {
                    if (!message.TryGetProperty("result", out var largeResult) || largeResult.ValueKind != JsonValueKind.Object ||
                        !largeResult.TryGetProperty("data", out var queueRows) || queueRows.ValueKind != JsonValueKind.Array || queueRows.GetArrayLength() > 20 ||
                        message.TryGetProperty("error", out _))
                        throw new ApiFault(502, "source_budget_exceeded", "Codex response exceeded the local frame budget.");
                    pending.Reply.TrySetException(new NativeQueueReadBudgetFault());
                    continue;
                }
                if (message.TryGetProperty("error", out var error))
                {
                    var code = error.TryGetProperty("code", out var errorCode) && errorCode.TryGetInt32(out var number) ? number : 0;
                    var detail = error.TryGetProperty("message", out var errorMessage) && errorMessage.ValueKind == JsonValueKind.String ? errorMessage.GetString()! : "";
                    if (pending.EmptyThread is not null && code == -32600 && detail == $"thread {pending.EmptyThread} is not materialized yet; thread/turns/list is unavailable before first user message")
                        pending.Reply.TrySetResult(JsonSerializer.SerializeToElement(new { data = Array.Empty<object>(), nextCursor = (string?)null }, ApiJson.Wire));
                    else pending.Reply.TrySetException(pending.Command
                        ? CommandRefusal(pending, code, detail)
                        : new ApiFault(code == -32602 ? 400 : 503, "codex_read_failed", "Codex could not complete this read.", true));
                }
                else if (message.TryGetProperty("result", out var result)) pending.Reply.TrySetResult(result.Clone());
                else pending.Reply.TrySetException(pending.Command ? UnknownCommand() : new ApiFault(502, "codex_protocol_error", "Invalid app-server response."));
            }
        }
        catch (OperationCanceledException) when (connection.Abort.IsCancellationRequested) { }
        catch (Exception failure)
        {
            await DisconnectAsync(connection, failure as ApiFault ?? new ApiFault(502, "codex_protocol_error", "Invalid app-server response.")).ConfigureAwait(false);
        }
    }
    private void Retire(Connection connection, ApiFault reason)
    {
        lock (lifecycle)
        {
            if (!retiring.ContainsKey(connection))
            {
                var reader = connection.Reader; var synchronization = connection.AccountSync;
                var task = Task.Run(async () =>
                {
                    try { await connection.CloseAsync(reason).ConfigureAwait(false); }
                    finally
                    {
                        // These are joined outside the tasks that call Disconnect.
                        // A refresh/reader must never await its own lifetime.
                        async Task JoinSynchronization() { if (synchronization is not null) try { await synchronization.ConfigureAwait(false); } catch { /* retired account work never replays */ } }
                        await Task.WhenAll(reader, JoinSynchronization()).ConfigureAwait(false);
                    }
                });
                retiring.Add(connection, task);
                _ = task.ContinueWith(done => { _ = done.Exception; lock (lifecycle) if (retiring.TryGetValue(connection, out var currentTask) && ReferenceEquals(currentTask, done)) retiring.Remove(connection); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            if (ReferenceEquals(current, connection))
            {
                current = null; generation++; phase = closed ? "closed" : "waiting"; if (!closed) retry.Failed();
                try { Disconnected?.Invoke(); }
                catch { Interlocked.Increment(ref observerFailures); }
            }
        }
    }
    private async Task DisconnectAsync(Connection connection, ApiFault reason)
    { Retire(connection, reason); await connection.CloseAsync(reason).ConfigureAwait(false); }
    public ValueTask DisposeAsync()
    {
        TaskCompletionSource completion; Connection? owned; Task<Connection>? pending;
        lock (lifecycle)
        {
            if (disposal is not null) return new(disposal);
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously); disposal = completion.Task;
            closed = true; generation++; phase = "closed"; pending = connecting; owned = current;
        }
        // Start closing owned transport synchronously, outside lifecycle. Other
        // source resources may now start disposal, knowing this one was attempted.
        Task stopping;
        try { if (owned is not null) Retire(owned, Unavailable()); stopping = owned?.StopTransportAsync(Unavailable()) ?? Task.CompletedTask; }
        catch (Exception failure) { stopping = Task.FromException(failure); }
        _ = Complete(); return new(completion.Task);
        async Task Complete()
        {
            Exception? failure = null;
            async Task Observe(Task task) { try { await task.ConfigureAwait(false); } catch (Exception error) { failure ??= error; } }
            try
            {
                await Observe(lifetime.CancelAsync()).ConfigureAwait(false);
                await Observe(stopping).ConfigureAwait(false);
                if (pending is not null) try { await pending.ConfigureAwait(false); } catch { /* a late connection retires before its attempt settles */ }
                while (true)
                {
                    Task[] tasks; lock (lifecycle) tasks = retiring.Values.ToArray();
                    if (tasks.Length == 0) break;
                    await Observe(Task.WhenAll(tasks)).ConfigureAwait(false);
                    lock (lifecycle) foreach (var row in retiring.Where(row => row.Value.IsCompleted).ToArray()) retiring.Remove(row.Key);
                }
                if (failure is null) completion.TrySetResult(); else completion.TrySetException(failure);
            }
            catch (Exception unexpected) { completion.TrySetException(unexpected); }
        }
    }
}

internal static partial class CodexProviderIdentity
{
    private const string Version = @"[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?";

    [GeneratedRegex(@"\Acodex-cli " + Version + @"\z", RegexOptions.CultureInvariant)]
    private static partial Regex CliVersion();

    [GeneratedRegex(@"\A(?:[A-Za-z][A-Za-z0-9_.-]*|Codex Desktop)/" + Version + @"(?: |\z)", RegexOptions.CultureInvariant)]
    private static partial Regex UserAgentPrefix();

    internal static void RequireCliVersion(string output)
    {
        if (!CliVersion().IsMatch(output.Trim()))
            throw new ApiFault(503, "codex_provider_invalid", "The configured executable did not identify itself as Codex CLI.");
    }

    internal static bool IsUserAgent(string? value) =>
        value is { Length: > 0 and <= 2048 } && !value.Any(char.IsControl) && UserAgentPrefix().IsMatch(value);
}
