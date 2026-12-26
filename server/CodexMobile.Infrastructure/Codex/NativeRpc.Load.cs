using System.Text.Json;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

public sealed record NativeLoadEvent(long At, string Reason, int Ordinary, int Background, int Reserved);
public sealed record NativeLoadSnapshot(int OrdinaryLimit, int BackgroundLimit, int IdentityReserve,
    int Ordinary, int Background, int Reserved, int PeakOrdinary, int PeakBackground,
    IReadOnlyDictionary<string, long> Counters, NativeLoadEvent[] Events);

public sealed partial class NativeRpc
{
    internal const int OrdinaryLimit = 16;
    internal const int BackgroundLimit = 4;
    private const int IdentityReserve = 1;
    private readonly SemaphoreSlim backgroundReads = new(BackgroundLimit, BackgroundLimit);
    private readonly object loadGate = new();
    private readonly Dictionary<string, long> counters = new(StringComparer.Ordinal);
    private readonly Queue<NativeLoadEvent> loadEvents = new();
    private int background, peakOrdinary, peakBackground;

    // A retiring connection may still be draining while its replacement starts.
    private static int OrdinaryInUse(Connection? connection) =>
        connection is null ? 0 : OrdinaryLimit - connection.Slots.CurrentCount;
    private static int ReservedInUse(Connection? connection) =>
        connection is null ? 0 : IdentityReserve - connection.Identity.CurrentCount;

    internal NativeLoadSnapshot Load
    {
        get
        {
            var connection = Volatile.Read(ref current);
            lock (loadGate) return new(OrdinaryLimit, BackgroundLimit, IdentityReserve,
                OrdinaryInUse(connection), background, ReservedInUse(connection),
                peakOrdinary, peakBackground, new Dictionary<string, long>(counters), loadEvents.ToArray());
        }
    }

    // Only fixed reason codes and occupancy. Never include a request, identity, chat ID or exception text.
    private void Count(string reason, bool record = false)
    {
        lock (loadGate)
        {
            counters[reason] = counters.GetValueOrDefault(reason) + 1;
            if (!record) return;
            if (loadEvents.Count == 32) loadEvents.Dequeue();
            var connection = Volatile.Read(ref current);
            loadEvents.Enqueue(new(clock.GetUtcNow().ToUnixTimeMilliseconds(), reason,
                OrdinaryInUse(connection), background, ReservedInUse(connection)));
        }
    }

    internal void RecordSourceReset(string reason) => Count("source." + reason, true);
    internal void RecordCatalogReset(string reason) => Count("catalog." + reason, true);
    internal void RecordIdentityRetry() => Count("identity.retry", true);

    // One permit covers just one native read, never an enclosing operation that may need other reads.
    internal async Task<JsonElement> ReadBackgroundAsync(string method, object? parameters,
        CancellationToken cancellationToken, long? expectedGeneration = null, Func<bool>? stillInterested = null)
    {
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        if (!backgroundReads.Wait(0, waiting.Token))
        {
            Count("background.wait");
            await backgroundReads.WaitAsync(waiting.Token).ConfigureAwait(false);
        }
        lock (loadGate) peakBackground = Math.Max(peakBackground, ++background);
        try
        {
            waiting.Token.ThrowIfCancellationRequested();
            if (stillInterested is not null && !stillInterested()) throw ApiFault.SourceChanged();
            return await ReadAsync(method, parameters, cancellationToken, expectedGeneration).ConfigureAwait(false);
        }
        finally
        {
            lock (loadGate) background--;
            backgroundReads.Release();
        }
    }
}
