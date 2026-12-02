using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Bounded owned native actions; stop closes admission synchronously and drains every owner.</summary>
internal sealed class NativeActionLifetime : IAsyncDisposable
{
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly HashSet<Task> active = [];
    private bool closed;
    private Task? disposal;
    internal void RequireOpen() { lock (gate) if (closed) throw ApiFault.SourceChanged(); }
    public Task<T> Run<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        var start = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            if (closed) throw ApiFault.SourceChanged();
            if (active.Count >= 16) throw new ApiFault(503, "source_busy", "The PC is already checking other session actions. Retry shortly.", true);
            active.Add(start.Task);
        }
        _ = Complete(); return start.Task;
        async Task Complete()
        {
            T value = default!; Exception? failure = null;
            try { using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token); value = await work(canceled.Token).ConfigureAwait(false); }
            catch (Exception error) { failure = error; }
            if (failure is null) start.TrySetResult(value); else start.TrySetException(failure);
            lock (gate) active.Remove(start.Task);
        }
    }
    public ValueTask DisposeAsync() { lock (gate) { closed = true; return new(disposal ??= Task.Run(Drain)); } }
    private async Task Drain()
    {
        await lifetime.CancelAsync().ConfigureAwait(false); Task[] tasks; lock (gate) tasks = active.ToArray();
        try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { }
    }
}
