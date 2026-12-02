using System.Threading.Channels;
using CodexMobile.Core.Push;

namespace CodexMobile.AcceptanceHost;

/// <summary>Explicit test-only producer; fixed synthetic events traverse the real PC bridge and retained Worker.</summary>
internal sealed class LivePushDiagnostic(PushBridge bridge) : BackgroundService
{
    private readonly object gate = new();
    private readonly Channel<string> requests = Channel.CreateBounded<string>(new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private string? device;
    private bool closed;
    public bool Admit(string id)
    {
        lock (gate)
        {
            if (closed || device is not null && device != id) return false;
            device = id; return true;
        }
    }
    public void Schedule(string id)
    {
        lock (gate) if (!closed && device == id && !requests.Writer.TryWrite(id))
            throw new InvalidOperationException("Synthetic live push producer is full.");
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var id in requests.Reader.ReadAllAsync(stoppingToken))
                foreach (var kind in new[] { "completed", "input" })
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                    await bridge.EnqueueAsync(new(kind, "chat-02", Guid.NewGuid().ToString(), "Synthetic push session"), id, ct: stoppingToken);
                    await bridge.TickAsync();
                }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch { throw new InvalidOperationException("Synthetic live push delivery failed."); }
    }
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        string? selected;
        lock (gate) { closed = true; selected = device; requests.Writer.TryComplete(); }
        await base.StopAsync(cancellationToken);
        // The test-only host accepts one paired device, bounding remote cleanup.
        // This hosted service stops before the production PushBridge is disposed.
        if (selected is not null) await bridge.DisableAsync(selected, ct: cancellationToken);
    }
}
