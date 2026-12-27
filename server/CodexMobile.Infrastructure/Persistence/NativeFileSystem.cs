using System.ComponentModel;
using System.Runtime.InteropServices;

namespace CodexMobile.Infrastructure.Persistence;

internal static partial class NativeFileSystem
{
    [LibraryImport("kernel32.dll", EntryPoint = "CreateDirectoryW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CreateWindowsDirectory(string path, nint securityAttributes);
    [LibraryImport("libc", EntryPoint = "mkdir", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)] private static partial int CreateLinuxDirectory(string path, uint mode);
    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)] private static partial int OpenLinux(string path, int flags);
    [LibraryImport("libc", EntryPoint = "fsync", SetLastError = true)] private static partial int SyncLinux(int descriptor);
    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)] private static partial int CloseLinux(int descriptor);

    public static void CreateExclusiveDirectory(string path)
    {
        var success = OperatingSystem.IsWindows() ? CreateWindowsDirectory(path, 0)
            : OperatingSystem.IsMacOS() ? DarwinFileSystem.CreateExclusiveDirectory(path) : OperatingSystem.IsLinux() && CreateLinuxDirectory(path, 448) == 0;
        if (!success) throw new IOException("Private state ownership is already held or unavailable.", new Win32Exception(Marshal.GetLastPInvokeError()));
    }
    // A concurrent storage inventory can briefly hold the old Windows snapshot.
    // Retry only the atomic rename of the already flushed file, never the command.
    public static async Task PublishAsync(string temporary, string file, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try { File.Move(temporary, file, overwrite: true); return; }
            catch (Exception error) when (OperatingSystem.IsWindows() && attempt < 4 &&
                error is IOException or UnauthorizedAccessException &&
                (error.HResult & 0xFFFF) is 5 or 32 or 33)
            {
                await Task.Delay(20 << attempt, ct).ConfigureAwait(false);
            }
        }
    }

    public static void FlushDirectory(string path)
    {
        if (OperatingSystem.IsMacOS()) { DarwinFileSystem.FlushDirectory(path); return; }
        if (!OperatingSystem.IsLinux()) return;
        var descriptor = OpenLinux(path, 0x10000 | 0x80000);
        if (descriptor < 0) throw new IOException("Cannot open private directory for durable publication.", new Win32Exception(Marshal.GetLastPInvokeError()));
        try
        {
            while (SyncLinux(descriptor) != 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error != 4) throw new IOException("Private directory publication could not be made durable.", new Win32Exception(error));
            }
        }
        finally { CloseLinux(descriptor); }
    }
}
