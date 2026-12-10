using System.IO.Pipes;
using System.Text.Json;

namespace CodexMobile.Host;

public interface IBridgeApplication
{
    bool IsRunning();
    Task<bool> StartAsync();
    bool AvailableQueueWake(string threadId) => false;
    bool WakeQueue(string threadId) => false;
}
/// <summary>Current-user local control; no HTTP listener, credentials, arbitrary paths or native session commands.</summary>
public sealed class BridgeControlServer : IAsyncDisposable
{
    private readonly HostSettings settings;
    private readonly BackendSupervisor supervisor;
    private readonly IBridgeApplication application;
    private readonly Action quit;
    private readonly Func<CancellationToken, Task>? show;
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim capacity = new(4);
    private readonly HashSet<Task> clients = [];
    private readonly Dictionary<string, (BridgeControlRequest Request, Task<BridgeControlReply> Reply)> operations = [];
    private readonly string instance = Guid.NewGuid().ToString();
    private readonly Task accepting;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? disposal;
    private bool closed, quitting;
    private int quitNotified;
    public Task Ready => ready.Task;
    public BridgeControlServer(HostSettings settings, BackendSupervisor supervisor, IBridgeApplication application, Action quit, Func<CancellationToken, Task>? show = null)
    { settings.Validate(); this.settings = settings; this.supervisor = supervisor; this.application = application; this.quit = quit; this.show = show; accepting = Task.Run(AcceptAsync); }
    private BridgeControlStatus Snapshot(BridgeSnapshot? outcome = null) => new(1, settings.ProfileId, settings.Preview, instance, Environment.ProcessId, supervisor.Settings.Address, outcome ?? supervisor.Snapshot, application.IsRunning());
    private async Task AcceptAsync()
    {
        try
        {
            var first = true;
            while (true)
            {
                await capacity.WaitAsync(lifetime.Token).ConfigureAwait(false);
                NamedPipeServerStream? pipe = null;
                try
                {
                    pipe = new(BridgeControlWire.PipeName(settings.StateDirectory), PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | (first ? PipeOptions.FirstPipeInstance : 0));
                    first = false; ready.TrySetResult();
                    await pipe.WaitForConnectionAsync(lifetime.Token).ConfigureAwait(false);
                    var client = HandleAsync(pipe); pipe = null;
                    lock (gate) clients.Add(client);
                    _ = client.ContinueWith(done => { _ = done.Exception; lock (gate) clients.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
                catch { pipe?.Dispose(); capacity.Release(); throw; }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { ready.TrySetCanceled(); }
        catch (Exception error) { ready.TrySetException(error); throw; }
    }
    private async Task HandleAsync(NamedPipeServerStream pipe)
    { try { await ServeAsync(pipe).ConfigureAwait(false); } finally { capacity.Release(); } }
    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        await using (pipe.ConfigureAwait(false))
        {
            BridgeControlRequest? request = null; BridgeControlReply reply; var shouldQuit = false;
            try
            {
                using var reading = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); reading.CancelAfter(TimeSpan.FromSeconds(5));
                request = await BridgeControlWire.ReadAsync<BridgeControlRequest>(pipe, reading.Token).ConfigureAwait(false);
                reply = await Admit(request).ConfigureAwait(false);
                shouldQuit = request.Command == "quit" && reply.Error is null;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or JsonException or ArgumentException or OperationCanceledException)
            { reply = new(request?.OperationId ?? "", "invalid_control_request", null); }
            try
            {
                using var writing = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await BridgeControlWire.WriteAsync(pipe, reply, writing.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or OperationCanceledException) { }
            finally { if (shouldQuit && Interlocked.Exchange(ref quitNotified, 1) == 0) quit(); }
        }
    }
    private Task<BridgeControlReply> Admit(BridgeControlRequest request)
    {
        lock (gate)
        {
            Task<BridgeControlReply> Refuse(string error) => Task.FromResult(new BridgeControlReply(request.OperationId, error, null));
            if (closed) return Refuse("bridge_closing");
            if (!Guid.TryParseExact(request.OperationId, "D", out _) || request.Command is not ("status" or "start" or "stop" or "restart" or "quit" or "open" or "codex-status" or "codex-start" or "codex-queue-wake-status" or "codex-queue-wake")) return Refuse("invalid_control_request");
            if (request.Command is "codex-queue-wake-status" or "codex-queue-wake")
            {
                if (request.ThreadId?.Length != 36 || !Guid.TryParseExact(request.ThreadId, "D", out _)) return Refuse("invalid_control_request");
                if (request.Command == "codex-queue-wake-status")
                    return request.ExpectedHost is null ? ExecuteAsync(request) : Refuse("invalid_control_request");
            }
            else if (request.ThreadId is not null) return Refuse("invalid_control_request");
            if (request.Command is "status" or "codex-status") return Task.FromResult(new BridgeControlReply(request.OperationId, null, Snapshot()));
            if (request.ExpectedHost != instance) return Refuse("bridge_changed");
            if (operations.TryGetValue(request.OperationId, out var previous)) return previous.Request == request ? previous.Reply : Refuse("operation_conflict");
            if (quitting) return Refuse("bridge_closing");
            if (operations.Count >= 256)
            {
                var retired = operations.FirstOrDefault(row => row.Value.Reply.IsCompleted);
                if (retired.Key is null) return Refuse("bridge_busy"); operations.Remove(retired.Key);
            }
            if (request.Command == "quit") quitting = true;
            var work = ExecuteAsync(request); operations.Add(request.OperationId, (request, work)); return work;
        }
    }
    private async Task<BridgeControlReply> ExecuteAsync(BridgeControlRequest request)
    {
        try
        {
            BridgeSnapshot? outcome = null;
            switch (request.Command)
            {
                case "start": case "stop": case "restart": outcome = await supervisor.ControlAsync(request.Command).ConfigureAwait(false); break;
                case "quit": await supervisor.DisposeAsync().ConfigureAwait(false); break;
                case "open":
                    if (show is null) return new(request.OperationId, "bridge_window_unavailable", null);
                    await show(lifetime.Token).ConfigureAwait(false);
                    break;
                case "codex-start": await application.StartAsync().ConfigureAwait(false); break;
                case "codex-queue-wake-status":
                    if (!application.AvailableQueueWake(request.ThreadId!)) return new(request.OperationId, "desktop_queue_wake_unavailable", null);
                    break;
                case "codex-queue-wake":
                    if (!application.WakeQueue(request.ThreadId!)) return new(request.OperationId, "desktop_queue_wake_unavailable", null);
                    break;
            }
            var status = Snapshot(outcome);
            var failure = request.Command is "start" or "restart" && status.Backend.Phase is BridgePhase.Error or BridgePhase.Conflict
                ? status.Backend.Error ?? "bridge_start_failed" : null;
            return new(request.OperationId, failure, status);
        }
        catch { return new(request.OperationId, "bridge_operation_failed", null); }
    }
    public ValueTask DisposeAsync()
    { lock (gate) { closed = true; return new(disposal ??= Task.Run(CloseAsync)); } }
    private async Task CloseAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        try { await accepting.ConfigureAwait(false); }
        finally
        {
            Task[] pending; lock (gate) pending = clients.Concat(operations.Values.Select(value => value.Reply)).ToArray();
            try { await Task.WhenAll(pending).ConfigureAwait(false); } finally { lifetime.Dispose(); capacity.Dispose(); }
        }
    }
}

public sealed class BridgeControlClient(string stateDirectory)
{
    public async Task<BridgeControlReply> SendAsync(BridgeControlRequest request, CancellationToken ct)
    {
        await using var pipe = new NamedPipeClientStream(".", BridgeControlWire.PipeName(stateDirectory), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(ct).ConfigureAwait(false);
        return await ExchangeAsync(pipe, request, ct).ConfigureAwait(false);
    }

    internal static async Task<BridgeControlReply> ExchangeAsync(Stream pipe, BridgeControlRequest request, CancellationToken ct)
    {
        await BridgeControlWire.WriteAsync(pipe, request, ct).ConfigureAwait(false);
        var reply = await BridgeControlWire.ReadAsync<BridgeControlReply>(pipe, ct).ConfigureAwait(false);
        if (reply.OperationId != request.OperationId) throw new InvalidDataException("Unexpected control operation.");
        return reply;
    }
}
