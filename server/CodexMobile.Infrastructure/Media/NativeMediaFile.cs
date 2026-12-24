using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using CodexMobile.Core.Attachments;
using CodexMobile.Infrastructure.Persistence;
using System.ComponentModel;

namespace CodexMobile.Infrastructure.Media;

internal static partial class NativeMediaFile
{
    // Windows directory handles deny delete/rename while the chain is held. Writes
    // remain shareable; the final file's size and mtime are checked around reading.
    // On Unix, each component is opened relative to its retained parent descriptor.
    internal static SafeFileHandle OpenAnchor(string anchor) => OperatingSystem.IsWindows() ? WindowsOpen(anchor, true)
        : OperatingSystem.IsMacOS() ? DarwinFileSystem.OpenDirectory(anchor) : LinuxOpenAt(-100, "/", true);
    internal static SafeFileHandle OpenChild(SafeFileHandle parent, string full, string name, bool directory, bool writable = false) => OperatingSystem.IsWindows()
        ? WindowsOpen(full, directory, writable) : OperatingSystem.IsMacOS() ? DarwinFileSystem.OpenChild(parent, name, directory, writable)
        : LinuxOpenAt(parent.DangerousGetHandle().ToInt32(), name, directory, writable);
    private static SafeFileHandle WindowsOpen(string path, bool directory, bool writable = false)
    {
        var handle = CreateWindowsFile(@"\\?\" + path, directory ? 0u : writable ? 0xc0000000u : 0x80000000u, 3, 0, 3, 0x00200000u | (directory ? 0x02000000u : 0u), 0);
        if (handle.IsInvalid) { handle.Dispose(); throw new IOException("Media cannot be opened."); }
        return handle;
    }
    private static SafeFileHandle LinuxOpenAt(int parent, string name, bool directory, bool writable = false)
    {
        var fd = OpenLinux(parent, name, 0x80000 | 0x20000 | (directory ? 0x200000 | 0x10000 : 0x800 | (writable ? 2 : 0)));
        if (fd < 0) throw new IOException("Media cannot be opened.");
        return new SafeFileHandle((nint)fd, true);
    }
    internal static SafeFileHandle CreateOrOpenChild(SafeFileHandle parent, string full, string name)
    {
        if (OperatingSystem.IsMacOS()) return DarwinFileSystem.CreateOrOpenFile(parent, name);
        if (OperatingSystem.IsWindows())
        {
            var created = CreateWindowsFile(@"\\?\" + full, 0xc0000000u, 3, 0, 1, 0x00200000u, 0);
            if (!created.IsInvalid) return created;
            var error = Marshal.GetLastPInvokeError(); created.Dispose();
            if (error is not (80 or 183)) throw new IOException("Private upload could not be allocated.", new Win32Exception(error));
        }
        else
        {
            var descriptor = CreateLinux(parent.DangerousGetHandle().ToInt32(), name, 2 | 64 | 128 | 0x80000 | 0x20000 | 0x800, 384);
            if (descriptor >= 0) return new((nint)descriptor, true);
            var error = Marshal.GetLastPInvokeError(); if (error != 17) throw new IOException("Private upload could not be allocated.", new Win32Exception(error));
        }
        return OpenChild(parent, full, name, false, true);
    }
    internal static UploadFileIdentity UploadIdentity(SafeFileHandle handle)
    {
        if (OperatingSystem.IsWindows())
        {
            var value = Identity(handle, false);
            if (!GetWindowsBasic(handle, 0, out var basic, 40)) throw new IOException("Private upload metadata is unavailable.");
            return new(value.Volume, value.Inode, value.InodeHigh, value.Length, value.Modified, value.ModifiedFraction, basic.ChangeTime, 0);
        }
        if (OperatingSystem.IsMacOS())
        {
            var value = DarwinStatus(handle, directory: false);
            return new(value.Device, value.Inode, 0, value.Length, value.Modified, checked((uint)value.ModifiedFraction),
                value.Changed, checked((uint)value.ChangedFraction));
        }
        const uint required = 0x3c1;
        if (StatLinux(handle.DangerousGetHandle().ToInt32(), "", 0x1000, required, out var info) != 0 || (info.Mask & required) != required || (info.Mode & 0xf000) != 0x8000) throw new IOException("Private upload metadata is unavailable.");
        return new(((ulong)info.DeviceMajor << 32) | info.DeviceMinor, info.Inode, 0, checked((long)info.Size), info.Modified, info.ModifiedFraction, info.Changed, info.ChangedFraction);
    }
    internal static void RequireSingleLink(SafeFileHandle handle)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!GetWindowsInformation(handle, out var info) || info.Links != 1) throw new IOException("Linked media is unavailable for this operation.");
        }
        else if (OperatingSystem.IsMacOS())
        {
            if (DarwinStatus(handle, directory: false).Links != 1) throw new IOException("Linked media is unavailable for this operation.");
        }
        else if (StatLinux(handle.DangerousGetHandle().ToInt32(), "", 0x1000, 4, out var info) != 0 || (info.Mask & 4) == 0 || info.Links != 1) throw new IOException("Linked media is unavailable for this operation.");
    }
    internal static void DeleteChild(SafeFileHandle parent, string full, string name)
    {
        if (OperatingSystem.IsWindows())
        {
            using var target = CreateWindowsFile(@"\\?\" + full, 0x10000u | 0x80u, 7, 0, 3, 0x00200000u, 0);
            if (target.IsInvalid) { if (Marshal.GetLastPInvokeError() is 2 or 3) return; throw new IOException("Private upload cannot be removed."); }
            if (!GetWindowsInformation(target, out var info) || (info.Attributes & (0x400 | 0x10)) != 0) throw new IOException("Linked or non-file uploads are not removed.");
            var remove = 1;
            if (!SetWindowsDisposition(target, 4, in remove, 4)) throw new IOException("Private upload cannot be removed.");
        }
        else if (OperatingSystem.IsMacOS()) DarwinFileSystem.DeleteChild(parent, name);
        else if (UnlinkLinux(parent.DangerousGetHandle().ToInt32(), name, 0) != 0 && Marshal.GetLastPInvokeError() != 2) throw new IOException("Private upload cannot be removed.");
    }
    internal static MediaFileIdentity Identity(SafeFileHandle handle, bool directory)
    {
        if (OperatingSystem.IsWindows())
        {
            if (GetWindowsType(handle) != 1 || !GetWindowsInformation(handle, out var info) || !GetWindowsId(handle, 18, out var id, 24)
                || (info.Attributes & 0x400) != 0 || ((info.Attributes & 0x10) != 0) != directory) throw new IOException("Media object type is unavailable.");
            // ReFS does not guarantee uniqueness of BY_HANDLE_FILE_INFORMATION's
            // 64-bit index. Keep FileIdInfo's complete ID and volume serial.
            return new(id.Volume, id.Low, id.High, checked((long)(((ulong)info.SizeHigh << 32) | info.SizeLow)),
                ((long)info.WriteHigh << 32) | info.WriteLow, 0);
        }
        if (OperatingSystem.IsMacOS())
        {
            var info = DarwinStatus(handle, directory);
            return new(info.Device, info.Inode, 0, info.Length, info.Modified, checked((uint)info.ModifiedFraction));
        }
        // statx has a fixed UAPI layout; fstat's libc struct is architecture-specific.
        const uint required = 0x341; // type, inode, size, modification time
        if (StatLinux(handle.DangerousGetHandle().ToInt32(), "", 0x1000, required, out var value) != 0
            || (value.Mask & required) != required || (value.Mode & 0xf000) != (directory ? 0x4000 : 0x8000)) throw new IOException("Media object type is unavailable.");
        return new(((ulong)value.DeviceMajor << 32) | value.DeviceMinor, value.Inode, 0, checked((long)value.Size), value.Modified, value.ModifiedFraction);
    }
    private static DarwinFileSystem.Status DarwinStatus(SafeFileHandle handle, bool directory)
    {
        var status = DarwinFileSystem.GetStatus(handle);
        if ((status.Mode & 0xf000) != (directory ? 0x4000 : 0x8000)) throw new IOException("Media object type is unavailable.");
        return status;
    }
    internal static string FinalWindowsPath(SafeFileHandle handle)
    {
        var text = new StringBuilder(32768); var length = GetWindowsPath(handle, text, text.Capacity, 0);
        if (length == 0 || length >= text.Capacity) throw new IOException("Media canonical path is unavailable.");
        var path = text.ToString();
        if (!path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) throw new IOException("Media canonical path is unavailable.");
        return path[4..];
    }
    [StructLayout(LayoutKind.Sequential)] private struct WindowsInfo
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [StructLayout(LayoutKind.Sequential)] private struct WindowsId
    {
        public ulong Volume, Low, High;
    }
    [StructLayout(LayoutKind.Sequential)] private struct WindowsBasic
    {
        public long CreationTime, AccessTime, WriteTime, ChangeTime;
        public uint Attributes;
    }
    [StructLayout(LayoutKind.Explicit, Size = 256)] private struct LinuxInfo
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(112)] public long Modified;
        [FieldOffset(120)] public uint ModifiedFraction;
        [FieldOffset(96)] public long Changed;
        [FieldOffset(104)] public uint ChangedFraction;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }
    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateWindowsFile(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [LibraryImport("kernel32.dll", EntryPoint = "GetFileType")] private static partial uint GetWindowsType(SafeFileHandle handle);
    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowsInformation(SafeFileHandle handle, out WindowsInfo info);
    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowsId(SafeFileHandle handle, int informationClass, out WindowsId info, uint size);
    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowsBasic(SafeFileHandle handle, int informationClass, out WindowsBasic info, uint size);
    [LibraryImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowsDisposition(SafeFileHandle handle, int informationClass, in int info, uint size);
    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetWindowsPath(SafeFileHandle handle, StringBuilder text, int capacity, uint flags);
    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)] private static partial int OpenLinux(int parent, string name, int flags);
    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)] private static partial int CreateLinux(int parent, string name, int flags, uint mode);
    [LibraryImport("libc", EntryPoint = "unlinkat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)] private static partial int UnlinkLinux(int parent, string name, int flags);
    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)] private static partial int StatLinux(int handle, string path, int flags, uint mask, out LinuxInfo info);
}
