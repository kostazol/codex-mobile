using System.Security.Cryptography;
using System.Text;
using CodexMobile.Contracts;

namespace CodexMobile.Core.Hosting;

public interface IDesktopApplicationHost
{
    bool Configured { get; }
    Task<DesktopApplicationStatus> ReadAsync(CancellationToken ct);
    Task<DesktopApplicationResult> StartAsync(DesktopApplicationStart request, string privateOperation, Action admit, CancellationToken ct);
}

/// <summary>PC-scoped activation, independent of a live Codex source. Owns admitted work, not the GUI process.</summary>
public sealed class DesktopApplication(IDesktopApplicationHost host) : IAsyncDisposable
{
    private sealed record Entry(DesktopApplicationStart Request, Task<DesktopApplicationResult> Work);
    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = [];
    private readonly HashSet<Task> owned = [];
    private Task<DesktopApplicationStatus>? reading;
    private Task? disposal;
    private bool closed;
    public bool Configured => host.Configured;
    public Task<DesktopApplicationStatus> ReadAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); Task<DesktopApplicationStatus> work;
        lock (gate)
        {
            Open();
            if (reading is not { IsCompleted: false }) { reading = Task.Run(() => host.ReadAsync(CancellationToken.None)); Own(reading); }
            work = reading;
        }
        return work.WaitAsync(ct);
    }
    public Task<DesktopApplicationResult> StartAsync(DesktopApplicationStart request, string scope, Action admit, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); admit();
        if (!Guid.TryParseExact(request.OperationId, "D", out _) || !Guid.TryParseExact(request.ExpectedHost, "D", out _)) throw ApiFault.InvalidRequest();
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(scope))) + ":" + request.OperationId;
        Task<DesktopApplicationResult> work;
        lock (gate)
        {
            Open();
            if (entries.TryGetValue(key, out var prior))
            { if (prior.Request != request) throw new ApiFault(409, "operation_conflict", "This desktop action already has different input."); work = prior.Work; }
            else
            {
                if (!Configured) throw new ApiFault(501, "desktop_not_supported", "Start Codex from the PC Bridge.");
                if (entries.Count >= 256)
                {
                    var completed = entries.FirstOrDefault(entry => entry.Value.Work.IsCompleted);
                    if (completed.Key is null) throw new ApiFault(429, "desktop_busy", "Wait for the current desktop action.", true);
                    entries.Remove(completed.Key);
                }
                var digest = SHA256.HashData(Encoding.UTF8.GetBytes(key)); var privateOperation = new Guid(digest.AsSpan(0, 16)).ToString();
                work = Task.Run(() => host.StartAsync(request, privateOperation, () => { lock (gate) { Open(); admit(); } }, CancellationToken.None));
                entries.Add(key, new(request, work)); Own(work);
                _ = work.ContinueWith(failed => { if (failed.IsFaulted) lock (gate) { if (entries.GetValueOrDefault(key)?.Work == failed) entries.Remove(key); } }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        return work.WaitAsync(ct);
    }
    private void Open() { if (closed) throw new ApiFault(503, "server_closing", "The PC backend is stopping. Try again after it starts.", true); }
    private void Own(Task task)
    {
        owned.Add(task);
        _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) owned.Remove(done); }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
    public ValueTask DisposeAsync()
    { lock (gate) { closed = true; return new(disposal ??= DrainAsync()); } }
    private async Task DrainAsync()
    { Task[] active; lock (gate) active = owned.ToArray(); try { await Task.WhenAll(active).ConfigureAwait(false); } catch { /* Results retain their individual failure; all admitted work is joined. */ } }
}
