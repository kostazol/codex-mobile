using System.Numerics;
using System.Runtime.InteropServices;
using CodexMobile.Core.Attachments;
using CodexMobile.Infrastructure.Persistence;

namespace CodexMobile.Infrastructure.Attachments;

public sealed partial class FileSystemSpaceProbe(string directory) : IStorageSpaceProbe
{
    private readonly string path = PrivateDirectory.Normalize(directory);
    public Task<BigInteger> AvailableBytesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); PrivateDirectory.RejectLinks(path);
        if (OperatingSystem.IsWindows())
        {
            // Unlike DriveInfo(Path.GetPathRoot), this also measures a directory
            // mounted on another volume and respects the caller's disk quota.
            if (!WindowsSpace(@"\\?\" + path, out var available, out _, out _)) throw new IOException("Storage measurement failed.");
            return Task.FromResult(new BigInteger(available));
        }
        // APFS can present a different data volume beneath the boot volume.
        if (OperatingSystem.IsMacOS()) return Task.FromResult(new BigInteger(new DriveInfo(path).AvailableFreeSpace));
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var mount = DriveInfo.GetDrives().Where(drive => path == Path.TrimEndingDirectorySeparator(drive.Name) || path.StartsWith(Path.TrimEndingDirectorySeparator(drive.Name).TrimEnd('/') + '/', StringComparison.Ordinal)).OrderByDescending(drive => drive.Name.Length).FirstOrDefault() ?? throw new IOException("Storage measurement failed.");
        return Task.FromResult(new BigInteger(mount.AvailableFreeSpace));
    }
    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool WindowsSpace(string path, out ulong available, out ulong total, out ulong free);
}
