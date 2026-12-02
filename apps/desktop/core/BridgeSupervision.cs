using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CodexMobile.Host;

// This observation is local to Desktop/CLI. The existing closed server control
// wire remains unchanged so older compatible readers keep their exact payload.
public sealed record BridgeSupervisedHost(int Pid, string Instance);
public sealed record BridgeSupervisionObservation(int Schema, string SupervisorInstance, int SupervisorPid, int SessionId, BridgeSupervisedHost? Host);
public sealed record BridgeSupervisionStatus(string State, int? SupervisorPid = null, int? HostPid = null,
    string? HostInstance = null, int? SessionId = null, string? SupervisorInstance = null);
public enum BridgeProcessVerification { Verified, Mismatch, Unavailable }

public interface IBridgeSupervisionPlatform
{
    int CurrentSessionId { get; }
    bool SupervisorExists(string mutexName);
    IBridgeSupervisionPeer OpenPeer(NamedPipeClientStream pipe);
}

public interface IBridgeSupervisionPeer : IDisposable
{
    BridgeProcessVerification Verify(int pid, string executable, int sessionId);
}

public static class BridgeSupervisionNames
{
    public static string Mutex(string stateDirectory) => @"Local\" + BridgeControlWire.PipeName(stateDirectory) + "-supervisor";
    public static string Pipe(string stateDirectory, int sessionId) => BridgeControlWire.PipeName(stateDirectory)
        + "-supervision-" + sessionId.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Read-only current-user/session observation; it never admits a host command.</summary>
public sealed class BridgeSupervisionServer : IAsyncDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task serving;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task Ready => ready.Task;

    public BridgeSupervisionServer(string stateDirectory, int sessionId, Func<BridgeSupervisionObservation> snapshot)
    {
        serving = ServeAsync(BridgeSupervisionNames.Pipe(stateDirectory, sessionId), snapshot);
    }

