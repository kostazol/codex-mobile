using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

public enum DesktopOperation
{
    DiscoverOwner, ReadModelSettings, StartTurn, InterruptTurn, SubmitMcpElicitation,
    UpdateThreadSettings, RemoveQueuedMessage, SetQueuedFollowUps, SteerTurn, SetQueuedFollowUpsV3
}
public readonly record struct DesktopConnectionState(long Generation, bool Available);

internal sealed class DesktopQueueHandlerUnavailable : ApiFault
{
    public DesktopQueueHandlerUnavailable(bool confirmedIncompatibility = false) : base(422, "command_rejected",
        confirmedIncompatibility
            ? "Desktop queue compatibility has changed. PC server changes are required for this Desktop version. No message was queued. Your draft has been kept."
            : "The current Desktop connection does not support queue submission. No message was queued. Your draft has been kept.", true)
    { if (confirmedIncompatibility) RequiredAction = "adapt_pc_server"; }
}

/// <summary>Private, bounded owner IPC; only audited native operations, no HTTP RPC.</summary>
public sealed class DesktopIpcClient(IDesktopIpcTransportFactory factory, TimeProvider clock) : IAsyncDisposable
{
    private readonly object metricsGate = new();
    private long bytesReceived;
    private int projectionPeakBytes;
    public (long Bytes, int ProjectionPeakBytes) Traffic { get { lock (metricsGate) return (bytesReceived, projectionPeakBytes); } }
    private sealed record Operation(string Method, int Version, int TimeoutMilliseconds, bool Mutation);
    private static readonly IReadOnlyDictionary<DesktopOperation, Operation> Operations = new Dictionary<DesktopOperation, Operation>
    {
        [DesktopOperation.DiscoverOwner] = new("thread-owner-discovery", 1, 1500, false),
        [DesktopOperation.ReadModelSettings] = new("thread-follower-read-model-settings", 1, 4000, false),
        [DesktopOperation.StartTurn] = new("thread-follower-start-turn", 2, 10000, true),
        [DesktopOperation.InterruptTurn] = new("thread-follower-interrupt-turn", 4, 10000, true),
        [DesktopOperation.SubmitMcpElicitation] = new("thread-follower-submit-mcp-server-elicitation-response", 1, 10000, true),
        [DesktopOperation.UpdateThreadSettings] = new("thread-follower-update-thread-settings", 2, 10000, true),
        [DesktopOperation.RemoveQueuedMessage] = new("thread-follower-remove-queued-message", 1, 10000, true),
        [DesktopOperation.SetQueuedFollowUps] = new("thread-follower-set-queued-follow-ups-state", 1, 10000, true),
        [DesktopOperation.SetQueuedFollowUpsV3] = new("thread-follower-set-queued-follow-ups-state", 3, 10000, true),
        [DesktopOperation.SteerTurn] = new("thread-follower-steer-turn", 1, 10000, true)
    };
    private readonly object lifecycle = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly ReconnectBackoff backoff = new(clock);
    private readonly HashSet<Connection> owned = [];
    private Connection? current;
    private Task<Connection>? connecting;
    private Task? disposal;
    private bool closed;
    private string phase = "waiting";
    private long observerFailures;
    private long generation;
    public long Generation { get { lock (lifecycle) return generation; } }
    public string Phase { get { lock (lifecycle) return phase; } }
    public bool Available { get { lock (lifecycle) return phase == "ready" && current is { Abort.IsCancellationRequested: false }; } }
    public DesktopConnectionState CaptureState() { lock (lifecycle) return new(generation, phase == "ready" && current is { Abort.IsCancellationRequested: false }); }
    public long ObserverFailures => Interlocked.Read(ref observerFailures);
    public event Action<JsonObject>? Broadcast;
    public event Action? Disconnected;

    private sealed class Pending(Operation operation)
    {
        public Operation Operation { get; } = operation;
        public bool Dispatching { get; set; }
        public TaskCompletionSource<JsonObject> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private sealed class Connection(Stream stream)
    {
        public Stream Stream { get; } = stream;
        public string ClientId { get; set; } = "initializing-client";
        public ConcurrentDictionary<string, Pending> Pending { get; } = new(StringComparer.Ordinal);
        public SemaphoreSlim Write { get; } = new(1, 1);
        public SemaphoreSlim Slots { get; } = new(16, 16);
        public CancellationTokenSource Abort { get; } = new();
        public Channel<JsonObject> Replies { get; } = Channel.CreateBounded<JsonObject>(new BoundedChannelOptions(16) { SingleReader = true, SingleWriter = true });
        public Task Completion { get; set; } = Task.CompletedTask;
        private readonly object gate = new(); private Task? cleanup;
        public Task CloseAsync()
        { lock (gate) return cleanup ??= CloseCoreAsync(); }
        private async Task CloseCoreAsync()
        {
            await Abort.CancelAsync().ConfigureAwait(false); Replies.Writer.TryComplete();
            foreach (var row in Pending)
                if (Pending.TryRemove(row.Key, out var pending)) pending.Reply.TrySetException(pending.Operation.Mutation && pending.Dispatching ? Unknown() : Unavailable());
            await Stream.DisposeAsync().ConfigureAwait(false);
        }
    }
    private static ApiFault Unavailable() => new(503, "desktop_unavailable", "The Desktop connection is unavailable. Reconnection is automatic.", true);
    private static ApiFault Unknown() => new(504, "command_outcome_unknown", "The Desktop operation could not be confirmed. Check delivery before retrying.");
    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    public async Task StartAsync(CancellationToken cancellationToken) => _ = await ConnectedAsync(cancellationToken).ConfigureAwait(false);

