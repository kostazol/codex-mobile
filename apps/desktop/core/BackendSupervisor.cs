namespace CodexMobile.Host;

public sealed record BridgeHealth(bool Reachable, bool SourceReady, bool StorageReady);
public sealed class BridgeConflictException : IOException { public BridgeConflictException(Exception? inner = null) : base("Bridge is already owned.", inner) { } }
public interface IBackendProcess : IAsyncDisposable
{
    int Id { get; }
    bool HasExited { get; }
    Task StopAsync(CancellationToken cancellationToken);
}
public interface IBackendFactory { Task<IBackendProcess> StartAsync(HostSettings settings, CancellationToken cancellationToken); }
public interface IBridgeProbe { Task<BridgeHealth> ReadAsync(HostSettings settings, int processId, CancellationToken cancellationToken); }

/// <summary>Owns its child only. Source reconnect and command recovery belong to BFF.</summary>
public sealed class BackendSupervisor : IAsyncDisposable
{
    private HostSettings settings;
    private readonly IBackendFactory factory;
    private readonly IBridgeProbe probe;
    private readonly Func<TimeSpan, CancellationToken, Task> delay;
    private readonly SemaphoreSlim commands = new(1, 1);
    private readonly object monitorsGate = new();
    private readonly HashSet<Task> monitors = [];
    private Exception? monitorFailure;
    private Task? disposal;
    private CancellationTokenSource? lifetime;
    private IBackendProcess? child;
    private long generation;
    private bool wanted;
    private bool disposed;
    private volatile bool disposeRequested;
    private BridgeSnapshot snapshot = new(BridgePhase.Stopped);
    public BridgeSnapshot Snapshot => Volatile.Read(ref snapshot);
    public HostSettings Settings => Volatile.Read(ref settings);
    public event Action<BridgeSnapshot>? Changed;

    public BackendSupervisor(HostSettings settings, IBackendFactory factory, IBridgeProbe probe,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        settings.Validate(); this.settings = settings; this.factory = factory; this.probe = probe;
        this.delay = delay ?? ((interval, token) => Task.Delay(interval, token));
    }

    private void Publish(BridgeSnapshot value) { if (Snapshot == value) return; Volatile.Write(ref snapshot, value); Changed?.Invoke(value); }
    public Task StartAsync() => CommandAsync(false, true);
    public Task StopAsync() => CommandAsync(true, false);
    public Task RestartAsync() => CommandAsync(true, true);

