using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;

internal static class ManagedAppServerOwner
{
    internal static async Task<bool> IsStoppedAsync(string daemonPath, string socketPath)
    {
        using (var evidence = ReadProcessRecord(daemonPath))
        {
            if (evidence is not null)
            {
                var record = evidence.RootElement;
                var id = record.GetProperty("pid").GetInt32();
                var time = record.GetProperty("processStartTime");
                if (id <= 0 || !long.TryParse(time.ValueKind == JsonValueKind.String ? time.GetString() : time.GetRawText(),
                    NumberStyles.None, CultureInfo.InvariantCulture, out var created) || created <= 0)
                    throw new InvalidDataException("The managed App Server process record is invalid.");
                try
                {
                    using var owner = Process.GetProcessById(id);
                    if (!owner.HasExited && owner.StartTime.ToFileTimeUtc() == created) return false;
                }
                catch (ArgumentException) { }
            }
        }

        var directory = Path.GetDirectoryName(socketPath)!;
        if (!Directory.Exists(directory) || !Directory.EnumerateFileSystemEntries(directory, Path.GetFileName(socketPath)).Any()) return true;
        using var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await connection.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), timeout.Token); }
        catch (SocketException error) when (error.SocketErrorCode is SocketError.ConnectionRefused or SocketError.AddressNotAvailable) { return true; }
        return false;
    }

    private static JsonDocument? ReadProcessRecord(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length is <= 0 or > 32768) throw new InvalidDataException("The managed App Server process record is invalid.");
            return JsonDocument.Parse(file);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
}
