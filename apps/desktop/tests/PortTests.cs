using CodexMobile.Host;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static partial class Program
{
    private static int[] FreePorts(int count)
    {
        var listeners = Enumerable.Range(0, count).Select(_ => new TcpListener(IPAddress.Loopback, 0)).ToArray();
        try
        {
            foreach (var listener in listeners) listener.Start();
            return listeners.Select(listener => ((IPEndPoint)listener.LocalEndpoint).Port).ToArray();
        }
        finally { foreach (var listener in listeners) listener.Stop(); }
    }

    private static async Task PortChange()
    {
        foreach (var preview in new[] { true, false })
        {
            var directory = Path.Combine(Root, "port-" + Guid.NewGuid()); Directory.CreateDirectory(directory);
            try
            {
                var ports = FreePorts(2);
                var settings = Settings with { Port = ports[0], Preview = preview, StateDirectory = Path.Combine(directory, "state") };
                if (!preview) settings = settings with { ProtectedPort = ports[0], ProtectedStateDirectory = settings.StateDirectory };
                var file = Path.Combine(directory, "host.json");
                var json = JsonSerializer.SerializeToNode(settings)!.AsObject(); json["futureMetadata"] = "preserved";
                await File.WriteAllTextAsync(file, "\uFEFF" + json.ToJsonString());
                var factory = new Factory();
                await using var host = new BackendSupervisor(settings, factory, new Probe { Health = new(true, false, true) }, new Steps().Delay);
                await using var control = new BridgeControlServer(settings, host, new LaunchApplication(), () => { }); await control.Ready;
                var client = new BridgeControlClient(settings.StateDirectory);
                var owner = (await ControlRead(client)).Status!.HostInstance;
                await host.StartAsync(); var original = factory.Last!;
                await host.ChangePortAsync(ports[1], file);
                var loaded = HostSettings.Load(file);
                Check(loaded.Port == ports[1] && loaded.ProtectedPort == (preview ? settings.ProtectedPort : ports[1]), "Saved port or declared target is stale.");
                Check(loaded.StateDirectory == settings.StateDirectory && loaded.CodexHome == settings.CodexHome && loaded.StartDaemon == settings.StartDaemon, "Port switch changed another profile setting.");
                Check(JsonNode.Parse(await File.ReadAllTextAsync(file))!["futureMetadata"]!.GetValue<string>() == "preserved", "Port switch dropped an unknown setting.");
                Check(original.Stops == 1 && original.Disposes == 1 && factory.Starts == 2, "Port change leaked an owned child.");
                Check(host.Snapshot.Phase == BridgePhase.WaitingForCodex, "Port switch incorrectly required an available Desktop source.");
                var reply = await ControlRead(client);
                Check(reply.Status!.Address == loaded.Address && reply.Status.HostInstance == owner, "Local control reports an obsolete address or host.");
                await host.ChangePortAsync(ports[1], file); Check(factory.Starts == 2, "Applying the current port restarted the server.");
                await host.RestartAsync(); Check(host.Settings.Port == ports[1], "Restart reverted the selected port.");
                await using var reloaded = new BackendSupervisor(HostSettings.Load(file), new Factory(), new Probe(), new Steps().Delay);
                Check(reloaded.Settings.Port == ports[1], "A new host did not load the selected port.");
            }
            finally { Directory.Delete(directory, true); }
        }
    }

    private static async Task PortChangeRefusal()
    {
        var directory = Path.Combine(Root, "port-refusal-" + Guid.NewGuid()); Directory.CreateDirectory(directory);
        try
        {
            var settings = Settings with { StateDirectory = Path.Combine(directory, "state") };
            var file = Path.Combine(directory, "host.json"); await File.WriteAllTextAsync(file, JsonSerializer.Serialize(settings));
            var bytes = await File.ReadAllBytesAsync(file); var factory = new Factory();
            await using var host = new BackendSupervisor(settings, factory, new Probe(), new Steps().Delay);
            await host.StartAsync(); var child = factory.Last!;
            using var foreign = new TcpListener(IPAddress.Loopback, 0); foreign.Start();
            var refused = false;
            try { await host.ChangePortAsync(((IPEndPoint)foreign.LocalEndpoint).Port, file); } catch (BridgeConflictException) { refused = true; }
            Check(refused, "An occupied new port was admitted.");
            foreach (var port in new[] { 0, 1023, 65536, 8787, 8789, 8790, 8791 })
            {
                refused = false; try { await host.ChangePortAsync(port, file); } catch (InvalidOperationException) { refused = true; }
                Check(refused, "An invalid or protected preview port was admitted.");
            }
            Check(factory.Starts == 1 && child.Stops == 0 && host.Settings == settings, "Refused port change interrupted the working child.");
            var saved = await File.ReadAllBytesAsync(file);
            Check(bytes.AsSpan().SequenceEqual(saved), "Refused port change modified saved settings.");
            using var connection = new TcpClient(); await connection.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)foreign.LocalEndpoint).Port);
            Check(connection.Connected, "Port change stopped a foreign listener.");
        }
        finally { Directory.Delete(directory, true); }
    }

    private static async Task PortChangeRollback()
    {
        foreach (var failure in new[] { "start", "storage", "edit" })
        {
            var directory = Path.Combine(Root, "port-rollback-" + Guid.NewGuid()); Directory.CreateDirectory(directory);
            try
            {
                var ports = FreePorts(2); var settings = Settings with { Port = ports[0], StateDirectory = Path.Combine(directory, "state") };
                var file = Path.Combine(directory, "host.json"); var original = JsonSerializer.Serialize(settings);
                await File.WriteAllTextAsync(file, original); var factory = new Factory();
                var probe = new Probe { Read = id => Task.FromResult(new BridgeHealth(true, true, failure != "storage" || id != 2)) };
                await using var host = new BackendSupervisor(settings, factory, probe, new Steps().Delay);
                await host.StartAsync();
                if (failure == "start") factory.Failures = 1;
                if (failure == "edit") factory.BeforeStart = () => File.WriteAllTextAsync(file, original + " ");
                var refused = false;
                try { await host.ChangePortAsync(ports[1], file); } catch (IOException) { refused = true; }
                Check(refused && factory.Starts == 3 && host.Settings == settings, "Failed port change did not restore the previous listener.");
                Check(await File.ReadAllTextAsync(file) == original + (failure == "edit" ? " " : ""), "Rollback overwrote existing settings or a concurrent edit.");
                await Until(() => host.Snapshot.Phase == BridgePhase.Ready);
            }
            finally { Directory.Delete(directory, true); }
        }
    }

    private static async Task PortChangeConcurrency()
    {
        var directory = Path.Combine(Root, "port-concurrency-" + Guid.NewGuid()); Directory.CreateDirectory(directory);
        var held = new TaskCompletionSource<BridgeHealth>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var ports = FreePorts(3); var settings = Settings with { Port = ports[0], StateDirectory = Path.Combine(directory, "state") };
            var file = Path.Combine(directory, "host.json"); await File.WriteAllTextAsync(file, JsonSerializer.Serialize(settings));
            var factory = new Factory(); var probe = new Probe { Read = id => id == 1 ? held.Task : Task.FromResult(new BridgeHealth(true, true, true)) };
            await using var host = new BackendSupervisor(settings, factory, probe, new Steps().Delay);
            await host.StartAsync(); await Until(() => probe.Reads == 1);
            try { await Task.WhenAll(host.ChangePortAsync(ports[1], file), host.ChangePortAsync(ports[2], file)); }
            finally { held.TrySetResult(new(true, false, true)); }
            Check(factory.Starts == 3 && host.Settings.Port == ports[2] && HostSettings.Load(file).Port == ports[2], "Concurrent changes lost a committed port.");
            Check(host.Snapshot.Phase == BridgePhase.Ready && host.Snapshot.ProcessId == 3, "Retired probe replaced current readiness.");
            await host.DisposeAsync();
            var refused = false; try { await host.ChangePortAsync(ports[0], file); } catch (ObjectDisposedException) { refused = true; }
            Check(refused && factory.Starts == 3, "Disposed host admitted a port change.");
        }
        finally { held.TrySetResult(new(true, true, true)); Directory.Delete(directory, true); }
    }

    private static async Task RealPortChange(string runtime)
    {
        var directory = Path.Combine(Root, "real-port-" + Guid.NewGuid()); Directory.CreateDirectory(directory);
        try
        {
            var ports = FreePorts(2); var state = Path.Combine(directory, "state");
            var settings = Settings with { Preview = false, Port = ports[0], ProtectedPort = ports[0],
                StateDirectory = state, ProtectedStateDirectory = state, RuntimeDirectory = runtime, NativeEnabled = false, StartDaemon = false };
            var file = Path.Combine(directory, "host.json"); await File.WriteAllTextAsync(file, JsonSerializer.Serialize(settings));
            using var probe = new LocalBridgeProbe();
            await using var host = new BackendSupervisor(settings, new ServerBackendFactory(), probe);
            await host.StartAsync(); await Until(() => host.Snapshot.Phase == BridgePhase.WaitingForCodex);
            var devices = await File.ReadAllBytesAsync(Path.Combine(state, "devices.json"));
            var previousChild = host.Snapshot.ProcessId;
            await host.ChangePortAsync(ports[1], file);
            Check(host.Snapshot.Phase == BridgePhase.WaitingForCodex && host.Snapshot.ProcessId != previousChild, "Real listener port did not change.");
            var saved = HostSettings.Load(file);
            var health = await probe.ReadAsync(saved, host.Snapshot.ProcessId!.Value, CancellationToken.None);
            Check(health.Reachable && health.StorageReady && !health.SourceReady, "Changed real listener did not authenticate readiness.");
            var after = await File.ReadAllBytesAsync(Path.Combine(state, "devices.json"));
            Check(devices.AsSpan().SequenceEqual(after), "Real port change modified permanent pairing.");
            using (var connection = new TcpClient())
            {
                var closed = false;
                try { await connection.ConnectAsync(IPAddress.Loopback, ports[0]); } catch (SocketException) { closed = true; }
                Check(closed, "Old real listener retained the previous port.");
            }
            await host.DisposeAsync();
            await using var reloaded = new BackendSupervisor(saved, new ServerBackendFactory(), probe);
            await reloaded.StartAsync(); await Until(() => reloaded.Snapshot.Phase == BridgePhase.WaitingForCodex);
            Check(reloaded.Settings.Port == ports[1], "Real host reload reverted the port.");
            await reloaded.StopAsync();
            Check(!File.Exists(Path.Combine(state, "admin.json")) && !File.Exists(Path.Combine(state, "instance.lock")), "Real port change retained the state lease.");
        }
        finally { Directory.Delete(directory, true); }
    }
}
