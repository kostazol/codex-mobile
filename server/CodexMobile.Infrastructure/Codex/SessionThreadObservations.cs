using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Catalog;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Read-only native server observations; no Desktop owner or session resume.</summary>
public sealed class SessionThreadObservations : IThreadObservations
{
    private const int ObservationLimit = 32;
    public (long Bytes, int ProjectionPeakBytes) Traffic => (0, 0);
    private readonly NativeRpc rpc;
    private readonly object gate = new();
    private readonly Dictionary<string, ThreadSummary> threads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, object> interests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ContextMeasurement?> usage = new(StringComparer.Ordinal);
    // Include workers waiting for shared RPC capacity and retired interests
    // whose replies have yet to arrive in the same bound.
    private readonly HashSet<Task> workers = [];
    private readonly CancellationTokenSource lifetime = new();
    private long version;
    private bool closed;
    private Task? disposal;
    public SessionThreadObservations(NativeRpc rpc) { this.rpc = rpc; rpc.Notification += Receive; }
    public Task ConnectAsync(CancellationToken cancellationToken) { cancellationToken.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    public void Reset(long sourceVersion)
    { lock (gate) { if (sourceVersion < version || closed) return; version = sourceVersion; threads.Clear(); interests.Clear(); usage.Clear(); } }
    public void Unwatch(string id, long sourceVersion)
    { lock (gate) { Check(sourceVersion); threads.Remove(id); interests.Remove(id); usage.Remove(id); } }
    internal sealed class CatalogRead(Dictionary<string, ThreadSummary> previous)
    {
        internal HashSet<string> Missing { get; } = new(StringComparer.Ordinal);
        internal bool CanPublish(string id, ThreadSummary? current) =>
            !Missing.Contains(id) && ReferenceEquals(previous.GetValueOrDefault(id), current);
    }

    internal CatalogRead BeginCatalogRead()
    {
        // Values are replaced on every activity update. Capture references
        // for at most 32 rows so an older page cannot supersede a newer read.
        lock (gate) return new(new(threads, StringComparer.Ordinal));
    }
    internal void ObserveCatalog(ThreadSummary[] recent, long sourceVersion, CatalogRead read)
    {
        lock (gate)
        {
            Check(sourceVersion);
            foreach (var row in recent)
            {
                if (!read.CanPublish(row.Id, threads.GetValueOrDefault(row.Id))) continue;
                if (!threads.ContainsKey(row.Id) && threads.Count >= ObservationLimit) continue;
                // A pending refresh must not overwrite this newer observation.
                interests.Remove(row.Id);
                threads[row.Id] = CatalogCodec.Copy(row);
            }
        }
    }
    public void Track(ThreadSummary thread, long sourceVersion)
    {
        var state = rpc.CaptureState();
        lock (gate)
        {
            Check(sourceVersion);
            if (!threads.ContainsKey(thread.Id) && threads.Count >= ObservationLimit) return;
            threads[thread.Id] = CatalogCodec.Copy(thread);
            if (!state.Available || interests.ContainsKey(thread.Id) || workers.Count >= ObservationLimit) return;
            var interest = new object();
            interests[thread.Id] = interest;
            var task = Task.Run(() => ReadAsync(thread.Id, sourceVersion, state.Generation, interest));
            workers.Add(task);
            _ = task.ContinueWith(completed =>
            {
                _ = completed.Exception;
                lock (gate)
                {
                    workers.Remove(completed);
                    if (ReferenceEquals(interests.GetValueOrDefault(thread.Id), interest)) interests.Remove(thread.Id);
                }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
    private async Task ReadAsync(string id, long sourceVersion, long nativeGeneration, object interest)
    {
        bool Current()
        {
            lock (gate) return !closed && version == sourceVersion && ReferenceEquals(interests.GetValueOrDefault(id), interest);
        }
        try
        {
            var result = await rpc.ReadBackgroundAsync("thread/read", new { threadId = id, includeTurns = false },
                lifetime.Token, nativeGeneration, Current).ConfigureAwait(false);
            var state = rpc.CaptureState(); var thread = UsageProjection.Field(result, "thread");
            lock (gate)
            {
                if (!Current() || !state.Available || state.Generation != nativeGeneration || !threads.TryGetValue(id, out var old) || UsageProjection.Text(UsageProjection.Field(thread, "id")) != id) return;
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
            Check(sourceVersion); var old = threads.GetValueOrDefault(id); if (old is null && threads.Count >= ObservationLimit) return;
            interests.Remove(id);
            var name = NativeReadJson.Field(thread, "name"); var title = old?.Title ?? (UsageProjection.Truthy(name) ? NativeReadJson.String(name) : "Chat"); var updated = NativeReadJson.Field(thread, "updatedAt");
            threads[id] = new(id, title[..Math.Min(title.Length, 160)], updated.ValueKind == JsonValueKind.Number && updated.TryGetDouble(out var seconds) && seconds != 0 && double.IsFinite(seconds * 1000) ? seconds * 1000 : old?.UpdatedAt ?? 0, Phase(thread), old?.Queued ?? false, old?.Project);
        }
    }
    private void Receive(RpcNotification notice)
    {
        if (notice.Method != "thread/tokenUsage/updated" || notice.Parameters is not { } parameters || UsageProjection.Text(UsageProjection.Field(parameters, "threadId")) is not { Length: > 0 and <= 128 } id) return;
        var measurement = UsageProjection.Measurement(UsageProjection.Field(parameters, "tokenUsage"));
        lock (gate) if (!closed && (usage.ContainsKey(id) || usage.Count < ObservationLimit)) usage[id] = measurement;
    }
    private void Check(long sourceVersion) { if (closed || version != sourceVersion) throw ApiFault.SourceChanged(); }
    public ThreadSummary[] Observed() { lock (gate) return threads.Values.Select(CatalogCodec.Copy).ToArray(); }
    public Task<ContextMeasurement?> ContextAsync(ThreadSummary thread, long sourceVersion, CancellationToken cancellationToken)
    { cancellationToken.ThrowIfCancellationRequested(); lock (gate) { Check(sourceVersion); return Task.FromResult(usage.GetValueOrDefault(thread.Id)); } }
    public ValueTask DisposeAsync()
    { lock (gate) { closed = true; return new(disposal ??= Task.Run(DisposeCoreAsync)); } }
    private async Task DisposeCoreAsync()
    {
        rpc.Notification -= Receive; await lifetime.CancelAsync().ConfigureAwait(false); Task[] active;
        lock (gate) { threads.Clear(); interests.Clear(); usage.Clear(); active = workers.ToArray(); }
        await Task.WhenAll(active).ConfigureAwait(false);
    }
}
