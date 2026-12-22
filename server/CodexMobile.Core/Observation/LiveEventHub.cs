using System.Threading.Channels;

namespace CodexMobile.Core.Observation;

public sealed record LiveEventSignal(string? ThreadId, bool Catalog, bool History, bool Activity);

/// <summary>Thread-safe in-process fan-out for server-side observation wakeups (SSE and long-poll).</summary>
public sealed class LiveEventHub
{
    private readonly object gate = new();
    private readonly List<Subscription> subscriptions = [];

    private sealed class Subscription(string? threadId, Channel<LiveEventSignal> channel)
    {
        public string? ThreadId { get; } = threadId;
        public Channel<LiveEventSignal> Channel { get; } = channel;
    }

    public void Publish(string? threadId = null, bool catalog = true, bool history = true, bool activity = true)
    {
        if (!catalog && !history && !activity) return;
        Subscription[] snapshot;
        lock (gate)
        {
            if (subscriptions.Count == 0) return;
            snapshot = [.. subscriptions];
        }
        var signal = new LiveEventSignal(threadId, catalog, history, activity);
        foreach (var sub in snapshot)
        {
            if (signal.Catalog || sub.ThreadId is null || signal.ThreadId is null ||
                string.Equals(sub.ThreadId, signal.ThreadId, StringComparison.Ordinal))
            {
                sub.Channel.Writer.TryWrite(signal);
            }
        }
    }

    public LiveEventSubscription Subscribe(string? threadId)
    {
        var channel = Channel.CreateBounded<LiveEventSignal>(new BoundedChannelOptions(16)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
        var sub = new Subscription(threadId, channel);
        lock (gate) subscriptions.Add(sub);
        return new LiveEventSubscription(this, sub, channel.Reader);
    }

    internal void Unsubscribe(object token)
    {
        if (token is not Subscription sub) return;
        lock (gate) subscriptions.Remove(sub);
        sub.Channel.Writer.TryComplete();
    }
}

public sealed class LiveEventSubscription : IDisposable
{
    private readonly LiveEventHub hub;
    private readonly object token;
    private int disposed;

    internal LiveEventSubscription(LiveEventHub hub, object token, ChannelReader<LiveEventSignal> reader)
    {
        this.hub = hub;
        this.token = token;
        Reader = reader;
    }

    public ChannelReader<LiveEventSignal> Reader { get; }

    public void DrainPending()
    {
        while (Reader.TryRead(out _)) { }
    }

    public async Task<bool> WaitAsync(TimeSpan timeout, TimeProvider clock, CancellationToken ct)
    {
        if (Reader.TryRead(out _))
        {
            DrainPending();
            return true;
        }
        if (timeout <= TimeSpan.Zero) return false;
        using var timerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var waitTask = Reader.WaitToReadAsync(timerCts.Token).AsTask();
        var delayTask = Task.Delay(timeout, clock, timerCts.Token);
        var completed = await Task.WhenAny(waitTask, delayTask).ConfigureAwait(false);
        await timerCts.CancelAsync().ConfigureAwait(false);
        if (completed == waitTask)
        {
            var hasItem = await waitTask.ConfigureAwait(false);
            if (hasItem) DrainPending();
            return hasItem;
        }
        ct.ThrowIfCancellationRequested();
        return false;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0)
            hub.Unsubscribe(token);
    }
}
