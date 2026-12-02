using System.Text.Json;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>One bounded, short-lived result for a daemon's refresh broadcast.</summary>
public sealed class NativeRefreshCache : IAsyncDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource lifetime = new();
    private readonly TimeProvider clock;
    private readonly ITimer sweep;
    private bool closed;
    private sealed record Entry(long Started, Task<AccountSnapshot> Task);

    public NativeRefreshCache(TimeProvider clock)
    {
        this.clock = clock;
        sweep = clock.CreateTimer(_ => { lock (gate) Expire(); }, null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
    }

    public Task<AccountSnapshot> GetAsync(ILocalAccountSource source, JsonElement id, string? previousAccountId, CancellationToken cancellationToken)
    {
        var key = JsonSerializer.Serialize(new[] { source.CacheKey, id.GetRawText(), previousAccountId });
        Task<AccountSnapshot> task;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            Expire();
            if (!entries.TryGetValue(key, out var found))
            {
                if (entries.Count >= 128) throw LocalAccountSource.AuthUnavailable();
                task = Task.Run(async () =>
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(45));
                    return await source.CredentialsAsync(true, timeout.Token).ConfigureAwait(false);
                });
                entries.Add(key, new(clock.GetTimestamp(), task));
                // A disconnected receiver can stop waiting while the shared
                // native refresh completes. Observe failure even without waiters.
                _ = task.ContinueWith(failed => _ = failed.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            else task = found.Task;
        }
        return task.WaitAsync(cancellationToken);
    }
    private void Expire()
    {
        foreach (var pair in entries.ToArray())
            if (pair.Value.Task.IsCompleted && clock.GetElapsedTime(pair.Value.Started) >= TimeSpan.FromSeconds(10)) entries.Remove(pair.Key);
    }
    public async ValueTask DisposeAsync()
    {
        Task[] owned;
        lock (gate) { if (closed) return; closed = true; owned = entries.Values.Select(value => value.Task).ToArray(); entries.Clear(); }
        await sweep.DisposeAsync().ConfigureAwait(false);
        await lifetime.CancelAsync().ConfigureAwait(false);
        try { await Task.WhenAll(owned).ConfigureAwait(false); } catch { /* no token-bearing failure leaves this PC-only cache */ }
    }
}

// The application owns these dependencies. Several local proxy connections may
// share them; a remote shared-server connection receives no local authority.
public sealed class LocalAccountAuthority(ILocalAccountSource source, NativeRefreshCache refreshes)
{
    public ILocalAccountSource Source { get; } = source;
    public NativeRefreshCache Refreshes { get; } = refreshes;
}
