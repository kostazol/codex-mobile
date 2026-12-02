using System.Text.Json;

namespace CodexMobile.Core.Queues;

public enum QueueEvidence { Queued, Delivered, Absent, Unknown }

public interface IQueueClaimCheckpoints
{
    Task ReserveAsync(JsonElement value);
    Task ClaimedAsync(JsonElement? value = null);
    Task ReplacingAsync(JsonElement value);
}

/// <summary>Await each durable checkpoint before a native owner mutation. Keep its immutable JsonElement valid until completion.</summary>
public sealed class QueueClaimHooks : IQueueClaimCheckpoints
{
    private readonly Func<JsonElement, Task> reserve, replacing;
    private readonly Func<JsonElement?, Task> claimed;
    private readonly object gate = new();
    private readonly List<Task> pending = [];
    private bool closed;
    internal QueueClaimHooks(Func<JsonElement, Task> reserve, Func<JsonElement?, Task> claimed, Func<JsonElement, Task> replacing)
    { this.reserve = reserve; this.claimed = claimed; this.replacing = replacing; }
    // The journal owns the payload only after serialized admission. Waiting
    // checkpoints borrow an immutable element, avoiding one large clone per waiter.
    public Task ReserveAsync(JsonElement value) => Run(() => reserve(value));
    public Task ClaimedAsync(JsonElement? value = null) => Run(() => claimed(value));
    public Task ReplacingAsync(JsonElement value) => Run(() => replacing(value));
    private Task Run(Func<Task> work)
    {
        lock (gate)
        {
            if (closed) return Task.FromException(new InvalidOperationException("The queue claim checkpoint scope is closed."));
            var task = work(); pending.Add(task); return task;
        }
    }
    internal Task CloseAsync() { lock (gate) { closed = true; return Task.WhenAll(pending); } }
}
