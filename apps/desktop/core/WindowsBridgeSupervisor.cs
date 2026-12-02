using System.Diagnostics;
using System.Runtime.Versioning;

namespace CodexMobile.Host;

/// <summary>Per-session parent for the exact sibling Bridge. A successful Quit ends supervision.</summary>
[SupportedOSPlatform("windows")]
public static class WindowsBridgeSupervisor
{
    public static async Task<int> RunAsync(string settingsFile, HostSettings settings, CancellationToken ct = default)
    {
        settings.Validate();
        using var instance = new Mutex(true, BridgeSupervisionNames.Mutex(settings.StateDirectory), out var created);
        if (!created) return 0;
        using var current = Process.GetCurrentProcess();
        var session = current.SessionId;
        var supervisorInstance = Guid.NewGuid().ToString();
        BridgeSupervisedHost? observedHost = null;
        await using var observation = new BridgeSupervisionServer(settings.StateDirectory, session,
            () => new(1, supervisorInstance, Environment.ProcessId, session, Volatile.Read(ref observedHost)));
        var client = new BridgeControlClient(settings.StateDirectory);
        var executable = Path.Combine(AppContext.BaseDirectory, "CodexMobileBridge.exe");
        var failures = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var status = await ReadAsync(client, ct).ConfigureAwait(false);
                var launched = status is null;
                if (status is null)
                {
                    WindowsBridgeLauncher.StartDesktop(settingsFile);
                    using var bootstrap = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    bootstrap.CancelAfter(TimeSpan.FromSeconds(30));
                    while (status is null)
                    {
                        status = await ReadAsync(client, bootstrap.Token).ConfigureAwait(false);
                        if (status is null) await Task.Delay(100, bootstrap.Token).ConfigureAwait(false);
                    }
                }
                using var child = Process.GetProcessById(status.HostPid);
                _ = child.Handle;
                if (child.Id == Environment.ProcessId || !string.Equals(child.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Another runtime owns the Bridge profile.");
                var confirmed = await ReadAsync(client, ct).ConfigureAwait(false);
                if (confirmed?.HostInstance != status.HostInstance) throw new IOException("Bridge incarnation changed.");
                if (launched)
                {
                    var reply = await client.SendAsync(new("start", Guid.NewGuid().ToString(), status.HostInstance), ct).ConfigureAwait(false);
                    if (reply.Status is null) throw new IOException("Bridge start outcome is unavailable.");
                }
                Volatile.Write(ref observedHost, new BridgeSupervisedHost(status.HostPid, status.HostInstance));
                var started = Stopwatch.StartNew();
                await child.WaitForExitAsync(ct).ConfigureAwait(false);
                if (child.ExitCode == 0) return 0;
                if (started.Elapsed >= TimeSpan.FromSeconds(30)) failures = 0;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (InvalidDataException) { return 3; }
            catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception) { }
            finally { Volatile.Write(ref observedHost, null); }
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 1 << Math.Min(failures++, 5))), ct).ConfigureAwait(false);
        }
        return 0;
    }

    private static async Task<BridgeControlStatus?> ReadAsync(BridgeControlClient client, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(500));
        try
        {
            var reply = await client.SendAsync(new("status", Guid.NewGuid().ToString()), timeout.Token).ConfigureAwait(false);
            return reply.Error is null ? reply.Status : null;
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is IOException or OperationCanceledException) { return null; }
    }
}
