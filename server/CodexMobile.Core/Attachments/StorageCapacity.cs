using System.Numerics;
using CodexMobile.Contracts;
using System.Globalization;

namespace CodexMobile.Core.Attachments;

/// <summary>Concurrent growth admission, not an accumulated upload or history quota.</summary>
public sealed class StorageCapacity(IStorageSpaceProbe probe, long reserveBytes = 64 * 1024 * 1024)
{
    public const long MaximumSafeInteger = 9007199254740991;
    public static long ParseReserve(string? value)
    {
        if (string.IsNullOrEmpty(value)) return 64 * 1024 * 1024;
        if (value.Length is > 16 or 0 || value[0] is < '1' or > '9' || value.Any(character => character is < '0' or > '9')) throw new ArgumentException("CODEX_MOBILE_UPLOAD_RESERVE_BYTES must be an integer of at least one MiB.");
        if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) || bytes < 1024 * 1024 || bytes > MaximumSafeInteger) throw new ArgumentException("CODEX_MOBILE_UPLOAD_RESERVE_BYTES must be a safe integer of at least one MiB.");
        return bytes;
    }
    private readonly long reserve = reserveBytes is >= 0 and <= MaximumSafeInteger ? reserveBytes : throw new ArgumentOutOfRangeException(nameof(reserveBytes));
    private readonly SemaphoreSlim gate = new(1);
    private BigInteger pending;
    private async Task<BigInteger> AvailableAsync(CancellationToken token)
    {
        try { var bytes = await probe.AvailableBytesAsync(token).ConfigureAwait(false); return bytes >= 0 ? bytes : throw new InvalidDataException(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch { throw new ApiFault(503, "storage_capacity_unavailable", "The PC could not measure available disk space. Check storage and retry this file transfer.", true); }
    }
    public async Task<T> WithWriteAsync<T>(long bytes, Func<Task<T>> work, CancellationToken token = default)
    {
        if (bytes is < 0 or > MaximumSafeInteger) throw new ArgumentOutOfRangeException(nameof(bytes));
        if (bytes == 0) return await work().ConfigureAwait(false);
        var needed = new BigInteger(bytes) + 4096;
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (await AvailableAsync(token).ConfigureAwait(false) < reserve + pending + needed) throw new ApiFault(507, "upload_storage_reserve", "The PC needs more free disk space to continue this file. Free space and retry; the original transfer is preserved.", true);
            pending += needed;
        }
        finally { gate.Release(); }
        try { return await work().ConfigureAwait(false); }
        finally { await gate.WaitAsync().ConfigureAwait(false); try { pending -= needed; } finally { gate.Release(); } }
    }
    public async Task<StorageCapacitySnapshot> SnapshotAsync(CancellationToken token = default)
    {
        BigInteger? available = null;
        try { available = await AvailableAsync(token).ConfigureAwait(false); } catch (ApiFault) { }
        await gate.WaitAsync(token).ConfigureAwait(false);
        try { return new(available is null ? null : Clamp(available.Value), Clamp(pending), reserve, available is not null, available > MaximumSafeInteger); }
        finally { gate.Release(); }
    }
    private static long Clamp(BigInteger value) => value > MaximumSafeInteger ? MaximumSafeInteger : (long)value;
}
