using CodexMobile.Host;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using System.Text.Json;
using System.Text;
using System.Diagnostics;

internal static partial class Program
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "codex-host-synthetic");
    internal static HostSettings Settings => new() { StateDirectory = Path.Combine(Root, "preview"), RuntimeDirectory = Path.Combine(Root, "runtime"),
        ProtectedStateDirectory = Path.Combine(Root, "production"), ProtectedStateDirectories = [Path.Combine(Root, "legacy-tray")], CodexHome = Path.Combine(Root, "codex"), CodexExecutable = Path.Combine(Root, "codex.exe") };
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(5, timeout.Token);
    }
    private static async Task Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--review-b1")
        {
            await CodexDiscoveryRegression();
            Console.WriteLine("PASS Desktop discovery scopes exact executable identity to the current Windows session");
            return;
        }
        if (args.Length == 1 && args[0] == "--review-b2")
        {
            await SupervisionStatusRegression();
            Console.WriteLine("PASS startup registration and exact live supervision remain independent");
            return;
        }
        if (args.Length == 1 && args[0] == "--pairing-protocol")
        {
            await PairingProtocol();
            Console.WriteLine("PASS desktop pairing protects the local admin route and encodes a short-lived invitation");
            return;
        }
        if (args.Length == 1 && args[0] == "--device-management")
        {
            await DeviceManagementProtocol();
            Console.WriteLine("PASS desktop device management verifies one exact revocation against the active phone list");
            return;
        }
        if (args.Length == 1 && args[0] == "--bridge-release")
        {
            await ReleaseDownloadProtocol();
            Console.WriteLine("PASS authenticated Bridge release discovery verifies downloaded bytes and keeps the token on the API host");
            return;
        }
        if (args.Length == 1 && args[0] == "--bridge-compatibility-catalog")
        {
            await BridgeCompatibilityCatalogRegression();
            Console.WriteLine("PASS Bridge compatibility catalog verifies exact combinations and preserves last-good cached evidence");
            return;
        }
        if (args.Length == 1 && args[0] == "--app-server-status")
        {
            await AppServerStatusRegression();
            Console.WriteLine("PASS managed App Server status distinguishes tested, untested and unknown versions");
            return;
        }
        if (args.Length == 1 && args[0] == "--shared-desktop-update")
        {
            await SharedDesktopUpdateRegression();
            Console.WriteLine("PASS a newer ordinary Desktop after a shared exit prompts for the shared restart");
            return;
        }
        if (args.Length == 2 && args[0] == "--device-management-runtime" && OperatingSystem.IsWindows())
        {
            await RuntimeDeviceManagement(args[1]);
            Console.WriteLine("PASS local Windows Bridge lists and revokes real isolated devices while Codex is waiting");
            return;
        }
        if (OperatingSystem.IsWindows() && args.Contains("--supervise", StringComparer.Ordinal))
        {
            var file = args[Array.IndexOf(args, "--settings") + 1];
            Environment.ExitCode = await WindowsBridgeSupervisor.RunAsync(file, HostSettings.Load(file));
            return;
        }
        var backgroundPeer = args.Contains("--background", StringComparer.Ordinal);
        if (args.Length == 2 && args[0] == "--control-peer" || backgroundPeer)
        {
            try
            {
                var settings = HostSettings.Load(backgroundPeer ? args[Array.IndexOf(args, "--settings") + 1] : args[1]); var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                await using var host = new BackendSupervisor(settings, new Factory(), new Probe(), new Steps().Delay);
                await using var control = new BridgeControlServer(settings, host, new LaunchApplication(), () => stopped.TrySetResult());
                await control.Ready;
                if (!backgroundPeer) Console.WriteLine("READY"); await stopped.Task;
            }
            catch (Exception error) when (backgroundPeer && error is IOException or UnauthorizedAccessException) { Environment.ExitCode = 2; }
            return;
        }
        if (args.Length == 2 && args[0] == "--owned-parent")
        {
            await using var backend = await new ServerBackendFactory().StartAsync(HostSettings.Load(args[1]), CancellationToken.None);
            Console.WriteLine("CHILD " + backend.Id); await Task.Delay(Timeout.Infinite); return;
        }
        if (args.FirstOrDefault() == "--runtime-only")
        {
            Check(args.Length == 2, "Runtime-only mode requires the isolated runtime path.");
            await RunHostedRuntime(args[1]);
            return;
        }
        var tests = new (string Name, Func<Task> Run)[] {
            ("preview rejects production port and overlapping state", PreviewIsolation),
            ("production declares its exact target and rejects linked state before writes", ProductionIsolation),
            ("concurrent start coalesces and stop owns only its child", StartStop),
            ("source loss and recovery keep the same bridge process", SourceRecovery),
            ("restart retries failed factories with bounded backoff", CrashRecovery),
            ("stop cancels a pending recovery", CancelRecovery),
            ("late source observation cannot overwrite a new generation", LateObservation),
            ("dispose serializes with start and prevents resurrection", DisposeRace),
            ("dispose joins retired observations before releasing its probe", DisposeObservation),
            ("dispose immediately closes start and restart admission", DisposeAdmission),
            ("dispose immediately closes automatic recovery admission", DisposeRecoveryAdmission),
            ("C# preview rejects the existing tray port and legacy host configuration", CSharpIsolation),
            ("private readiness accepts the C# owner token and rejects foreign records", CSharpReadiness),
            ("local control reports status without launching the backend or Codex", ControlStatus),
            ("desktop pairing protects the local admin route and encodes a short-lived invitation", PairingProtocol),
            ("desktop device management verifies one exact revocation against the active phone list", DeviceManagementProtocol),
            ("background update downloads default to enabled and preserve the saved choice separately", UpdateDownloadPreference),
            ("authenticated Bridge release discovery verifies downloaded bytes and keeps the token on the API host", ReleaseDownloadProtocol),
            ("managed App Server status distinguishes tested, untested and unknown versions", AppServerStatusRegression),
            ("Bridge compatibility catalog verifies exact combinations and preserves last-good cached evidence", BridgeCompatibilityCatalogRegression),
            ("Desktop discovery scopes exact executable identity to the current Windows session", CodexDiscoveryRegression),
            ("explicit shared restart uses the installed launcher while Desktop is running", SharedModeRestartRegression),
            ("a newer ordinary Desktop after a shared exit prompts for the shared restart", SharedDesktopUpdateRegression),
            ("Desktop queue wake activates only the audited registered protocol with an exact UUID", CodexQueueWakeRegression),
            ("Desktop native queue wake requires the audited owner and never activates a URI", CodexNativeQueueWakeRegression),
            ("startup registration and exact live supervision remain independent", SupervisionStatusRegression),
            ("local control coalesces replay and rejects changed payload or host", ControlReplay),
            ("local control opens the exact Bridge window without launching its backend or ChatGPT Desktop", ControlOpenWindow),
            ("local control reports backend startup failures without a false success", ControlStartupFailure),
            ("local control receipts retain their own outcome across a later host command", ControlOutcomeRace),
            ("local control cannot dispatch unknown fields commands or oversized frames", ControlValidation),
            ("local queue wake validates its payload and binds activation to the current host and operation", ControlQueueWake),
            ("local control drains an admitted operation after its caller disconnects", ControlDrain),
            ("local quit returns its receipt and signals the host exactly once", ControlQuit),
            ("occupied candidate port never starts or stops a foreign server", ForeignPort),
            ("port changes persist the exact profile and current control address", PortChange),
            ("occupied and invalid ports preserve the running backend and settings", PortChangeRefusal),
            ("failed port starts and concurrent configuration edits roll back safely", PortChangeRollback),
            ("concurrent port changes serialize and stale probes retain their generation", PortChangeConcurrency)
        };
        foreach (var test in tests) { await test.Run(); Console.WriteLine("PASS " + test.Name); }
        Console.WriteLine($"Desktop host: {tests.Length} behavioral checks passed.");
        if (args.Length == 2 && args[0] == "--runtime") await RunHostedRuntime(args[1]);
    }
    private static async Task RunHostedRuntime(string runtime)
    {
        foreach (var mode in new[] { "stop", "http", "parent-loss", "production" })
        { await RealServer(runtime, mode); Console.WriteLine("PASS C# owned runtime " + mode + " preserves state and releases its lease"); }
        await RealPortChange(runtime); Console.WriteLine("PASS C# owned runtime port-change preserves state and releases its lease");
        if (OperatingSystem.IsWindows())
        {
            await RuntimeDeviceManagement(runtime);
            Console.WriteLine("PASS local Windows Bridge lists and revokes real isolated devices while Codex is waiting");
        }
    }
    private static async Task RealServer(string runtime, string mode)
    {
        var directory = Path.Combine(Root, "server-" + Guid.NewGuid()); Directory.CreateDirectory(directory);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        var settings = Settings with { RuntimeDirectory = runtime, Port = port, StateDirectory = Path.Combine(directory, "state"), NativeEnabled = false, StartDaemon = false };
        if (mode == "production") settings = settings with { Preview = false, ProfileId = "synthetic-production", ProtectedPort = port, ProtectedStateDirectory = settings.StateDirectory };
        IBackendProcess? backend = null; Process? parent = null; Process? orphan = null;
        try
        {
            if (mode == "parent-loss")
            {
                var file = Path.Combine(directory, "host.json"); await File.WriteAllTextAsync(file, JsonSerializer.Serialize(settings), deadline.Token);
                var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                start.ArgumentList.Add("--owned-parent"); start.ArgumentList.Add(file); parent = Process.Start(start)!;
                var line = await parent.StandardOutput.ReadLineAsync(deadline.Token);
                Check(line?.StartsWith("CHILD ", StringComparison.Ordinal) == true, "Owned synthetic parent did not publish its child.");
                orphan = Process.GetProcessById(int.Parse(line![6..], System.Globalization.CultureInfo.InvariantCulture));
            }
            else backend = await new ServerBackendFactory().StartAsync(settings, deadline.Token);
            var id = backend?.Id ?? orphan!.Id; using var probe = new LocalBridgeProbe();
            await UntilReady(async () =>
            {
                Check(backend?.HasExited != true && orphan?.HasExited != true, "C# runtime exited before readiness.");
                var health = await probe.ReadAsync(settings, id, deadline.Token); return health.Reachable && health.StorageReady && !health.SourceReady;
            }, deadline.Token);
            var original = await File.ReadAllBytesAsync(Path.Combine(settings.StateDirectory, "devices.json"), deadline.Token);
            if (mode == "production")
            {
                using var admin = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(settings.StateDirectory, "admin.json"), deadline.Token));
                using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
                client.DefaultRequestHeaders.Add("x-pc-admin", admin.RootElement.GetProperty("token").GetString());
                using var response = await client.GetAsync(settings.Address + "/internal/readiness", deadline.Token);
                using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token));
                Check(response.StatusCode == HttpStatusCode.ServiceUnavailable && !body.RootElement.GetProperty("ready").GetBoolean(), "Cold production source incorrectly reported ready.");
                Check(body.RootElement.GetProperty("storage").GetString() == "ready" && !body.RootElement.TryGetProperty("migration", out _), "Production mode/target did not reach the packaged server.");
            }
            if (mode == "http")
            {
                using var admin = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(settings.StateDirectory, "admin.json"), deadline.Token));
                using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
                client.DefaultRequestHeaders.Add("x-pc-admin", admin.RootElement.GetProperty("token").GetString());
                using var response = await client.PostAsync(settings.Address + "/internal/shutdown", new StringContent("{}", Encoding.UTF8, "application/json"), deadline.Token);
                Check(response.StatusCode == HttpStatusCode.Accepted, "Private C# shutdown was refused.");
                await Until(() => Task.FromResult(backend!.HasExited), deadline.Token);
            }
            else if (mode == "parent-loss")
            {
                parent!.Kill(); await parent.WaitForExitAsync(deadline.Token); await orphan!.WaitForExitAsync(deadline.Token);
                Check(orphan.ExitCode == 0, "Parent pipe loss did not drain C# runtime cleanly.");
            }
            else await backend!.StopAsync(deadline.Token);
            Check(!File.Exists(Path.Combine(settings.StateDirectory, "admin.json")) && !File.Exists(Path.Combine(settings.StateDirectory, "instance.lock")), "C# runtime retained an owner record after shutdown.");
            var stopped = await File.ReadAllBytesAsync(Path.Combine(settings.StateDirectory, "devices.json"), deadline.Token);
            Check(original.AsSpan().SequenceEqual(stopped), "Stopping changed permanent C# identity.");
            if (backend is not null) { await backend.DisposeAsync(); backend = null; }
            await using var replacement = await new ServerBackendFactory().StartAsync(settings, deadline.Token);
            await UntilReady(async () => (await probe.ReadAsync(settings, replacement.Id, deadline.Token)).Reachable, deadline.Token);
            var reopened = await File.ReadAllBytesAsync(Path.Combine(settings.StateDirectory, "devices.json"), deadline.Token);
            Check(original.AsSpan().SequenceEqual(reopened), "Restart replaced permanent C# identity.");
            await replacement.StopAsync(deadline.Token);
        }
        catch
        {
            var log = Path.Combine(settings.LogDirectory, "bridge.log");
            if (File.Exists(log)) { var text = await File.ReadAllTextAsync(log); Console.Error.WriteLine(text[^Math.Min(text.Length, 4096)..]); }
            throw;
        }
        finally
        {
            // Only processes created above are eligible for last-resort cleanup.
            if (parent is { HasExited: false }) { parent.Kill(); await parent.WaitForExitAsync(); }
            if (orphan is { HasExited: false }) { orphan.Kill(); await orphan.WaitForExitAsync(); }
            if (backend is not null) await backend.DisposeAsync(); orphan?.Dispose(); parent?.Dispose();
            Directory.Delete(directory, true);
        }
    }
    private static async Task Until(Func<Task<bool>> condition, CancellationToken ct)
    { while (!await condition()) await Task.Delay(20, ct); }
    private static Task UntilReady(Func<Task<bool>> condition, CancellationToken ct) => Until(async () =>
    {
        try { return await condition(); }
        catch (IOException) { return false; }
        catch (HttpRequestException) { return false; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }, ct);
    private static Task CSharpIsolation()
    {
        var failed = false; try { (Settings with { Port = 8789 }).Validate(); } catch (InvalidOperationException) { failed = true; }
        Check(failed, "C# preview admitted the current tray port.");
        failed = false; try { (Settings with { Schema = 1 }).Validate(); } catch (InvalidOperationException) { failed = true; }
        Check(failed, "C# host admitted the legacy Node configuration.");
        return Task.CompletedTask;
    }
    private static async Task CSharpReadiness()
    {
        var state = Path.Combine(Root, "probe-" + Guid.NewGuid()); Directory.CreateDirectory(state);
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var settings = Settings with { Port = ((IPEndPoint)listener.LocalEndpoint).Port, StateDirectory = state };
        var token = new string('a', 64); var id = Environment.ProcessId;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(state, "admin.json"), JsonSerializer.Serialize(new { pid = id, port = settings.Port, token }));
            using var probe = new LocalBridgeProbe();
            var serving = Task.Run(async () =>
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var client = await listener.AcceptTcpClientAsync(deadline.Token); using var stream = client.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true); var headers = new List<string>(); string? line;
                while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(deadline.Token))) headers.Add(line);
                Check(headers.Contains("x-pc-admin: " + token), "Probe did not use only its private C# token.");
                var body = "{\"source\":\"ready\",\"storage\":\"ready\",\"migration\":\"incomplete\"}";
                await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 503 Service Unavailable\r\nContent-Type: application/json\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\n\r\n" + body), deadline.Token);
            });
            var health = await probe.ReadAsync(settings, id, CancellationToken.None);
            Check(health == new BridgeHealth(true, true, true), "C# admin token could not read readiness."); await serving;
            Check(!(await probe.ReadAsync(settings, id + 1, CancellationToken.None)).Reachable, "Probe accepted a foreign owner record.");
        }
        finally { Directory.Delete(state, true); }
    }
    private static Task ProductionIsolation()
    {
        var parent = Path.Combine(Root, "production-check-" + Guid.NewGuid()); var target = Path.Combine(parent, "state");
        var settings = Settings with { Preview = false, ProfileId = "synthetic-production", StateDirectory = target, ProtectedStateDirectory = target, Port = 17901, ProtectedPort = 17901 };
        settings.Validate();
        foreach (var value in new[] { settings with { Port = 17902 }, settings with { StateDirectory = target + "-other" },
            settings with { ProtectedStateDirectories = [parent] }, settings with { RuntimeDirectory = target } })
        {
            var failed = false; try { value.Validate(); } catch (InvalidOperationException) { failed = true; }
            Check(failed, "Unsafe production target was admitted.");
        }
        Check(!Directory.Exists(parent), "Production validation wrote target state.");
        Directory.CreateDirectory(parent);
        var real = Path.Combine(parent, "real"); var linked = Path.Combine(parent, "linked"); Directory.CreateDirectory(real);
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var command = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { "/c", "mklink", "/J", linked, real }) command.ArgumentList.Add(argument);
                using var creation = Process.Start(command)!;
                if (!creation.WaitForExit(5000)) { creation.Kill(); creation.WaitForExit(); throw new Exception("Synthetic junction creation timed out."); }
                Check(creation.ExitCode == 0, "Synthetic junction creation failed.");
            }
            else Directory.CreateSymbolicLink(linked, real);
            var failed = false; try { (settings with { StateDirectory = linked, ProtectedStateDirectory = linked }).Validate(); } catch (InvalidOperationException) { failed = true; }
            Check(failed && !Directory.Exists(Path.Combine(real, "host-logs")), "Production followed linked state before its child validation.");
            Directory.CreateDirectory(target);
            Directory.Move(linked, settings.LogDirectory);
            failed = false; try { settings.Validate(); } catch (InvalidOperationException) { failed = true; }
            Check(failed && !File.Exists(Path.Combine(real, "host.jsonl")), "Host logging admitted a linked diagnostic directory.");
            Directory.Delete(settings.LogDirectory);
        }
        finally
        {
            Check(Path.GetFullPath(parent).StartsWith(Path.GetFullPath(Root) + Path.DirectorySeparatorChar, StringComparison.Ordinal), "Synthetic cleanup left its owner root.");
            Directory.Delete(parent, true);
        }
        return Task.CompletedTask;
    }
    private static Task PreviewIsolation()
    {
        Settings.Validate();
        foreach (var value in new[] { Settings with { Port = 8787 }, Settings with { StateDirectory = Settings.ProtectedStateDirectory },
            Settings with { StateDirectory = Path.Combine(Settings.ProtectedStateDirectory, "nested") },
            Settings with { StateDirectory = Root }, Settings with { RuntimeDirectory = Settings.StateDirectory }, Settings with { Port = 0 } })
        {
            var failed = false; try { value.Validate(); } catch (InvalidOperationException) { failed = true; }
            Check(failed, "Unsafe preview setting was admitted.");
        }
        return Task.CompletedTask;
    }
    private static async Task StartStop()
    {
        var factory = new Factory(); var steps = new Steps();
        await using var host = new BackendSupervisor(Settings, factory, new Probe(), steps.Delay);
        await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => host.StartAsync()));
        await Until(() => host.Snapshot.Phase == BridgePhase.Ready);
        Check(factory.Starts == 1, "Concurrent starts created duplicate children.");
        var child = factory.Last!; await Task.WhenAll(host.StopAsync(), host.StopAsync());
        Check(child.Stops == 1 && child.Disposes == 1 && host.Snapshot.Phase == BridgePhase.Stopped, "Stop did not retire exactly one owner.");
    }
    private static async Task SourceRecovery()
    {
        var factory = new Factory(); var steps = new Steps(); var probe = new Probe();
        await using var host = new BackendSupervisor(Settings, factory, probe, steps.Delay);
        await host.StartAsync(); await Until(() => host.Snapshot.Phase == BridgePhase.Ready);
        probe.Health = new(true, false, true); (await steps.Next(2)).Release();
        await Until(() => host.Snapshot.Phase == BridgePhase.WaitingForCodex);
        probe.Health = new(true, true, true); (await steps.Next(2)).Release();
        await Until(() => host.Snapshot.Phase == BridgePhase.Ready);
        Check(factory.Starts == 1 && factory.Last!.Stops == 0, "A source outage restarted the BFF.");
    }
    private static async Task CrashRecovery()
    {
        var factory = new Factory(); var steps = new Steps();
        await using var host = new BackendSupervisor(Settings, factory, new Probe(), steps.Delay);
        await host.StartAsync(); var original = factory.Last!;
        var poll = await steps.Next(2); original.Exited = true; factory.Failures = 7; poll.Release();
        foreach (var seconds in new[] { 1, 2, 4, 8, 16, 30, 30, 30 }) (await steps.Next(seconds)).Release();
        await Until(() => factory.Starts == 9 && host.Snapshot.Phase == BridgePhase.Ready);
        Check(original.Disposes == 1, "Crashed child was disposed more than once.");
    }
    private static async Task CancelRecovery()
    {
        var factory = new Factory(); var steps = new Steps();
        await using var host = new BackendSupervisor(Settings, factory, new Probe(), steps.Delay);
        await host.StartAsync(); var poll = await steps.Next(2); factory.Last!.Exited = true; poll.Release();
        await steps.Next(1); await host.StopAsync();
        Check(factory.Starts == 1 && host.Snapshot.Phase == BridgePhase.Stopped, "Cancelled recovery restarted its child.");
    }
    private static async Task LateObservation()
    {
        var factory = new Factory(); var steps = new Steps(); var held = new TaskCompletionSource<BridgeHealth>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new Probe { Read = id => id == 1 ? held.Task : Task.FromResult(new BridgeHealth(true, true, true)) };
        await using var host = new BackendSupervisor(Settings, factory, probe, steps.Delay);
        await host.StartAsync(); await Until(() => probe.Reads == 1); await host.RestartAsync();
        await Until(() => host.Snapshot.Phase == BridgePhase.Ready && host.Snapshot.ProcessId == 2);
        held.SetResult(new(true, false, true)); await Until(() => held.Task.IsCompleted);
        await host.StopAsync(); Check(host.Snapshot.Phase == BridgePhase.Stopped, "Stale observation changed a stopped host.");
    }
    private static async Task DisposeRace()
    {
        var factory = new Factory(); var host = new BackendSupervisor(Settings, factory, new Probe(), new Steps().Delay);
        await Task.WhenAll(host.StartAsync(), host.DisposeAsync().AsTask());
        Check(factory.Last!.Stops == 1 && host.Snapshot.Phase == BridgePhase.Stopped, "Dispose leaked a child.");
        var rejected = false; try { await host.StartAsync(); } catch (ObjectDisposedException) { rejected = true; }
        Check(rejected, "Disposed supervisor accepted start.");
    }
    private static async Task DisposeObservation()
    {
        var factory = new Factory(); var held = new TaskCompletionSource<BridgeHealth>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new Probe { Read = id => id == 1 ? held.Task : Task.FromResult(new BridgeHealth(true, true, true)) };
        var host = new BackendSupervisor(Settings, factory, probe, new Steps().Delay);
        try
        {
            await host.StartAsync(); await Until(() => probe.Reads == 1); await host.RestartAsync();
            await Until(() => host.Snapshot.ProcessId == 2 && host.Snapshot.Phase == BridgePhase.Ready);
            var closing = host.DisposeAsync().AsTask(); await Until(() => host.Snapshot.Phase == BridgePhase.Stopped);
            Check(!closing.IsCompleted, "Dispose returned while a retired generation still used its probe.");
            held.TrySetResult(new(true, false, true)); await closing;
            Check(factory.Last!.Disposes == 1 && host.Snapshot.Phase == BridgePhase.Stopped, "Retired observation changed disposed host.");
        }
        finally { held.TrySetResult(new(true, true, true)); await host.DisposeAsync(); }
    }
    private static async Task DisposeAdmission()
    {
        var factory = new Factory(); var host = new BackendSupervisor(Settings, factory, new Probe(), new Steps().Delay);
        var closing = host.DisposeAsync().AsTask();
        foreach (var command in new Func<Task>[] { host.StartAsync, host.RestartAsync })
        {
            var rejected = false; try { await command(); } catch (ObjectDisposedException) { rejected = true; }
            Check(rejected, "Host admitted a start after Dispose was requested.");
        }
        await closing; Check(factory.Starts == 0, "Disposed host started a child before cleanup ran.");
    }
    private static async Task DisposeRecoveryAdmission()
    {
        var factory = new Factory(); var steps = new Steps(); Task? closing = null;
        var host = new BackendSupervisor(Settings, factory, new Probe(), (interval, token) => interval == TimeSpan.FromSeconds(1) ? Task.CompletedTask : steps.Delay(interval, token));
        host.Changed += value => { if (value.Phase == BridgePhase.Recovering) closing = host.DisposeAsync().AsTask(); };
        try
        {
            await host.StartAsync(); await Until(() => host.Snapshot.Phase == BridgePhase.Ready);
            var poll = await steps.Next(2); factory.Last!.Exited = true; poll.Release();
            await Until(() => closing is not null); await closing!;
            Check(factory.Starts == 1 && host.Snapshot.Phase == BridgePhase.Stopped, "Automatic recovery started a child after Dispose was requested.");
        }
        finally { await host.DisposeAsync(); }
    }
    private static async Task ForeignPort()
    {
        using var foreign = new TcpListener(IPAddress.Loopback, 0); foreign.Start();
        var settings = Settings with { Port = ((IPEndPoint)foreign.LocalEndpoint).Port };
        await using var host = new BackendSupervisor(settings, new ServerBackendFactory(), new Probe());
        await host.StartAsync(); Check(host.Snapshot.Phase == BridgePhase.Conflict, "Foreign port was taken over.");
        using var connection = new TcpClient(); await connection.ConnectAsync(IPAddress.Loopback, settings.Port);
        Check(connection.Connected, "Foreign listener was stopped.");
    }
    private sealed class Child(int id) : IBackendProcess
    {
        public int Id => id;
        public bool Exited; public int Stops; public int Disposes;
        public bool HasExited => Disposes == 0 ? Exited : throw new ObjectDisposedException(nameof(Child));
        public Func<Task>? BeforeStop;
        public async Task StopAsync(CancellationToken token) { Stops++; if (BeforeStop is not null) await BeforeStop(); Exited = true; }
        public ValueTask DisposeAsync() { Disposes++; return ValueTask.CompletedTask; }
    }
    private sealed class Factory : IBackendFactory
    {
        public int Starts; public int Failures; public Child? Last;
        public Func<Task>? BeforeStart;
        public async Task<IBackendProcess> StartAsync(HostSettings settings, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Starts++;
            if (BeforeStart is not null) await BeforeStart();
            if (Failures-- > 0) throw new IOException("Synthetic factory failure.");
            Last = new Child(Starts); return Last;
        }
    }
    private sealed class Probe : IBridgeProbe
    {
        public BridgeHealth Health = new(true, true, true); public int Reads;
        public Func<int, Task<BridgeHealth>>? Read;
        public Task<BridgeHealth> ReadAsync(HostSettings settings, int id, CancellationToken token) { Reads++; return Read?.Invoke(id) ?? Task.FromResult(Health); }
    }
    private sealed class Steps
    {
        private readonly Channel<Step> channel = Channel.CreateUnbounded<Step>();
        public async Task Delay(TimeSpan span, CancellationToken token)
        { var step = new Step(span); await channel.Writer.WriteAsync(step, token); await step.Completion.Task.WaitAsync(token); }
        public async Task<Step> Next(int seconds)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var step = await channel.Reader.ReadAsync(timeout.Token); Check(step.Span == TimeSpan.FromSeconds(seconds), "Unexpected recovery interval."); return step;
        }
    }
    private sealed class Step(TimeSpan span)
    { public TimeSpan Span => span; public TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously); public void Release() => Completion.TrySetResult(); }
}
