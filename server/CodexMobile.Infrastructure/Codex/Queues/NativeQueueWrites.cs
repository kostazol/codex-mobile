namespace CodexMobile.Infrastructure.Codex.Queues;

/// <summary>One local native mutation per chat; other chats and readonly views remain independent.</summary>
internal sealed class NativeQueueWrites
{
    private sealed class Lane { internal readonly SemaphoreSlim Mutex = new(1, 1); internal int References; }
    private readonly object gate = new();
    private readonly Dictionary<string, Lane> lanes = new(StringComparer.Ordinal);
    internal int Waiting(string id) { lock (gate) return lanes.TryGetValue(id, out var lane) ? Math.Max(0, lane.References - 1) : 0; }
    internal int Count { get { lock (gate) return lanes.Values.Sum(lane => lane.References); } }
    internal async Task<T> RunAsync<T>(string id, Func<CancellationToken, Task<T>> work, CancellationToken ct)
    {
        Lane lane;
        lock (gate)
        {
            if (!lanes.TryGetValue(id, out lane!)) { lane = new(); lanes.Add(id, lane); }
            lane.References++;
        }
        var entered = false;
        try
        {
            await lane.Mutex.WaitAsync(ct).ConfigureAwait(false); entered = true; ct.ThrowIfCancellationRequested();
            return await work(ct).ConfigureAwait(false);
        }
        finally
        {
            if (entered) lane.Mutex.Release();
            lock (gate) if (--lane.References == 0) { lanes.Remove(id); lane.Mutex.Dispose(); }
        }
    }
}
