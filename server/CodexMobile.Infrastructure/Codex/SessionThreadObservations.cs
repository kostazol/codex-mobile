using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Read-only native server observations; no Desktop owner or session resume.</summary>
public sealed class SessionThreadObservations : IThreadObservations
{
    public (long Bytes, int ProjectionPeakBytes) Traffic => (0, 0);
    private readonly NativeRpc rpc;
    private readonly object gate = new();
    private readonly Dictionary<string, ThreadSummary> threads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, object> interests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ContextMeasurement?> usage = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task> reads = new(StringComparer.Ordinal);
    private readonly HashSet<Task> workers = [];
    private readonly CancellationTokenSource lifetime = new();
    private long version;
    private bool closed;
    private Task? disposal;
    public SessionThreadObservations(NativeRpc rpc) { this.rpc = rpc; rpc.Notification += Receive; }
    public Task ConnectAsync(CancellationToken cancellationToken) { cancellationToken.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    public void Reset(long sourceVersion)
    { lock (gate) { if (sourceVersion < version || closed) return; version = sourceVersion; threads.Clear(); interests.Clear(); usage.Clear(); reads.Clear(); } }
    public void Unwatch(string id, long sourceVersion)
    { lock (gate) { Check(sourceVersion); threads.Remove(id); interests.Remove(id); usage.Remove(id); reads.Remove(id); } }
    public void Track(ThreadSummary thread, long sourceVersion)
    {
        var state = rpc.CaptureState();
        lock (gate)
        {
            Check(sourceVersion);
            if (!threads.ContainsKey(thread.Id) && threads.Count >= 32) return;
            if (!interests.TryGetValue(thread.Id, out var interest)) interests[thread.Id] = interest = new object();
            threads[thread.Id] = thread with { Additional = thread.Additional?.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal) };
            if (!state.Available || reads.ContainsKey(thread.Id) || workers.Count >= 32) return;
            var task = Task.Run(() => ReadAsync(thread.Id, sourceVersion, state.Generation, interest)); reads[thread.Id] = task; workers.Add(task);
            _ = task.ContinueWith(completed =>
            {
                _ = completed.Exception;
                lock (gate) { workers.Remove(completed); if (reads.TryGetValue(thread.Id, out var current) && ReferenceEquals(current, completed)) reads.Remove(thread.Id); }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
    private async Task ReadAsync(string id, long sourceVersion, long nativeGeneration, object interest)
    {
        try
        {
            var result = await rpc.ReadAsync("thread/read", new { threadId = id, includeTurns = false }, lifetime.Token, nativeGeneration).ConfigureAwait(false);
            var state = rpc.CaptureState(); var thread = UsageProjection.Field(result, "thread");
            lock (gate)
            {
                if (closed || version != sourceVersion || !state.Available || state.Generation != nativeGeneration || !interests.TryGetValue(id, out var currentInterest) || !ReferenceEquals(interest, currentInterest) || !threads.TryGetValue(id, out var old) || UsageProjection.Text(UsageProjection.Field(thread, "id")) != id) return;
                var timestamp = UsageProjection.Field(thread, "updatedAt");
                threads[id] = new(old.Id, old.Title, timestamp.ValueKind == JsonValueKind.Number && timestamp.TryGetDouble(out var seconds) && seconds != 0 && double.IsFinite(seconds * 1000) ? seconds * 1000 : old.UpdatedAt, Phase(thread), old.Queued, old.Project);
            }
        }
        catch { /* Status acquisition cannot hide a readable catalog page. */ }
    }
    public static string Phase(JsonElement thread)
    {
        var status = UsageProjection.Field(thread, "status"); var kind = UsageProjection.Text(UsageProjection.Field(status, "type"));
        if (kind == "idle") return "idle";
        if (kind != "active") return "unknown";
        var flags = UsageProjection.Field(status, "activeFlags");
        return flags.ValueKind == JsonValueKind.Array && flags.EnumerateArray().Any(flag => UsageProjection.Text(flag) is { } name && (name.Contains("waiting", StringComparison.OrdinalIgnoreCase) || name.Contains("approval", StringComparison.OrdinalIgnoreCase))) ? "waiting" : "running";
    }
    public void Update(JsonElement thread, long sourceVersion)
    {
        var id = NativeReadJson.Text(NativeReadJson.Field(thread, "id")); if (id is null) return;
        lock (gate)
        {
            Check(sourceVersion); var old = threads.GetValueOrDefault(id); if (old is null && threads.Count >= 32) return;
            var name = NativeReadJson.Field(thread, "name"); var title = old?.Title ?? (UsageProjection.Truthy(name) ? NativeReadJson.String(name) : "Chat"); var updated = NativeReadJson.Field(thread, "updatedAt");
            threads[id] = new(id, title[..Math.Min(title.Length, 160)], updated.ValueKind == JsonValueKind.Number && updated.TryGetDouble(out var seconds) && seconds != 0 && double.IsFinite(seconds * 1000) ? seconds * 1000 : old?.UpdatedAt ?? 0, Phase(thread), old?.Queued ?? false, old?.Project);
        }
    }
    private void Receive(RpcNotification notice)
    {
        if (notice.Method != "thread/tokenUsage/updated" || notice.Parameters is not { } parameters || UsageProjection.Text(UsageProjection.Field(parameters, "threadId")) is not { Length: > 0 and <= 128 } id) return;
        var measurement = UsageProjection.Measurement(UsageProjection.Field(parameters, "tokenUsage"));
        lock (gate) if (!closed && (usage.ContainsKey(id) || usage.Count < 32)) usage[id] = measurement;
    }
    private void Check(long sourceVersion) { if (closed || version != sourceVersion) throw ApiFault.SourceChanged(); }
    public ThreadSummary[] Observed() { lock (gate) return threads.Values.Select(thread => thread with { Additional = thread.Additional?.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal) }).ToArray(); }
    public Task<ContextMeasurement?> ContextAsync(ThreadSummary thread, long sourceVersion, CancellationToken cancellationToken)
    { cancellationToken.ThrowIfCancellationRequested(); lock (gate) { Check(sourceVersion); return Task.FromResult(usage.GetValueOrDefault(thread.Id)); } }
    public ValueTask DisposeAsync()
    { lock (gate) { closed = true; return new(disposal ??= Task.Run(DisposeCoreAsync)); } }
    private async Task DisposeCoreAsync()
    {
        rpc.Notification -= Receive; await lifetime.CancelAsync().ConfigureAwait(false); Task[] active;
        lock (gate) { threads.Clear(); interests.Clear(); usage.Clear(); reads.Clear(); active = workers.ToArray(); }
        await Task.WhenAll(active).ConfigureAwait(false);
    }
}
