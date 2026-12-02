namespace CodexMobile.Core.Commands;

/// <summary>Close command authority before draining background readers or private state.</summary>
public sealed class CommandRuntime
{
    private int closed;
    public bool IsOpen => Volatile.Read(ref closed) == 0;
    public void Close() => Interlocked.Exchange(ref closed, 1);
    public void RequireOpen() { if (!IsOpen) throw new ApiFault(503, "server_closing", "The PC backend is stopping. Try again after it starts.", true); }
}
