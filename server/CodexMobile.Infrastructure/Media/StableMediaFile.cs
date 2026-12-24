using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using CodexMobile.Core.Attachments;

namespace CodexMobile.Infrastructure.Media;

/// <summary>Shared no-follow traversal retains each opened identity. Historical
/// media uses readonly access; private upload writes/create/delete are admitted
/// separately through PrivateAttachmentFiles, never through a client path.</summary>
internal sealed class StableMediaFile : IDisposable
{
    private readonly List<SafeFileHandle> handles = [];
    private readonly List<MediaFileIdentity> identities = [];
    private readonly string root;
    private readonly string file;
    private readonly bool writable, create, requireSingleLink;
    private StableMediaFile(string root, string file, bool writable = false, bool create = false, bool requireSingleLink = false)
    {
        this.root = root; this.file = file; this.writable = writable; this.create = create; this.requireSingleLink = requireSingleLink;
    }
    internal long Length => identities[^1].Length;
    internal static StableMediaFile Open(string root, string file, bool writable = false, bool create = false, bool requireSingleLink = false)
    {
        var result = new StableMediaFile(root, file, writable, create, requireSingleLink);
        try { result.Walk(); return result; } catch { result.Dispose(); throw; }
    }
    internal static void Remove(string root, string file) { using var parent = new StableMediaFile(root, file); parent.Walk(remove: true); }
    private void Walk(bool remove = false)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        var anchor = Path.GetPathRoot(file) ?? throw new IOException("Media path is unavailable.");
        var components = file[anchor.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var current = anchor;
        Add(NativeMediaFile.OpenAnchor(anchor), true);
        for (var index = 0; index < components.Length; index++)
        {
            var directory = index < components.Length - 1;
            current = Path.Combine(current, components[index]);
            if (!directory && remove) { NativeMediaFile.DeleteChild(handles[^1], current, components[index]); return; }
            Add(!directory && create ? NativeMediaFile.CreateOrOpenChild(handles[^1], current, components[index]) : NativeMediaFile.OpenChild(handles[^1], current, components[index], directory, writable && !directory), directory);
            if (!directory && (writable || requireSingleLink)) NativeMediaFile.RequireSingleLink(handles[^1]);
            if (OperatingSystem.IsWindows() && current.Equals(root, StringComparison.OrdinalIgnoreCase)
                && !NativeMediaFile.FinalWindowsPath(handles[^1]).Equals(root, StringComparison.OrdinalIgnoreCase)) throw new IOException("Media root is not canonical.");
        }
        if (OperatingSystem.IsWindows() && !Codex.History.HistoricalMediaReader.Inside(root, NativeMediaFile.FinalWindowsPath(handles[^1]))) throw new IOException("Media path is outside storage.");
    }
    private void Add(SafeFileHandle handle, bool directory)
    {
        handles.Add(handle);
        identities.Add(NativeMediaFile.Identity(handle, directory));
    }
    internal async Task<byte[]> ReadAsync(int maximumBytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Length < 0 || Length > maximumBytes) throw new IOException("Media exceeds the bounded read.");
        VerifyVisible();
        var data = new byte[(int)Length]; var offset = 0;
        while (offset < data.Length)
        {
            var count = await RandomAccess.ReadAsync(handles[^1], data.AsMemory(offset, Math.Min(data.Length - offset, 65536)), offset, cancellationToken).ConfigureAwait(false);
            if (count == 0) throw new IOException("Media changed while reading.");
            offset += count;
        }
        cancellationToken.ThrowIfCancellationRequested();
        RequireUnchanged();
        return data;
    }
    internal async Task CopyToAsync(Stream destination, Func<Task> verify, Action checkScope, CancellationToken ct)
    {
        var buffer = new byte[65536];
        long offset = 0;
        var verifiedAt = Stopwatch.GetTimestamp();
        while (offset < Length)
        {
            var count = await ReadAtAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, Length - offset)), offset, ct).ConfigureAwait(false);
            if (count == 0) throw new IOException("Media changed while reading.");
            offset += count;
            checkScope();
            // Check live authorization periodically and before the final bytes so
            // a changed source cannot produce a successful fixed-length response.
            if (offset == Length || Stopwatch.GetElapsedTime(verifiedAt) >= TimeSpan.FromSeconds(2))
            {
                await verify().ConfigureAwait(false);
                RequireUnchanged();
                verifiedAt = Stopwatch.GetTimestamp();
            }
            await destination.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
        }
    }
    internal void RequireUnchanged()
    {
        if (NativeMediaFile.Identity(handles[^1], false) != identities[^1]) throw new IOException("Media changed while reading.");
        VerifyVisible();
    }
    // A transactional reader owns its snapshot. The path must still identify
    // the same file even when a different transaction changed its contents.
    internal void RequireSameObject() => VerifyVisible(requireSameData: false);
    private void VerifyVisible(bool requireSameData = true)
    {
        using var visible = Open(root, file, requireSingleLink: requireSingleLink);
        if (identities.Count != visible.identities.Count || !identities.Zip(visible.identities).All(pair => pair.First.SameObject(pair.Second))) throw new IOException("Media changed while reading.");
        if (requireSameData && identities[^1] != visible.identities[^1]) throw new IOException("Media changed while reading.");
    }
    internal UploadFileIdentity UploadIdentity() => NativeMediaFile.UploadIdentity(handles[^1]);
    internal bool UploadMatchesVisible(UploadFileIdentity expected)
    {
        try
        {
            using var visible = Open(root, file);
            return identities.Count == visible.identities.Count && identities.Zip(visible.identities).All(pair => pair.First.SameObject(pair.Second)) && UploadIdentity() == expected && visible.UploadIdentity() == expected;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
    internal Task<int> ReadAtAsync(Memory<byte> data, long offset, CancellationToken token) => RandomAccess.ReadAsync(handles[^1], data, offset, token).AsTask();
    internal Task WriteAtAsync(ReadOnlyMemory<byte> data, long offset, CancellationToken token)
    {
        if (!writable) throw new InvalidOperationException("Readonly media cannot be written.");
        return RandomAccess.WriteAsync(handles[^1], data, offset, token).AsTask();
    }
    internal void Flush() => RandomAccess.FlushToDisk(handles[^1]);
    public void Dispose() { for (var index = handles.Count - 1; index >= 0; index--) handles[index].Dispose(); handles.Clear(); }
}

internal readonly record struct MediaFileIdentity(ulong Volume, ulong Inode, ulong InodeHigh, long Length, long Modified, uint ModifiedFraction)
{
    internal bool SameObject(MediaFileIdentity other) => Volume == other.Volume && Inode == other.Inode && InodeHigh == other.InodeHigh;
}