    public async Task ChangePortAsync(int port, string settingsFile)
    {
        await commands.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed || disposeRequested, this);
            var previous = Settings;
            if (port == previous.Port) return;
            var next = previous with { Port = port, ProtectedPort = previous.Preview ? previous.ProtectedPort : port };
            next.Validate();
            var persistence = new BridgePortSettings(settingsFile, previous, next);
            ServerBackendFactory.EnsurePortAvailable(next);
            var resume = wanted;
            await StopCoreAsync().ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(disposeRequested, this);
                Volatile.Write(ref settings, next);
                var started = await StartCoreAsync().ConfigureAwait(false);
                if (started.Phase == BridgePhase.Conflict) throw new BridgeConflictException();
                if (started.Phase == BridgePhase.Error) throw new IOException("The replacement listener did not start.");
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await AwaitStorageAsync(deadline.Token).ConfigureAwait(false);
                ObjectDisposedException.ThrowIf(disposeRequested, this);
                persistence.Commit();
            }
            catch
            {
                try { await StopCoreAsync().ConfigureAwait(false); }
                finally { Volatile.Write(ref settings, previous); }
                if (resume && !disposeRequested) await StartCoreAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally { commands.Release(); }
    }

    private async Task AwaitStorageAsync(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (child is null || child.HasExited) throw new IOException("The replacement listener exited.");
            BridgeHealth health;
            try { health = await probe.ReadAsync(Settings, child.Id, ct).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or HttpRequestException or System.Text.Json.JsonException)
            { health = new(false, false, false); }
            if (health.Reachable)
            {
                if (!health.StorageReady) throw new IOException("The replacement listener cannot read private state.");
                Publish(new(health.SourceReady ? BridgePhase.Ready : BridgePhase.WaitingForCodex, child.Id));
                return;
            }
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
    }

    internal Task<BridgeSnapshot> ControlAsync(string command) => command switch
    {
        "start" => CommandAsync(false, true), "stop" => CommandAsync(true, false), "restart" => CommandAsync(true, true),
        _ => throw new ArgumentException("Invalid bridge action.", nameof(command))
    };
    private async Task<BridgeSnapshot> CommandAsync(bool stop, bool start, bool disposing = false)
    {
        await commands.WaitAsync().ConfigureAwait(false);
        try
        {
            if ((disposed || disposeRequested) && start) throw new ObjectDisposedException(nameof(BackendSupervisor));
            if (disposing) disposed = true;
            if (stop) await StopCoreAsync().ConfigureAwait(false);
            if (!start || wanted) return Snapshot;
            return await StartCoreAsync().ConfigureAwait(false);
        }
        finally { commands.Release(); }
    }

    private async Task StopCoreAsync()
    {
        wanted = false; generation++; lifetime?.Cancel(); lifetime?.Dispose(); lifetime = null;
        var owned = child; child = null;
        if (owned is not null)
        {
            try { await owned.StopAsync(CancellationToken.None).ConfigureAwait(false); }
            finally { await owned.DisposeAsync().ConfigureAwait(false); }
        }
        Publish(new(BridgePhase.Stopped));
    }

    private async Task<BridgeSnapshot> StartCoreAsync()
    {
        wanted = true; generation++; lifetime = new CancellationTokenSource();
        var current = generation; var token = lifetime.Token;
        Publish(new(BridgePhase.Starting));
        try { child = await factory.StartAsync(settings, token).ConfigureAwait(false); }
        catch (BridgeConflictException) { wanted = false; Publish(new(BridgePhase.Conflict, Error: "bridge_in_use")); return Snapshot; }
        catch { wanted = false; Publish(new(BridgePhase.Error, Error: "bridge_start_failed")); return Snapshot; }
        Publish(new(BridgePhase.Starting, child.Id));
        var monitoring = MonitorAsync(current, token);
        lock (monitorsGate) monitors.Add(monitoring);
        _ = monitoring.ContinueWith(completed =>
        {
            lock (monitorsGate)
            {
                if (completed.IsFaulted) monitorFailure ??= completed.Exception!.InnerException ?? completed.Exception;
                monitors.Remove(completed);
            }
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return Snapshot;
    }

    private async Task MonitorAsync(long current, CancellationToken token)
    {
        var failures = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                IBackendProcess? owned;
                HostSettings observedSettings;
                int processId = 0;
                await commands.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (disposeRequested || current != generation || !wanted) return;
                    observedSettings = Settings;
                    owned = child;
                    if (owned is not null && owned.HasExited)
                    {
                        child = null;
                        await owned.DisposeAsync().ConfigureAwait(false);
                        owned = null;
                    }
                    if (owned is not null) processId = owned.Id;
                    else Publish(new(BridgePhase.Recovering));
                }
                finally { commands.Release(); }
                if (owned is null)
                {
                    await delay(TimeSpan.FromSeconds(Math.Min(30, 1 << Math.Min(failures++, 5))), token).ConfigureAwait(false);
                    await commands.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        if (disposeRequested || current != generation || !wanted) return;
                        child = await factory.StartAsync(settings, token).ConfigureAwait(false);
                    }
                    catch (BridgeConflictException) { wanted = false; Publish(new(BridgePhase.Conflict, Error: "bridge_in_use")); return; }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                    catch { Publish(new(BridgePhase.Recovering, Error: "bridge_start_failed")); }
                    finally { commands.Release(); }
                    continue;
                }
                BridgeHealth health;
                try { health = await probe.ReadAsync(observedSettings, processId, token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch { health = new(false, false, false); }
                await commands.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (disposeRequested || current != generation || !wanted || !ReferenceEquals(owned, child)) return;
                    if (health.Reachable) failures = 0;
                    Publish(new(health.Reachable ? health.StorageReady ? health.SourceReady ? BridgePhase.Ready : BridgePhase.WaitingForCodex : BridgePhase.Error : BridgePhase.Starting, processId,
                        health.Reachable && !health.StorageReady ? "storage_unavailable" : null));
                }
                finally { commands.Release(); }
                await delay(TimeSpan.FromSeconds(2), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch
        {
            await commands.WaitAsync().ConfigureAwait(false);
            try { if (current == generation && wanted) Publish(new(BridgePhase.Error, Error: "bridge_observation_failed")); }
            finally { commands.Release(); }
        }
    }

    public ValueTask DisposeAsync()
    { lock (monitorsGate) { disposeRequested = true; return new(disposal ??= Task.Run(DisposeCoreAsync)); } }
    private async Task DisposeCoreAsync()
    {
        Exception? failure = null;
        try { await CommandAsync(true, false, true).ConfigureAwait(false); } catch (Exception error) { failure = error; }
        Task[] active; lock (monitorsGate) active = monitors.ToArray();
        try { await Task.WhenAll(active).ConfigureAwait(false); } catch (Exception error) { failure ??= error; }
        lock (monitorsGate) failure ??= monitorFailure;
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
