namespace CodexMobile.Core.Queues;

/// <summary>Admitted queue/storage work outlives a disconnected waiter and is joined before its owner closes.</summary>
internal sealed class QueueWork
{
    private readonly object gate = new();
    private readonly HashSet<Task> pending = [];
    private bool closed;
    private Task? closing;
    internal void RequireOpen() { lock (gate) if (closed) throw Refused(); }
    private static ApiFault Refused() => new(503, "queue_storage_unavailable", "The queue is stopping. Retry after reconnecting.", true);
    internal Task<T> Run<T>(Func<Task<T>> work, CancellationToken ct, Action? ownInput = null)
    {
        Task<T> task;
        lock (gate)
        {
            ct.ThrowIfCancellationRequested(); if (closed) throw Refused();
            if (pending.Count >= 256) throw new ApiFault(503, "queue_storage_busy", "Too many queue operations are pending. Retry.", true);
            // HTTP may dispose its body as soon as WaitAsync is canceled. Own
            // raw input only after bounded admission, before returning that waiter.
            ownInput?.Invoke();
            task = Task.Run(work); pending.Add(task);
            _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) pending.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        return task.WaitAsync(ct);
    }
    internal ValueTask CloseAsync()
    {
        lock (gate)
        {
            closed = true; return new(closing ??= Task.Run(async () => { Task[] tasks; lock (gate) tasks = pending.ToArray(); try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { } }));
        }
    }
}
