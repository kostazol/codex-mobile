using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CodexMobile.Infrastructure.Persistence;

internal static partial class DarwinFileSystem
{
    private const string LibSystem = "/usr/lib/libSystem.B.dylib";
    private const int CurrentDirectory = -2;
    private const int CloseOnExec = 0x01000000;
    private const int DirectoryOnly = 0x00100000;
    private const int NoFollow = 0x100;
    private const int NoFollowAny = 0x20000000;
    private const int NonBlocking = 4;
    private const int ReadWrite = 2;
    private const int CreateExclusive = 0x200 | 0x800;
    private const uint OwnerReadWrite = 0x180;
    private const ushort OwnerDirectoryMode = 0x1c0;
    private const int ExtendedAcl = 0x100;

    internal static SafeFileHandle OpenDirectory(string path) =>
        OpenChecked(OpenAt(CurrentDirectory, path, CloseOnExec | DirectoryOnly | NoFollowAny));

    internal static SafeFileHandle OpenChild(SafeFileHandle parent, string name, bool directory, bool writable) =>
        OpenChecked(OpenAt(Descriptor(parent), name, CloseOnExec | NoFollow | (directory ? DirectoryOnly : NonBlocking | (writable ? ReadWrite : 0))));

    internal static SafeFileHandle CreateOrOpenFile(SafeFileHandle parent, string name)
    {
        var descriptor = CreateAt(Descriptor(parent), name, CloseOnExec | NoFollow | NonBlocking | ReadWrite | CreateExclusive,
            OwnerReadWrite, 0, 0, 0, 0, OwnerReadWrite);
        if (descriptor >= 0) return OpenChecked(descriptor);
        var error = Marshal.GetLastPInvokeError();
        if (error == 17) return OpenChild(parent, name, directory: false, writable: true);
        throw new IOException("Private upload could not be allocated.", new Win32Exception(error));
    }

    internal static void DeleteChild(SafeFileHandle parent, string name)
    {
        if (UnlinkAt(Descriptor(parent), name, 0) != 0 && Marshal.GetLastPInvokeError() != 2)
            throw new IOException("Private upload cannot be removed.");
    }

    internal static Status GetStatus(SafeFileHandle file)
    {
        Status info;
        var result = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? FStat(file, out info) : FStatInode64(file, out info);
        if (result != 0) throw new IOException("Media object type is unavailable.");
        return info;
    }

    internal static void SecureDirectory(string path)
    {
        using var directory = OpenDirectory(path);
        // Darwin ACL grants are separate from the POSIX mode bits. Remove any inherited grants on the private root.
        if (ChangeMode(directory, OwnerDirectoryMode) != 0 || DeleteAcl(directory, ExtendedAcl) != 0 && Marshal.GetLastPInvokeError() != 2)
            throw new IOException("Cannot secure the private state directory.");
    }

    internal static bool CreateExclusiveDirectory(string path) => MakeDirectory(path, OwnerDirectoryMode) == 0;

    internal static void FlushDirectory(string path)
    {
        using var directory = OpenDirectory(path);
        while (Sync(directory) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error != 4) throw new IOException("Private directory publication could not be made durable.", new Win32Exception(error));
        }
    }

    private static int Descriptor(SafeFileHandle handle) => handle.DangerousGetHandle().ToInt32();
    private static SafeFileHandle OpenChecked(int descriptor) => descriptor >= 0
        ? new((nint)descriptor, ownsHandle: true) : throw new IOException("Media cannot be opened.");

    // Darwin LP64 struct stat with 64-bit inodes. See Apple XNU bsd/sys/stat.h.
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    internal struct Status
    {
        [FieldOffset(0)] public uint Device;
        [FieldOffset(4)] public ushort Mode;
        [FieldOffset(6)] public ushort Links;
        [FieldOffset(8)] public ulong Inode;
        [FieldOffset(48)] public long Modified;
        [FieldOffset(56)] public long ModifiedFraction;
        [FieldOffset(64)] public long Changed;
        [FieldOffset(72)] public long ChangedFraction;
        [FieldOffset(96)] public long Length;
    }

    [LibraryImport(LibSystem, EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int parent, string name, int flags);

    // Darwin arm64 passes the variadic mode on the stack. On Intel it follows the fixed arguments in a register.
    [LibraryImport(LibSystem, EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int CreateAt(int parent, string name, int flags, uint registerMode,
        nint unused1, nint unused2, nint unused3, nint unused4, uint stackMode);

    [LibraryImport(LibSystem, EntryPoint = "unlinkat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int UnlinkAt(int parent, string name, int flags);

    [LibraryImport(LibSystem, EntryPoint = "fstat", SetLastError = true)]
    private static partial int FStat(SafeFileHandle file, out Status status);

    [LibraryImport(LibSystem, EntryPoint = "fstat$INODE64", SetLastError = true)]
    private static partial int FStatInode64(SafeFileHandle file, out Status status);

    [LibraryImport(LibSystem, EntryPoint = "fchmod", SetLastError = true)]
    private static partial int ChangeMode(SafeFileHandle directory, ushort mode);

    [LibraryImport(LibSystem, EntryPoint = "mkdir", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int MakeDirectory(string path, ushort mode);

    [LibraryImport(LibSystem, EntryPoint = "fsync", SetLastError = true)]
    private static partial int Sync(SafeFileHandle directory);

    [LibraryImport(LibSystem, EntryPoint = "acl_delete_fd_np", SetLastError = true)]
    private static partial int DeleteAcl(SafeFileHandle directory, int type);
}
