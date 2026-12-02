using CodexMobile.Contracts;
using CodexMobile.Core.Attachments;

namespace CodexMobile.Core.Storage;

public interface IStorageIndexesReader : IAsyncDisposable
{
    Task<StorageIndexes> ReadAsync(CancellationToken cancellationToken = default);
}

public sealed class StorageStatus(IStorageIndexesReader reader, StorageCapacity capacity)
{
    public async Task<StorageSnapshot> ReadAsync(CancellationToken ct = default)
    {
        var indexes = await reader.ReadAsync(ct).ConfigureAwait(false);
        return new(indexes.ObservedAt, indexes.Journals, indexes.Uploads, indexes.QueueClaims, await capacity.SnapshotAsync(ct).ConfigureAwait(false));
    }
}

public sealed class BackgroundFailures
{
    private readonly object gate = new();
    private readonly Dictionary<string, long> counts = new(StringComparer.Ordinal) { ["seed"] = 0, ["identity"] = 0, ["queue"] = 0, ["cache"] = 0, ["storage"] = 0, ["push"] = 0 };
    public void Record(string phase) { lock (gate) { if (!counts.ContainsKey(phase)) throw new ArgumentException("Unknown background phase.", nameof(phase)); counts[phase] = Math.Min(StorageCapacity.MaximumSafeInteger, counts[phase] + 1); } }
    public Dictionary<string, long> Snapshot() { lock (gate) return new(counts, StringComparer.Ordinal); }
}
