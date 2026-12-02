using System.Text;
using CodexMobile.Infrastructure.Media;

namespace CodexMobile.Infrastructure.Push;

/// <summary>Bounded no-follow read of an operator-supplied origin gateway key.</summary>
public static class RelayIngressKey
{
    public static async Task<byte[]> ReadAsync(string file, CancellationToken ct)
    {
        try
        {
            if (!Path.IsPathFullyQualified(file)) throw new InvalidDataException();
            using var handle = StableMediaFile.Open(Path.GetDirectoryName(file)!, file);
            var text = Encoding.ASCII.GetString(await handle.ReadAsync(66, ct).ConfigureAwait(false)).TrimEnd('\r', '\n');
            if (text.Length != 64 || text.Any(c => c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))) throw new InvalidDataException();
            return Convert.FromHexString(text);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { throw new InvalidDataException("Relay ingress credential is unavailable or invalid."); }
    }
}
