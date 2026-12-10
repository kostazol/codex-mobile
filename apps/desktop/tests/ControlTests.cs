using CodexMobile.Host;
using System.IO.Pipes;
using System.Buffers.Binary;
using System.Text.Json;

internal static partial class Program
{
    private static HostSettings ControlSettings() => Settings with { StateDirectory = Path.Combine(Root, "control-" + Guid.NewGuid()), ProfileId = "synthetic-control" };
    private sealed class LaunchApplication : IBridgeApplication
    {
        public int Starts; public bool Running;
        public bool QueueWakeAvailable { get; set; }
        public List<string> WakeChecks { get; } = [];
        public List<string> Wakes { get; } = [];
        public bool IsRunning() => Running;
        public Task<bool> StartAsync() { Starts++; var changed = !Running; Running = true; return Task.FromResult(changed); }
        public bool AvailableQueueWake(string threadId) { WakeChecks.Add(threadId); return QueueWakeAvailable; }
        public bool WakeQueue(string threadId)
        {
            if (!QueueWakeAvailable) return false;
            Wakes.Add(threadId);
            return true;
        }
    }
    private static async Task<BridgeControlReply> ControlRead(BridgeControlClient client, string command = "status", string? host = null,
        string? operation = null, string? threadId = null)
    {
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        return await client.SendAsync(new(command, operation ?? Guid.NewGuid().ToString(), host, threadId), ct.Token);
    }
    private static async Task ControlStatus()
    {
        var settings = ControlSettings(); var factory = new Factory(); var launch = new LaunchApplication();
        await using var host = new BackendSupervisor(settings, factory, new Probe(), new Steps().Delay);
        await using var server = new BridgeControlServer(settings, host, launch, () => { }); await server.Ready;
        var reply = await ControlRead(new(settings.StateDirectory));
        Check(reply.Error is null && reply.Status?.Backend.Phase == BridgePhase.Stopped && reply.Status.HostPid == Environment.ProcessId, "Control status did not describe its current owner.");
        var json = JsonSerializer.Serialize(reply, BridgeControlWire.Json);
        Check(!json.Contains(settings.CodexHome, StringComparison.Ordinal) && !json.Contains(settings.StateDirectory, StringComparison.Ordinal) && !json.Contains("token", StringComparison.OrdinalIgnoreCase), "Control status exposed private authority or profile paths.");
        Check(factory.Starts == 0 && launch.Starts == 0, "Status launched a backend or native app.");
    }
    private static async Task ControlReplay()
    {
        var settings = ControlSettings(); var factory = new Factory(); var launch = new LaunchApplication();
        await using var host = new BackendSupervisor(settings, factory, new Probe(), new Steps().Delay);
        await using var server = new BridgeControlServer(settings, host, launch, () => { }); await server.Ready; var client = new BridgeControlClient(settings.StateDirectory);
        var owner = (await ControlRead(client)).Status!.HostInstance; var operation = Guid.NewGuid().ToString();
        var replies = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ControlRead(client, "start", owner, operation)));
        Check(replies.All(reply => reply.Error is null) && factory.Starts == 1, "Replayed start created another child.");
        Check((await ControlRead(client, "stop", owner, operation)).Error == "operation_conflict", "Same operation accepted a changed payload.");
        Check((await ControlRead(client, "stop", Guid.NewGuid().ToString())).Error == "bridge_changed" && factory.Last!.Stops == 0, "Stale host request stopped a replacement owner.");
        var launching = Guid.NewGuid().ToString(); await ControlRead(client, "codex-start", owner, launching); await ControlRead(client, "codex-start", owner, launching);
        Check(launch.Starts == 1 && (await ControlRead(client, "codex-status")).Status!.CodexRunning, "Native app start replay was not coalesced.");
    }

    private static async Task ControlOpenWindow()
    {
        var settings = ControlSettings(); var factory = new Factory(); var launch = new LaunchApplication();
        await using var host = new BackendSupervisor(settings, factory, new Probe(), new Steps().Delay);
        var shows = 0;
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new BridgeControlServer(settings, host, launch, () => { }, ct =>
        {
            Interlocked.Increment(ref shows);
            return shown.Task.WaitAsync(ct);
        });
        await server.Ready;
        var client = new BridgeControlClient(settings.StateDirectory);
        var owner = (await ControlRead(client)).Status!.HostInstance;
        Check((await ControlRead(client, "open")).Error == "bridge_changed" &&
            (await ControlRead(client, "open", Guid.NewGuid().ToString())).Error == "bridge_changed" &&
            (await ControlRead(client, "open", owner, threadId: Guid.NewGuid().ToString())).Error == "invalid_control_request" &&
            shows == 0, "Opening Bridge admitted an unauthenticated owner or extra parameters.");
        var operation = Guid.NewGuid().ToString();
        var first = ControlRead(client, "open", owner, operation);
        var retry = ControlRead(client, "open", owner, operation);
        try
        {
            await Until(() => Volatile.Read(ref shows) > 0);
            Check(!first.IsCompleted, "Opening Bridge acknowledged before the tray showed its window.");
        }
        finally { shown.TrySetResult(); }
        var reply = await first;
        Check(reply.Error is null && reply.Status?.HostInstance == owner && reply == await retry &&
            shows == 1 && factory.Starts == 0 && launch.Starts == 0,
            "Reopening an existing Bridge changed its backend or launched ChatGPT Desktop.");
    }

    private static async Task ControlValidation()
    {
        var settings = ControlSettings(); var factory = new Factory(); var launch = new LaunchApplication();
        await using var host = new BackendSupervisor(settings, factory, new Probe(), new Steps().Delay);
        await using var server = new BridgeControlServer(settings, host, launch, () => { }); await server.Ready; var client = new BridgeControlClient(settings.StateDirectory);
        Check((await ControlRead(client, "turn/start")).Error == "invalid_control_request", "Unknown native command reached control dispatch.");
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        foreach (var oversize in new[] { false, true })
        {
            await using var pipe = new NamedPipeClientStream(".", BridgeControlWire.PipeName(settings.StateDirectory), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(ct.Token);
            if (oversize) { var header = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(header, 8193); await pipe.WriteAsync(header, ct.Token); }
            else await BridgeControlWire.WriteAsync(pipe, new { command = "status", operationId = Guid.NewGuid().ToString(), unexpected = true }, ct.Token);
            Check((await BridgeControlWire.ReadAsync<BridgeControlReply>(pipe, ct.Token)).Error == "invalid_control_request", "Malformed control input was admitted.");
        }
        Check(factory.Starts == 0 && launch.Starts == 0, "Malformed input changed backend/native state.");
    }
    private static async Task ControlQueueWake()
    {
        const string statusCommand = "codex-queue-wake-status";
        const string wakeCommand = "codex-queue-wake";
        var settings = ControlSettings(); var factory = new Factory(); var launch = new LaunchApplication();
        await using var host = new BackendSupervisor(settings, factory, new Probe(), new Steps().Delay);
        await using var server = new BridgeControlServer(settings, host, launch, () => { }); await server.Ready;
        var client = new BridgeControlClient(settings.StateDirectory);
        var owner = (await ControlRead(client)).Status!.HostInstance;
        var threadId = Guid.NewGuid().ToString();
        foreach (var command in new[] { "status", "start", "stop", "restart", "quit", "codex-status", "codex-start" })
            Check((await ControlRead(client, command, owner, threadId: threadId)).Error == "invalid_control_request", "A legacy command admitted a thread ID.");
        foreach (var invalid in new[] { null, "", " " + threadId, "{" + threadId + "}", threadId + "?prompt=untrusted" })
        {
            Check((await ControlRead(client, statusCommand, threadId: invalid)).Error == "invalid_control_request", "Wake status admitted an invalid thread ID.");
            Check((await ControlRead(client, wakeCommand, owner, threadId: invalid)).Error == "invalid_control_request", "Wake admitted an invalid thread ID.");
        }
        Check((await ControlRead(client, statusCommand, owner, threadId: threadId)).Error == "invalid_control_request", "Read-only wake status admitted a host binding.");
        Check((await ControlRead(client, wakeCommand, threadId: threadId)).Error == "bridge_changed", "Wake did not require a host binding.");
        Check((await ControlRead(client, wakeCommand, Guid.NewGuid().ToString(), threadId: threadId)).Error == "bridge_changed", "Stale host binding admitted a wake.");
        Check(launch.WakeChecks.Count == 0 && launch.Wakes.Count == 0, "Refused requests reached the launcher.");

        var unavailableStatus = await ControlRead(client, statusCommand, threadId: threadId);
        Check(unavailableStatus.Error == "desktop_queue_wake_unavailable" && unavailableStatus.Status is null,
            "Unavailable wake status gave an affirmative receipt.");
        var refusedId = Guid.NewGuid().ToString();
        var unavailableWake = await ControlRead(client, wakeCommand, owner, refusedId, threadId);
        Check(unavailableWake.Error == "desktop_queue_wake_unavailable" && unavailableWake.Status is null, "Unavailable wake gave an affirmative receipt.");
        launch.QueueWakeAvailable = true;
        var available = await ControlRead(client, statusCommand, threadId: threadId);
        Check(available.Error is null && available.Status?.HostInstance == owner && launch.WakeChecks.SequenceEqual(new[] { threadId, threadId })
            && launch.Wakes.Count == 0, "Wake status did not check the exact thread without activating it.");
        Check((await ControlRead(client, wakeCommand, owner, refusedId, threadId)) == unavailableWake && launch.Wakes.Count == 0,
            "Replay activated a previously refused wake.");

        var operationId = Guid.NewGuid().ToString();
        var replies = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ControlRead(client, wakeCommand, owner, operationId, threadId)));
        Check(replies.All(reply => reply == replies[0] && reply.Error is null && reply.Status?.HostInstance == owner)
            && launch.Wakes.SequenceEqual(new[] { threadId }), "Concurrent wake replays changed the receipt or repeated activation.");
        Check((await ControlRead(client, wakeCommand, owner, operationId, Guid.NewGuid().ToString())).Error == "operation_conflict",
            "A wake operation ID admitted a different thread.");
        Check(factory.Starts == 0 && launch.Starts == 0 && launch.Wakes.Count == 1, "Wake control changed other backend or Desktop state.");
    }
    private static async Task ControlStartupFailure()
    {
        var settings = ControlSettings(); var factory = new Factory { Failures = 1 };
        await using var host = new BackendSupervisor(settings, factory, new Probe(), new Steps().Delay);
        await using var server = new BridgeControlServer(settings, host, new LaunchApplication(), () => { }); await server.Ready; var client = new BridgeControlClient(settings.StateDirectory);
        var owner = (await ControlRead(client)).Status!.HostInstance; var operation = Guid.NewGuid().ToString();
        var reply = await ControlRead(client, "start", owner, operation);
        Check(reply.Error == "bridge_start_failed" && reply.Status!.Backend.Phase == BridgePhase.Error, "CLI falsely accepted a refused backend start.");
        Check((await ControlRead(client, "start", owner, operation)) == reply && factory.Starts == 1, "Failed start receipt was not replayed exactly.");
    }
    private static async Task ControlOutcomeRace()
    {
        for (var attempt = 0; attempt < 64; attempt++)
        {
            var settings = ControlSettings(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); Task? following = null;
            var factory = new Factory { Failures = 1, BeforeStart = () => { entered.TrySetResult(); return release.Task; } };
            await using var host = new BackendSupervisor(settings, factory, new Probe(), new Steps().Delay);
            host.Changed += value => { if (value.Phase == BridgePhase.Error) following = host.StopAsync(); };
            await using var server = new BridgeControlServer(settings, host, new LaunchApplication(), () => { }); await server.Ready; var client = new BridgeControlClient(settings.StateDirectory);
            var owner = (await ControlRead(client)).Status!.HostInstance; var operation = Guid.NewGuid().ToString();
            var first = ControlRead(client, "start", owner, operation);
            try
            {
                await entered.Task; release.TrySetResult(); var reply = await first;
                await Until(() => following is not null); await following!;
                Check(reply.Error == "bridge_start_failed" && reply.Status!.Backend.Phase == BridgePhase.Error, "A later host action replaced the first command's exact receipt.");
                Check((await ControlRead(client, "start", owner, operation)) == reply && factory.Starts == 1, "Replayed first outcome changed after a later host command.");
            }
            finally { release.TrySetResult(); }
        }
    }
    private static async Task ControlDrain()
    {
        var settings = ControlSettings(); var factory = new Factory(); var launch = new LaunchApplication();
        await using var host = new BackendSupervisor(settings, factory, new Probe(), new Steps().Delay);
        var server = new BridgeControlServer(settings, host, launch, () => { }); await server.Ready; var client = new BridgeControlClient(settings.StateDirectory);
        var owner = (await ControlRead(client)).Status!.HostInstance; await ControlRead(client, "start", owner);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Last!.BeforeStop = () => { entered.TrySetResult(); return held.Task; };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var request = client.SendAsync(new("stop", Guid.NewGuid().ToString(), owner), stop.Token);
        try
        {
            await entered.Task.WaitAsync(stop.Token); stop.Cancel(); try { await request; } catch (OperationCanceledException) { }
            var closing = server.DisposeAsync().AsTask(); Check(!closing.IsCompleted, "Control disposal abandoned admitted stop after caller disconnect.");
            held.TrySetResult(); await closing;
            Check(factory.Last!.Stops == 1 && factory.Last.Disposes == 1, "Control drain did not retire its one owned child.");
        }
        finally { held.TrySetResult(); await server.DisposeAsync(); }
    }
    private static async Task ControlQuit()
    {
        var settings = ControlSettings(); var factory = new Factory(); var launch = new LaunchApplication(); var signals = 0;
        await using var host = new BackendSupervisor(settings, factory, new Probe(), new Steps().Delay);
        await using var server = new BridgeControlServer(settings, host, launch, () => Interlocked.Increment(ref signals)); await server.Ready; var client = new BridgeControlClient(settings.StateDirectory);
        var owner = (await ControlRead(client)).Status!.HostInstance; await ControlRead(client, "start", owner); var operation = Guid.NewGuid().ToString();
        var reply = await ControlRead(client, "quit", owner, operation); Check(reply.Error is null && reply.Status!.Backend.Phase == BridgePhase.Stopped, "Quit did not return its drained state.");
        await Until(() => Volatile.Read(ref signals) == 1); await ControlRead(client, "quit", owner, operation);
        Check(signals == 1 && factory.Last!.Disposes == 1, "Quit replay repeated its host signal or child disposal.");
    }
}
