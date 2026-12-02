using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

internal sealed record NativeReadResult<T>(T Value, Action? Verify = null, bool Cacheable = true);

/// <summary>Bounded owned read work; canceling a caller never cancels a shared read.</summary>
internal sealed class NativeReadCache<T>(NativeSourceContext context, TimeProvider clock, int maximumWorkers, TimeSpan ttl,
    Func<T, T, T>? preserveReadMetadata = null) : IAsyncDisposable
{
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, (NativeReadResult<T> Result, long At)> cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<NativeReadResult<T>>> pending = new(StringComparer.Ordinal);
    private readonly HashSet<Task> workers = [];
    private long version = -1, invalidation;
    private bool closed;
    private Task? disposal;
    private static T Clone(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value, ApiJson.Wire), ApiJson.Wire)!;
    public async Task<T> ReadAsync(string id, string epoch, Func<NativeReadScope, CancellationToken, Task<NativeReadResult<T>>> read, CancellationToken ct)
    {
        var scope = context.Capture(epoch); Task<NativeReadResult<T>> task;
        lock (gate)
        {
            if (closed) throw ApiFault.SourceChanged(); context.Check(scope);
            if (scope.Version != version) { version = scope.Version; invalidation++; cache.Clear(); pending.Clear(); }
            if (cache.TryGetValue(id, out var old) && clock.GetElapsedTime(old.At) < ttl)
            {
                try { old.Result.Verify?.Invoke(); task = Task.FromResult(old.Result); }
                catch (ApiFault error) when (error.Code == "source_changed") { cache.Remove(id); task = Start(); }
            }
            else task = Start();
            Task<NativeReadResult<T>> Start()
            {
                if (pending.TryGetValue(id, out var existing)) return existing;
                if (workers.Count >= maximumWorkers) throw new ApiFault(503, "source_busy", "Too many source reads are pending. Retry.", true);
                var selected = invalidation;
                Task<NativeReadResult<T>>? work = null; work = Task.Run(async () =>
                {
                    context.Check(scope); var result = await read(scope, lifetime.Token).ConfigureAwait(false); context.Check(scope); result.Verify?.Invoke();
                    lock (gate) if (!closed && version == scope.Version && invalidation == selected && pending.TryGetValue(id, out var current) && ReferenceEquals(current, work) && ttl > TimeSpan.Zero && result.Cacheable)
                    { cache.Remove(id); cache[id] = (result, clock.GetTimestamp()); while (cache.Count > 32) cache.Remove(cache.Keys.First()); }
                    return result;
                });
                pending[id] = work; workers.Add(work);
                _ = work.ContinueWith(done => { _ = done.Exception; lock (gate) { workers.Remove(done); if (pending.TryGetValue(id, out var current) && ReferenceEquals(current, done)) pending.Remove(id); } }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return work;
            }
        }
        var value = await task.WaitAsync(ct).ConfigureAwait(false);
        await context.RequireAsync(scope, ct).ConfigureAwait(false);
        value.Verify?.Invoke();
        var copy = Clone(value.Value);
        return preserveReadMetadata is null ? copy : preserveReadMetadata(value.Value, copy);
    }
    public void Invalidate() { lock (gate) { invalidation++; cache.Clear(); pending.Clear(); } }
    public void Invalidate(string id) { lock (gate) { cache.Remove(id); pending.Remove(id); } }
    public ValueTask DisposeAsync() { lock (gate) { closed = true; return new(disposal ??= Task.Run(Drain)); } }
    private async Task Drain()
    {
        await lifetime.CancelAsync().ConfigureAwait(false); Task[] active; lock (gate) { cache.Clear(); pending.Clear(); active = workers.ToArray(); }
        try { await Task.WhenAll(active).ConfigureAwait(false); } catch { }
    }
}
