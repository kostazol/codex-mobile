using System.Security.Cryptography;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Push;

public sealed record PushDeviceReceipt(string EventHash, string DeviceHash, long ReceivedAt, long? PostedAt);

// Receipt writes run independently of the outbox. A receipt becomes observable
// only after durable publication of the matching device record.
internal sealed class PushReceiptBook(IPrivateDocuments documents, TimeProvider clock)
{
    internal const string FileName = "push-receipts-v1.json";
    private const int Capacity = 1024;
    private const long Retention = 2L * 86400000;
    private sealed record Entry(string EventHash, string DeviceHash, string Proof, string Scope, long ExpiresAt, long? ReceivedAt = null, long? PostedAt = null);
    private sealed record Book(int Schema, Dictionary<string, Entry> Entries);
    private readonly SemaphoreSlim gate = new(1, 1);
    private Dictionary<string, Entry>? entries;
    private Entry[] published = [];
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    internal static bool Digest(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static bool ValidEventId(string value) => Digest(value) || Guid.TryParseExact(value, "D", out _);

    internal async Task InitializeAsync(CancellationToken ct)
    {
        var bytes = await documents.ReadAsync(FileName, 768 * 1024, ct).ConfigureAwait(false);
        if (bytes is null) { entries = new(StringComparer.Ordinal); return; }
        var book = JsonSerializer.Deserialize<Book>(bytes, ApiJson.Wire);
        if (book is not { Schema: 1, Entries.Count: <= Capacity } || book.Entries.Any(row =>
            !Digest(row.Key) || row.Value is not { } entry || !Digest(entry.EventHash) || !Digest(entry.DeviceHash) ||
            !Digest(entry.Proof) || !Digest(entry.Scope) || entry.ExpiresAt <= 0 ||
            entry.ReceivedAt is <= 0 || entry.PostedAt is <= 0 ||
            entry.PostedAt.HasValue && (!entry.ReceivedAt.HasValue || entry.PostedAt < entry.ReceivedAt)))
            throw new InvalidDataException("Invalid delivery receipt history.");
        entries = book.Entries;
        Publish();
    }

    internal PushDeviceReceipt[] Snapshot()
    {
        var now = Now;
        return Volatile.Read(ref published).Where(row => row.ExpiresAt > now)
            .Take(PushDiagnostics.Capacity).Select(row => new PushDeviceReceipt(
                row.EventHash, row.DeviceHash, row.ReceivedAt!.Value, row.PostedAt)).ToArray();
    }

    internal Task TrackAsync(string device, string eventId, string sealedValue, string scope, CancellationToken ct) =>
        WriteAsync(async () =>
    {
        var current = RequireEntries();
        var now = Now;
        var key = Id(device, eventId);
        var proof = PushProtocol.Digest(sealedValue);
        if (current.TryGetValue(key, out var prior) && prior.ExpiresAt > now && prior.Proof == proof && prior.Scope == scope) return;

        var next = current.Where(row => row.Value.ExpiresAt > now && row.Key != key)
            .OrderByDescending(row => row.Value.ExpiresAt).Take(Capacity - 1)
            .ToDictionary(StringComparer.Ordinal);
        next[key] = new(PushProtocol.Digest(eventId), PushProtocol.Digest(device), proof, scope, now + Retention);
        await SaveAsync(next, ct).ConfigureAwait(false);
    }, ct);

    internal Task ConfirmAsync(string device, string eventId, string proof, string scope, string stage, Func<Task> verify, CancellationToken ct) =>
        WriteAsync(async () =>
    {
        await verify().ConfigureAwait(false);
        var current = RequireEntries();
        var key = Id(device, eventId);
        var now = Now;
        if (!current.TryGetValue(key, out var prior) || prior.ExpiresAt <= now || prior.Scope != scope ||
            !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(prior.Proof), Convert.FromHexString(proof)))
            throw new ApiFault(404, "push_delivery_unknown", "The notification delivery is unavailable.");
        var received = prior.ReceivedAt ?? now;
        var next = prior with { ReceivedAt = received, PostedAt = stage == "posted" ? prior.PostedAt ?? Math.Max(now, received) : prior.PostedAt };
        if (prior == next) return;
        await SaveAsync(new(current, StringComparer.Ordinal) { [key] = next }, ct).ConfigureAwait(false);
    }, ct);

    private static string Id(string device, string eventId) => PushProtocol.Digest(device + ":" + eventId);
    private Dictionary<string, Entry> RequireEntries() => entries ??
        throw new ApiFault(503, "push_receipt_storage_unavailable", "Notification receipt storage is unavailable.", true);

    private async Task WriteAsync(Func<Task> write, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try { await write().ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    private async Task SaveAsync(Dictionary<string, Entry> next, CancellationToken ct)
    {
        try { await documents.WriteAsync(FileName, JsonSerializer.SerializeToUtf8Bytes(new Book(1, next), ApiJson.Wire), ct).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new ApiFault(503, "push_receipt_storage_unavailable", "Notification receipt storage is unavailable.", true, error); }
        entries = next;
        Publish();
    }

    private void Publish() => Volatile.Write(ref published, entries!.Values.Where(row => row.ReceivedAt.HasValue)
        .OrderByDescending(row => row.PostedAt ?? row.ReceivedAt!.Value).ToArray());
}