    private async Task ServeAsync(string name, Func<BridgeSupervisionObservation> snapshot)
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
                ready.TrySetResult();
                await pipe.WaitForConnectionAsync(lifetime.Token).ConfigureAwait(false);
                using var writing = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                writing.CancelAfter(TimeSpan.FromSeconds(1));
                try
                {
                    // The reader pins the OS pipe owner before requesting this
                    // one read-only snapshot. No lifecycle command is accepted.
                    var request = new byte[1];
                    await pipe.ReadExactlyAsync(request, writing.Token).ConfigureAwait(false);
                    if (request[0] == 1) await BridgeControlWire.WriteAsync(pipe, snapshot(), writing.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or OperationCanceledException) { }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { ready.TrySetCanceled(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Observation failure must not alter the existing recovery policy.
            // A running supervisor without a readable observation is unverified.
            ready.TrySetException(error);
            _ = ready.Task.Exception;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        try { await serving.ConfigureAwait(false); }
        finally { lifetime.Dispose(); }
    }
}

/// <summary>Only a fresh, exact supervisor/host/session match is reported as protected.</summary>
public sealed class BridgeSupervisionClient(HostSettings settings, string executable, IBridgeSupervisionPlatform? platform = null)
{
    private readonly bool supported = platform is not null || OperatingSystem.IsWindows();
    private readonly IBridgeSupervisionPlatform platformAdapter = platform ?? new WindowsSupervisionPlatform();
    private readonly string executable = Path.GetFullPath(executable);

    public async Task<BridgeSupervisionStatus> ReadAsync(CancellationToken ct)
    {
        if (!supported) return new("unsupported");
        BridgeSupervisionObservation? observed = null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var session = platformAdapter.CurrentSessionId;
            if (!platformAdapter.SupervisorExists(BridgeSupervisionNames.Mutex(settings.StateDirectory))) return new("notRunning");
            var first = await ObserveAsync(session, deadline.Token).ConfigureAwait(false);
            if (first.Verification != BridgeProcessVerification.Verified || first.Value is null) return new("unverified");
            observed = first.Value;
            if (observed.Host is null) return Result("waiting", observed);

            var host = await ReadHostAsync(session, deadline.Token).ConfigureAwait(false);
            if (host.Verification == BridgeProcessVerification.Unavailable) return Result("unverified", observed);
            if (host.Verification != BridgeProcessVerification.Verified || !Matches(observed.Host, host.Value)) return Result("stale", observed);

            // Recheck both channels after reading the host. A replaced controller,
            // detached host or changed incarnation cannot inherit protection.
            var second = await ObserveAsync(session, deadline.Token).ConfigureAwait(false);
            if (second.Verification != BridgeProcessVerification.Verified || second.Value is null) return Result("unverified", observed);
            if (second.Value != observed) return Result("stale", second.Value);
            host = await ReadHostAsync(session, deadline.Token).ConfigureAwait(false);
            if (host.Verification == BridgeProcessVerification.Unavailable) return Result("unverified", observed);
            return Result(host.Verification == BridgeProcessVerification.Verified && Matches(observed.Host, host.Value) ? "protected" : "stale", observed);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Result("unverified", observed); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException
            or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        { return Result("unverified", observed); }
    }

    private static bool Matches(BridgeSupervisedHost host, BridgeControlStatus? status) => status is not null
        && status.HostPid == host.Pid && status.HostInstance == host.Instance;

    private static BridgeSupervisionStatus Result(string state, BridgeSupervisionObservation? observation) => new(state,
        observation?.SupervisorPid, observation?.Host?.Pid, observation?.Host?.Instance, observation?.SessionId, observation?.SupervisorInstance);

    private async Task<(BridgeSupervisionObservation? Value, BridgeProcessVerification Verification)> ObserveAsync(int session, CancellationToken ct)
    {
        await using var pipe = new NamedPipeClientStream(".", BridgeSupervisionNames.Pipe(settings.StateDirectory, session), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(ct).ConfigureAwait(false);
        using var peer = platformAdapter.OpenPeer(pipe);
        await pipe.WriteAsync(new byte[] { 1 }, ct).ConfigureAwait(false);
        var value = await BridgeControlWire.ReadAsync<BridgeSupervisionObservation>(pipe, ct).ConfigureAwait(false);
        if (value.Schema != 1 || value.SessionId != session || value.SupervisorPid <= 0
            || !Guid.TryParseExact(value.SupervisorInstance, "D", out _)
            || value.Host is { } host && (host.Pid <= 0 || host.Pid == value.SupervisorPid || !Guid.TryParseExact(host.Instance, "D", out _)))
            return (null, BridgeProcessVerification.Unavailable);
        return (value, peer.Verify(value.SupervisorPid, executable, session));
    }

    private async Task<(BridgeControlStatus? Value, BridgeProcessVerification Verification)> ReadHostAsync(int session, CancellationToken ct)
    {
        await using var pipe = new NamedPipeClientStream(".", BridgeControlWire.PipeName(settings.StateDirectory), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(ct).ConfigureAwait(false);
        using var peer = platformAdapter.OpenPeer(pipe);
        var request = new BridgeControlRequest("status", Guid.NewGuid().ToString());
        await BridgeControlWire.WriteAsync(pipe, request, ct).ConfigureAwait(false);
        var reply = await BridgeControlWire.ReadAsync<BridgeControlReply>(pipe, ct).ConfigureAwait(false);
        if (reply.OperationId != request.OperationId || reply.Error is not null || reply.Status is not { Schema: 1 } status
            || status.ProfileId != settings.ProfileId || status.Preview != settings.Preview || status.HostPid <= 0
            || !Guid.TryParseExact(status.HostInstance, "D", out _)) return (null, BridgeProcessVerification.Unavailable);
        return (status, peer.Verify(status.HostPid, executable, session));
    }

    internal sealed class WindowsSupervisionPlatform : IBridgeSupervisionPlatform
    {
        public int CurrentSessionId
        {
            get { using var current = Process.GetCurrentProcess(); return current.SessionId; }
        }

        public bool SupervisorExists(string mutexName)
        {
            if (!OperatingSystem.IsWindows()) return false;
            if (!System.Threading.Mutex.TryOpenExisting(mutexName, out var mutex)) return false;
            using (mutex) return true;
        }

        public IBridgeSupervisionPeer OpenPeer(NamedPipeClientStream pipe)
        {
            if (!OperatingSystem.IsWindows() || !GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid))
                throw new IOException("Supervision pipe owner is unavailable.");
            var process = Process.GetProcessById(checked((int)pid));
            try
            {
                _ = process.Handle;
                return new WindowsPeer(process);
            }
            catch { process.Dispose(); throw; }
        }

        private sealed class WindowsPeer(Process process) : IBridgeSupervisionPeer
        {
            public BridgeProcessVerification Verify(int pid, string executable, int sessionId)
            {
                try
                {
                    return !process.HasExited && process.Id == pid && process.SessionId == sessionId
                        && string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase)
                        ? BridgeProcessVerification.Verified : BridgeProcessVerification.Mismatch;
                }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
                { return BridgeProcessVerification.Unavailable; }
            }
            public void Dispose() => process.Dispose();
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);
    }
}
