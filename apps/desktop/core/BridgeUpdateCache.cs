using System.Security.Cryptography;

namespace CodexMobile.Host;

public sealed class BridgeUpdateCache
{
    private readonly string root;
    private readonly Func<BridgeReleaseClient> createClient;
    private readonly SemaphoreSlim downloads = new(1, 1);

    internal BridgeUpdateCache(string root, Func<BridgeReleaseClient> createClient)
    {
        if (!Path.IsPathFullyQualified(root))
            throw new BridgeReleaseException(BridgeReleaseError.DestinationUnavailable);
        this.root = Path.GetFullPath(root);
        this.createClient = createClient;
    }

    public static BridgeUpdateCache CreateDefault() => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodexMobile", "Updates", "verified"),
        BridgeReleaseClient.CreateDefault);

    public async Task<string> GetOrDownloadAsync(BridgeReleaseCandidate candidate, CancellationToken ct = default)
    {
        BridgeReleaseClient.ValidateSetupCandidate(candidate);
        var directory = Path.Combine(root, candidate.Sha256);
        var destination = Path.Combine(directory, BridgeReleaseClient.SetupFileName);

        await downloads.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            HostSettings.RejectLinkedAncestors(directory);
            if (await MatchesReleaseAsync(destination, candidate, ct).ConfigureAwait(false)) return destination;

            var incoming = Path.Combine(directory, ".download-" + Guid.NewGuid().ToString("N"));
            var staged = Path.Combine(incoming, BridgeReleaseClient.SetupFileName);
            Directory.CreateDirectory(incoming);
            try
            {
                using var client = createClient();
                await client.DownloadAsync(candidate, staged, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                HostSettings.RejectLinkedAncestors(directory);
                if (!await MatchesReleaseAsync(destination, candidate, ct).ConfigureAwait(false))
                {
                    try { File.Move(staged, destination, overwrite: true); }
                    catch (IOException)
                    {
                        // Another Bridge process may have published and opened the same verified file.
                        if (!await MatchesReleaseAsync(destination, candidate, ct).ConfigureAwait(false)) throw;
                    }
                }
                return destination;
            }
            finally
            {
                try
                {
                    HostSettings.RejectLinkedAncestors(incoming);
                    File.Delete(staged);
                    Directory.Delete(incoming);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { }
            }
        }
        catch (Exception error) when (error is IOException and not BridgeReleaseException or UnauthorizedAccessException or InvalidOperationException)
        { throw new BridgeReleaseException(BridgeReleaseError.DestinationUnavailable); }
        finally { downloads.Release(); }
    }

    private static async Task<bool> MatchesReleaseAsync(string path, BridgeReleaseCandidate candidate, CancellationToken ct)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new BridgeReleaseException(BridgeReleaseError.DestinationUnavailable);
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            return file.Length == candidate.Length &&
                Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false)) == candidate.Sha256;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }
}
