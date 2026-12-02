using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Attachments;
using CodexMobile.Infrastructure.Persistence;

namespace CodexMobile.AcceptanceHost;

/// <summary>Only the test-owned selected writes fail; all reads and successful writes use the production file port.</summary>
internal sealed class FaultDocuments(PrivateDocuments inner) : IPrivateDocuments
{
    private async Task Probe(string relative, CancellationToken ct)
    {
        if (relative is not ("queue-claims.json" or "uploads.json")) return;
        var marker = Path.Combine(inner.Root, relative + ".tmp");
        if (Directory.Exists(marker)) await File.WriteAllBytesAsync(marker, [], ct); // Real EISDIR, no source-owner dispatch.
    }
    public Task<byte[]?> ReadAsync(string relative, int maximum, CancellationToken ct = default) => inner.ReadAsync(relative, maximum, ct);
    public Task<T?> ReadStreamAsync<T>(string relative, Func<Stream, CancellationToken, Task<T>> read, CancellationToken ct = default) where T : class => inner.ReadStreamAsync(relative, read, ct);
    public async Task WriteAsync(string relative, ReadOnlyMemory<byte> bytes, CancellationToken ct = default)
    { await Probe(relative, ct); await inner.WriteAsync(relative, bytes, ct); }
    public async Task WriteStreamAsync(string relative, Func<Stream, CancellationToken, Task> write, CancellationToken ct = default)
    { await Probe(relative, ct); await inner.WriteStreamAsync(relative, write, ct); }
}

/// <summary>The same externally controlled low-space/outage fixture as the reference native journeys.</summary>
internal sealed class FaultSpace(string root) : IStorageSpaceProbe
{
    private readonly FileSystemSpaceProbe physical = new(root);
    private readonly SemaphoreSlim gate = new(1, 1);
    private string? nonce;
    private int probes, failures;
    private object? prefix;
    public async Task<BigInteger> AvailableBytesAsync(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            var control = Path.Combine(root, "capacity-fixture.json");
            if (!File.Exists(control)) return await physical.AvailableBytesAsync(ct);
            using var input = JsonDocument.Parse(await File.ReadAllBytesAsync(control, ct));
            var next = input.RootElement.GetProperty("nonce").GetString(); var mode = input.RootElement.GetProperty("mode").GetString();
            if (!Guid.TryParseExact(next, "D", out _) || mode is not ("low" or "outage")) throw new InvalidDataException("Invalid owned capacity fixture.");
            if (nonce != next) { nonce = next; probes = 0; failures = 0; prefix = null; }
            probes++;
            if (probes is >= 3 && probes <= (mode == "low" ? 3 : 6))
            {
                if (prefix is null)
                {
                    using var data = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(root, "uploads.json"), ct));
                    var transfer = data.RootElement.GetProperty("transfers").EnumerateObject().Select(row => row.Value.GetProperty("data")).First(row => row.GetProperty("name").GetString() == "capacity-" + mode + ".bin");
                    var file = transfer.GetProperty("path").GetString()!;
                    if (!Path.GetFullPath(file).StartsWith(Path.Combine(root, "uploads") + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) throw new InvalidDataException("Capacity evidence left its owned files.");
                    // The production append still owns a writable handle here.
                    // Match its read/write sharing and inspect only this fixture's
                    // expected first chunk, rather than causing a sharing outage.
                    await using var saved = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    if (saved.Length != 512 * 1024) throw new InvalidDataException("Capacity fixture did not retain exactly its first chunk.");
                    var bytes = new byte[512 * 1024]; await saved.ReadExactlyAsync(bytes, ct);
                    prefix = new { originalId = transfer.GetProperty("id").GetString(), savedPrefixBytes = bytes.Length, savedPrefixSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)) };
                }
                var values = JsonSerializer.SerializeToElement(prefix, ApiJson.Wire);
                await File.WriteAllTextAsync(Path.Combine(root, "capacity-fault-evidence.json"), JsonSerializer.Serialize(new { nonce, mode, failures = ++failures,
                    originalId = values.GetProperty("originalId"), savedPrefixBytes = values.GetProperty("savedPrefixBytes"), savedPrefixSha256 = values.GetProperty("savedPrefixSha256") }, ApiJson.Wire), ct);
                if (mode == "outage") throw new IOException("Synthetic unavailable capacity probe.");
                return BigInteger.Zero;
            }
            return await physical.AvailableBytesAsync(ct);
        }
        finally { gate.Release(); }
    }
}
