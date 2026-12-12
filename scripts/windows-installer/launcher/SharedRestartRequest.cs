using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

internal sealed record DesktopOwner(int Id, DateTime StartedAtUtc, int SessionId, int ParentId);

// Only the launcher holding the original process handle may run this sequence.
// The confirmation authorizes one exact owner. Losing any evidence aborts the request.
internal static class SharedRestartRequest
{
    // The address expires with this Desktop incarnation. There are no target IDs, paths
    // or other commands on the wire. The acknowledgement only admits a confirmation prompt.
    internal static async Task<bool> WaitAsync(int desktopPid, DateTime startedAtUtc, Task exited, Func<int, bool> trusted)
    {
        var name = FormattableString.Invariant($"CodexMobile.SharedRestart.{desktopPid}.{startedAtUtc.Ticks}");
        await using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
        using var lifetime = new CancellationTokenSource();
        var connection = pipe.WaitForConnectionAsync(lifetime.Token);
        if (await Task.WhenAny(exited, connection) == exited) await lifetime.CancelAsync();
        try
        {
            await connection;
            lifetime.CancelAfter(TimeSpan.FromSeconds(2));
            if (exited.IsCompleted || !GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var client) ||
                client <= 0 || !trusted(client)) return false;
            var request = new byte[1];
            await pipe.ReadExactlyAsync(request, lifetime.Token);
            if (exited.IsCompleted || request[0] != 1) return false;
            await pipe.WriteAsync(new byte[] { 1 }, lifetime.Token);
            return true;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException) { return false; }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);

    internal static async Task<bool> RunAsync(Func<DesktopOwner> verifyOwner, Func<Task<bool>> confirm, Task exited,
        Func<Task> requireIdle, Action<DesktopOwner> requestExit, Func<Task> verifyExit)
    {
        var target = verifyOwner();
        if (exited.IsCompleted) return false;
        var consent = confirm();
        if (await Task.WhenAny(exited, consent) == exited || !await consent || exited.IsCompleted) return false;
        await requireIdle();
        if (exited.IsCompleted) return false;
        if (verifyOwner() != target)
            throw new InvalidOperationException("The shared Desktop owner changed during restart.");
        requestExit(target);
        await verifyExit();
        return true;
    }
}