    private async Task<Connection> ConnectedAsync(CancellationToken cancellationToken)
    {
        Task<Connection> task;
        lock (lifecycle)
        {
            if (closed) throw Unavailable();
            if (phase == "ready" && current is { Abort.IsCancellationRequested: false } live) return live;
            if (connecting is null)
            {
                if (!backoff.Allowed) throw Unavailable();
                connecting = Task.Run(ConnectAsync, lifetime.Token);
            }
            task = connecting;
        }
        try { return await task.WaitAsync(cancellationToken).ConfigureAwait(false); }
        finally { lock (lifecycle) if (ReferenceEquals(connecting, task) && task.IsCompleted) connecting = null; }
    }
    private async Task<Connection> ConnectAsync()
    {
        Connection? connection = null;
        try
        {
            lock (lifecycle) phase = "connecting";
            connection = new(await factory.ConnectAsync(lifetime.Token).ConfigureAwait(false));
            lock (lifecycle)
            {
                if (closed) throw Unavailable(); current = connection; generation++; owned.Add(connection); phase = "handshake";
                var captured = connection;
                connection.Completion = Task.WhenAll(Task.Run(() => ReceiveAsync(captured)), Task.Run(() => ReplyAsync(captured)));
                _ = connection.Completion.ContinueWith(_ => { lock (lifecycle) owned.Remove(captured); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            var result = await DispatchAsync(connection, new("initialize", 0, 1500, false), new { clientType = "codex-mobile-observer" }, null, lifetime.Token).ConfigureAwait(false);
            if (Text(result["resultType"]) != "success" || result["result"] is not JsonObject body || Text(body["clientId"]) is not { Length: > 0 and <= 2048 } id) throw Unavailable();
            lock (lifecycle)
            {
                AssertCurrent(connection); connection.ClientId = id; phase = "ready"; backoff.Reset();
            }
            return connection;
        }
        catch
        {
            if (connection is not null) await DisconnectAsync(connection).ConfigureAwait(false);
            else lock (lifecycle) { phase = closed ? "closed" : "waiting"; backoff.Failed(); }
            throw;
        }
    }
    public async Task<JsonObject> RequestAsync(DesktopOperation operation, object parameters, string? owner, CancellationToken cancellationToken, long? expectedGeneration = null, Action? admission = null)
    {
        if (!Operations.TryGetValue(operation, out var descriptor)) throw new ApiFault(403, "ipc_forbidden", "This adapter only permits audited Desktop operations.");
        if (operation != DesktopOperation.DiscoverOwner && owner is not { Length: > 0 and <= 2048 }) throw new ApiFault(409, "desktop_owner_unavailable", "The current session owner could not be confirmed.");
        Connection connection;
        if (descriptor.Mutation)
        {
            // A previously discovered owner is not permission to reconnect and
            // dispatch onto a different observer generation automatically.
            lock (lifecycle) { if (phase != "ready" || current is null) throw Unavailable(); connection = current; AssertCurrent(connection); }
        }
        else connection = await ConnectedAsync(cancellationToken).ConfigureAwait(false);
        lock (lifecycle) { AssertCurrent(connection); if (expectedGeneration is not null && generation != expectedGeneration) throw Unavailable(); }
        return await DispatchAsync(connection, descriptor, parameters, owner, cancellationToken, admission).ConfigureAwait(false);
    }
    private async Task<JsonObject> DispatchAsync(Connection connection, Operation operation, object parameters, string? owner, CancellationToken cancellationToken, Action? admission = null)
    {
        if (!await connection.Slots.WaitAsync(0, cancellationToken).ConfigureAwait(false)) throw new ApiFault(503, "source_busy", "Too many Desktop requests are pending.", true);
        var id = Guid.NewGuid().ToString(); var pending = new Pending(operation); var sent = false;
        try
        {
            var envelope = new Dictionary<string, object?> { ["type"] = "request", ["requestId"] = id, ["sourceClientId"] = connection.ClientId,
                ["version"] = operation.Version, ["method"] = operation.Method, ["params"] = parameters, ["timeoutMs"] = operation.TimeoutMilliseconds };
            if (owner is not null) envelope["targetClientId"] = owner;
            var bytes = NativeJson.Serialize(envelope);
            if (bytes.Length > DesktopStatusFrames.MaximumWireBytes) throw new ApiFault(413, "desktop_frame_budget", "Desktop request exceeded the native frame budget.");
            connection.Pending.TryAdd(id, pending);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, connection.Abort.Token); deadline.CancelAfter(TimeSpan.FromMilliseconds(operation.TimeoutMilliseconds + 300));
            await WriteFrameAsync(connection, bytes, deadline.Token, () => { admission?.Invoke(); pending.Dispatching = true; }).ConfigureAwait(false);
            sent = true;
            return await pending.Reply.Task.WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stream writes are not atomic. Never append another header to a
            // canceled partial frame, even when the canceled action was a read.
            if (pending.Dispatching && !sent) await DisconnectAsync(connection).ConfigureAwait(false);
            if (operation.Mutation && pending.Dispatching) throw Unknown();
            if (!cancellationToken.IsCancellationRequested) throw Unavailable();
            throw;
        }
        catch (Exception failure) when (failure is IOException or ObjectDisposedException)
        {
            await DisconnectAsync(connection).ConfigureAwait(false);
            throw operation.Mutation && pending.Dispatching ? Unknown() : Unavailable();
        }
        finally
        {
            connection.Pending.TryRemove(id, out _); connection.Slots.Release();
            if (connection.Abort.IsCancellationRequested) await connection.CloseAsync().ConfigureAwait(false);
        }
    }
    private static async Task SendAsync(Connection connection, byte[] bytes, CancellationToken cancellationToken)
    {
        var header = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)bytes.Length);
        await connection.Stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await connection.Stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await connection.Stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
    private async Task WriteFrameAsync(Connection connection, byte[] bytes, CancellationToken cancellationToken, Action? admitted = null)
    {
        await connection.Write.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            AssertCurrent(connection); admitted?.Invoke();
            try { await SendAsync(connection, bytes, cancellationToken).ConfigureAwait(false); }
            catch
            {
                // Fence and close before releasing the writer. A queued writer
                // must never append its header to this unfinished frame.
                await DisconnectAsync(connection).ConfigureAwait(false); throw;
            }
        }
        finally { connection.Write.Release(); }
    }
    public async Task SetFollowingAsync(string threadId, string owner, bool following, long expectedGeneration, CancellationToken cancellationToken, Action? admission = null)
    {
        if (threadId.Length is 0 or > 128 || threadId.Any(value => !char.IsAsciiLetterOrDigit(value) && value is not ('_' or '-')) || owner.Length is 0 or > 2048) throw new ApiFault(409, "desktop_owner_unavailable", "The current session owner could not be confirmed.");
        Connection connection;
        lock (lifecycle)
        {
            if (generation != expectedGeneration || phase != "ready" || current is null) throw Unavailable();
            connection = current;
        }
        var bytes = NativeJson.Serialize(new { type = "broadcast", sourceClientId = connection.ClientId, method = "thread-stream-following-changed", version = 1,
            @params = new { hostId = "local", conversationId = threadId, following }, targetClientIds = new[] { owner } });
        using var writing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, connection.Abort.Token);
        writing.CancelAfter(TimeSpan.FromMilliseconds(4300));
        try
        {
            await WriteFrameAsync(connection, bytes, writing.Token, admission).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // An unsubscribe that fails while waiting for the writer still
            // owns a native follow. Closing this generation releases it even
            // when no bytes of the unsubscribe were admitted.
            if (!following) await DisconnectAsync(connection).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested(); throw Unavailable();
        }
    }
    public async Task PublishArchiveStateAsync(string threadId, bool archived, long expectedGeneration, CancellationToken cancellationToken, Action? admission = null)
    {
        if (threadId is not { Length: > 0 and <= 128 } || threadId.Any(value => !char.IsAsciiLetterOrDigit(value) && value is not ('_' or '-')))
            throw ApiFault.InvalidRequest();
        Connection connection;
        lock (lifecycle)
        {
            if (generation != expectedGeneration || phase != "ready" || current is null) throw Unavailable();
            connection = current;
        }
        var bytes = NativeJson.Serialize(new
        {
            type = "broadcast",
            sourceClientId = connection.ClientId,
            method = archived ? "thread-archived" : "thread-unarchived",
            version = archived ? 2 : 1,
            @params = new { hostId = "local", conversationId = threadId }
        });
        using var writing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, connection.Abort.Token);
        writing.CancelAfter(TimeSpan.FromMilliseconds(4300));
        try
        {
            await WriteFrameAsync(connection, bytes, writing.Token, admission).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is OperationCanceledException or IOException or ObjectDisposedException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw Unavailable();
        }
    }
    private async Task ReceiveAsync(Connection connection)
    {
        var frames = new DesktopStatusFrames(message => Receive(connection, message), id => connection.Pending.TryGetValue(id, out var pending) && pending.Dispatching && pending.Operation.Method == "thread-follower-remove-queued-message")
        { NoClientFound = id => QueueHandlerUnavailable(connection, id) };
        var buffer = new byte[65536];
        try
        {
            while (!connection.Abort.IsCancellationRequested)
            {
                var count = await connection.Stream.ReadAsync(buffer, connection.Abort.Token).ConfigureAwait(false);
                if (count == 0) { frames.Complete(); throw Unavailable(); }
                lock (metricsGate) bytesReceived += count;
                try { frames.Feed(buffer.AsSpan(0, count)); }
                finally { lock (metricsGate) projectionPeakBytes = Math.Max(projectionPeakBytes, frames.ProjectionPeakBytes); }
            }
        }
        catch { await DisconnectAsync(connection).ConfigureAwait(false); }
    }
    private void QueueHandlerUnavailable(Connection connection, string requestId)
    {
        lock (lifecycle)
        {
            AssertCurrent(connection);
            if (connection.Pending.TryGetValue(requestId, out var pending) && pending.Dispatching && pending.Operation.Method == "thread-follower-set-queued-follow-ups-state")
                pending.Reply.TrySetException(new DesktopQueueHandlerUnavailable());
        }
    }
    private void Receive(Connection connection, JsonObject message)
    {
        lock (lifecycle)
        {
            AssertCurrent(connection);
            var type = Text(message["type"]);
            if (type == "response" && Text(message["requestId"]) is { } id && connection.Pending.TryGetValue(id, out var pending))
            {
                if (pending.Operation.Mutation && Text(message["method"]) != pending.Operation.Method) pending.Reply.TrySetException(Unknown());
                else pending.Reply.TrySetResult(message);
            }
            else if (type == "client-discovery-request")
            {
                if (Text(message["requestId"]) is not { Length: > 0 and <= 2048 } requestId || !connection.Replies.Writer.TryWrite(new() { ["type"] = "client-discovery-response", ["requestId"] = requestId, ["response"] = new JsonObject { ["canHandle"] = false } })) throw Unavailable();
            }
            else if (type == "broadcast")
            {
                try { Broadcast?.Invoke(message); } catch { Interlocked.Increment(ref observerFailures); }
            }
        }
    }
    private async Task ReplyAsync(Connection connection)
    {
        try
        {
            await foreach (var reply in connection.Replies.Reader.ReadAllAsync(connection.Abort.Token).ConfigureAwait(false))
            {
                await WriteFrameAsync(connection, NativeJson.Serialize(reply), connection.Abort.Token).ConfigureAwait(false);
            }
        }
        catch { await DisconnectAsync(connection).ConfigureAwait(false); }
    }
    private void AssertCurrent(Connection connection)
    { lock (lifecycle) if (closed || !ReferenceEquals(current, connection) || connection.Abort.IsCancellationRequested) throw Unavailable(); }
    private async Task DisconnectAsync(Connection connection)
    {
        lock (lifecycle)
        {
            if (ReferenceEquals(current, connection))
            {
                current = null; generation++; phase = closed ? "closed" : "waiting"; backoff.Failed();
                try { Disconnected?.Invoke(); } catch { Interlocked.Increment(ref observerFailures); }
            }
        }
        await connection.CloseAsync().ConfigureAwait(false);
    }
    internal Task RetireAsync(long expectedGeneration)
    {
        Connection? connection;
        lock (lifecycle) connection = !closed && generation == expectedGeneration ? current : null;
        return connection is null ? Task.CompletedTask : DisconnectAsync(connection);
    }
    public ValueTask DisposeAsync()
    { lock (lifecycle) { if (!closed) generation++; closed = true; phase = "closed"; return new(disposal ??= DisposeCoreAsync()); } }
    private async Task DisposeCoreAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        Connection[] connections; Task<Connection>? task;
        lock (lifecycle) { connections = owned.ToArray(); current = null; task = connecting; }
        foreach (var connection in connections) await connection.CloseAsync().ConfigureAwait(false);
        if (task is not null) try { await task.ConfigureAwait(false); } catch { /* owned connection only */ }
        await Task.WhenAll(connections.Select(value => value.Completion)).ConfigureAwait(false);
    }
}
