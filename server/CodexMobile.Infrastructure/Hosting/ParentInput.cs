using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CodexMobile.Infrastructure.Hosting;

/// <summary>Owns a cancellable duplicate, never the process-global Windows stdin handle.</summary>
public static partial class ParentInput
{
    public static Stream Open()
    {
        if (OperatingSystem.IsLinux()) return new LinuxPipe();
        if (!OperatingSystem.IsWindows()) return Console.OpenStandardInput();
        var standard = GetStandardInput(-10);
        if (GetHandleType(standard) != 3 || !DuplicateHandle(new(-1), standard, new(-1), out var copy, 0, false, 2))
            throw new IOException("Hosted mode requires an owned parent input pipe.");
        try { return new FileStream(copy, FileAccess.Read, bufferSize: 1, isAsync: false); }
        catch { copy.Dispose(); throw; }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetStdHandle")] private static partial nint GetStandardInput(int id);
    [LibraryImport("kernel32.dll", EntryPoint = "GetFileType")] private static partial uint GetHandleType(nint handle);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DuplicateHandle(nint sourceProcess, nint sourceHandle, nint targetProcess, out SafeFileHandle targetHandle, uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint options);

    // Linux synchronous FileStream reads need readiness observation before the
    // single consumer reads, so cancellation cannot leave a blocked worker.
    private sealed class LinuxPipe : Stream
    {
        private readonly SafeFileHandle handle;
        private readonly FileStream stream;
        public LinuxPipe()
        {
            var duplicate = DuplicateLinux(0, 1030, 0); // F_DUPFD_CLOEXEC; never change stdin's shared O_NONBLOCK flags.
            if (duplicate < 0) throw new IOException("Cannot duplicate hosted parent input.");
            handle = new(new nint(duplicate), true);
            try { stream = new(handle, FileAccess.Read, 1, false); } catch { handle.Dispose(); throw; }
        }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.IsEmpty) return 0;
            var referenced = false;
            try
            {
                handle.DangerousAddRef(ref referenced);
                var descriptor = new PollDescriptor { File = handle.DangerousGetHandle().ToInt32(), Events = 1 };
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested(); descriptor.Returned = 0;
                    var result = PollLinux(ref descriptor, 1, 0);
                    if (result < 0)
                    {
                        if (Marshal.GetLastPInvokeError() == 4) continue; // EINTR
                        throw new IOException("Cannot observe hosted parent input.");
                    }
                    if ((descriptor.Returned & 32) != 0) throw new IOException("Hosted parent input is no longer valid."); // POLLNVAL
                    if ((descriptor.Returned & (1 | 8 | 16)) != 0) // POLLIN/POLLERR/POLLHUP: drain remaining bytes then EOF.
                        return await stream.ReadAsync(buffer[..Math.Min(buffer.Length, 256)], cancellationToken).ConfigureAwait(false);
                    await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                }
            }
            finally { if (referenced) handle.DangerousRelease(); }
        }
        public override bool CanRead => stream.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) stream.Dispose(); base.Dispose(disposing); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct PollDescriptor { public int File; public short Events; public short Returned; }
    [LibraryImport("libc", EntryPoint = "fcntl", SetLastError = true)] private static partial int DuplicateLinux(int descriptor, int command, int minimum);
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)] private static partial int PollLinux(ref PollDescriptor descriptors, nuint count, int timeout);
}
