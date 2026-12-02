using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Attachments;

public sealed partial class AttachmentStore
{
    private StoredFile Allocate(string rawName, string mime)
    {
        var name = Regex.Replace(rawName, "[\\u0000-\\u001f\\u007f]", "", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)).Replace('/', '_').Replace('\\', '_');
        name = name[..Math.Min(160, name.Length)]; if (name.Length == 0) name = "attachment";
        var id = newId(); var safe = Regex.Replace(name, "[^a-zA-Z0-9._-]", "_", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return new(id, name, mime, 0, Now + 86400000, files.AllocatePath(id, safe));
    }
    private async Task EnsureAllocatedAsync(string path, Func<Task>? admit)
    {
        files.AssertOwnedPath(path); if (await files.IsAllocatedAsync(path).ConfigureAwait(false)) return;
        await capacity.WithWriteAsync(4096, async () => { if (admit is not null) await admit().ConfigureAwait(false); await files.CreateEmptyAsync(path).ConfigureAwait(false); return true; }).ConfigureAwait(false);
        if (!await files.IsAllocatedAsync(path).ConfigureAwait(false)) throw Changed("The file transfer path changed.");
    }
    private static byte[] Decode(string encoded, int maximum, string message)
    {
        if (encoded.Length > ((maximum + 2) / 3) * 4 || encoded.Length % 4 != 0) throw new ApiFault(400, "invalid_attachment", message);
        try { var bytes = Convert.FromBase64String(encoded); return Convert.ToBase64String(bytes) == encoded ? bytes : throw new FormatException(); }
        catch (FormatException) { throw new ApiFault(400, "invalid_attachment", message); }
    }
    private static async Task<byte[]> ReadExactAsync(IUploadFile file, int size, long offset, CancellationToken token)
    {
        var data = new byte[size]; var read = 0;
        while (read < size) { var count = await file.ReadAsync(data.AsMemory(read), offset + read, token).ConfigureAwait(false); if (count == 0) throw new IOException("Incomplete attachment read."); read += count; }
        return data;
    }
    private static T ReadInput<T>(JsonElement raw)
    {
        try { return JsonSerializer.Deserialize<T>(LegacyJson.Stringify(raw), ApiJson.Requests) ?? throw ApiFault.InvalidRequest(); }
        catch (Exception error) when (error is JsonException or NotSupportedException) { throw ApiFault.InvalidRequest(); }
    }
    public Task<AttachmentTransferStarted> BeginAsync(string scope, JsonElement input, Func<Task>? admit = null)
    { var raw = input.Clone(); return BeginCoreAsync(scope, ReadInput<BeginAttachmentTransfer>(raw), raw, admit); }
    public Task<AttachmentTransferStarted> BeginAsync(string scope, BeginAttachmentTransfer input, Func<Task>? admit = null) => BeginCoreAsync(scope, input, null, admit);
    private Task<AttachmentTransferStarted> BeginCoreAsync(string scope, BeginAttachmentTransfer input, JsonElement? orderedInput, Func<Task>? admit) => Own(async () =>
    {
        await ExpireCoreAsync().ConfigureAwait(false); var key = LegacyJson.Key(scope, input.OperationId); var hash = orderedInput is { } raw ? LegacyJson.Revision(raw) : Hash(input);
        return await FileAsync(key, async () =>
        {
            var selected = await MutateAsync(async () =>
            {
                if (admit is not null) await admit().ConfigureAwait(false);
                var previous = entries.GetValueOrDefault(key); var transfer = transfers.GetValueOrDefault(key);
                if (previous is not null || transfer is not null)
                {
                    if ((previous?.Hash ?? transfer!.Hash) != hash) throw new ApiFault(409, "operation_conflict", "This upload ID belongs to another file.");
                    return (data: previous?.Data ?? transfer!.Data, complete: previous is not null);
                }
                var data = Allocate(input.Name, input.MimeType); transfers[key] = new(scope, hash, data, input.Size);
                await SaveAsync().ConfigureAwait(false); return (data, complete: false);
            }).ConfigureAwait(false);
            if (!selected.complete) await EnsureAllocatedAsync(selected.data.Path, admit).ConfigureAwait(false);
            using var file = files.Open(selected.data.Path, false); return new AttachmentTransferStarted(file.Identity().Size, ChunkBytes);
        }).ConfigureAwait(false);
    });
    public Task<AttachmentChunkAccepted> AppendAsync(string scope, string operationId, long offset, string encoded, Func<Task>? admit = null, CancellationToken token = default) => Own(async () =>
    {
        await InitializeAsync().ConfigureAwait(false); var bytes = Decode(encoded, ChunkBytes, "Invalid file chunk.");
        if (bytes.Length is 0 or > ChunkBytes || offset < 0 || offset > StorageCapacity.MaximumSafeInteger - bytes.Length) throw new ApiFault(400, "invalid_attachment", "Invalid file chunk.");
        var key = LegacyJson.Key(scope, operationId);
        return await FileAsync(key, async () =>
        {
            var selected = await SerializeAsync(async () =>
            {
                if (admit is not null) await admit().ConfigureAwait(false);
                var transfer = transfers.GetValueOrDefault(key); var previous = entries.GetValueOrDefault(key);
                if (transfer is null && previous is null || transfer is not null && transfer.Data.ExpiresAt <= Now) throw Unavailable();
                if (transfer?.ExpectedSize is { } expected && offset + bytes.Length > expected) throw Changed();
                return (transfer, previous);
            }).ConfigureAwait(false);
            using var file = files.Open((selected.previous?.Data ?? selected.transfer!.Data).Path, selected.previous is null);
            var length = file.Identity().Size;
            if (offset > length || selected.previous is not null && offset + bytes.Length > length) throw new ApiFault(409, "upload_offset", "Resume this transfer from its confirmed offset.");
            var overlap = (int)Math.Min(length - offset, bytes.Length); var old = await ReadExactAsync(file, overlap, offset, token).ConfigureAwait(false);
            if (!old.AsSpan().SequenceEqual(bytes.AsSpan(0, overlap))) throw Changed();
            return await capacity.WithWriteAsync(bytes.Length - overlap, async () =>
            {
                if (admit is not null) await admit().ConfigureAwait(false);
                if (overlap < bytes.Length) await file.WriteAsync(bytes.AsMemory(overlap), offset + overlap, token).ConfigureAwait(false);
                if (selected.previous is null) file.Flush(); return new AttachmentChunkAccepted(Math.Max(length, offset + bytes.Length));
            }, token).ConfigureAwait(false);
        }).ConfigureAwait(false);
    });
    public Task<UploadedAttachment> CompleteAsync(string scope, string operationId, long size, string digest, Func<Task>? admit = null, CancellationToken token = default) => Own(async () =>
    {
        await InitializeAsync().ConfigureAwait(false); var key = LegacyJson.Key(scope, operationId);
        return await FileAsync(key, async () =>
        {
            var selected = await SerializeAsync(async () =>
            {
                if (admit is not null) await admit().ConfigureAwait(false);
                var previous = entries.GetValueOrDefault(key); var transfer = transfers.GetValueOrDefault(key);
                if (previous is not null) { if (previous.Digest != digest || previous.Data.Size != size) throw Changed("The selected file changed during upload."); await SaveAsync().ConfigureAwait(false); return (previous: previous.Data.Public(), transfer: (AttachmentTransfer?)null, revision: ""); }
                if (transfer is null || transfer.Data.ExpiresAt <= Now) throw Unavailable();
                if (size == 0 || transfer.ExpectedSize is { } expected && expected != size) throw Changed("The selected file changed during upload.");
                return (previous: (UploadedAttachment?)null, transfer, revision: Hash(transfer));
            }).ConfigureAwait(false);
            if (selected.previous is not null) return selected.previous;
            var transfer = selected.transfer!;
            using var file = files.Open(transfer.Data.Path, false); var before = file.Identity();
            if (before.Size != size || !file.MatchesVisibleObject(before)) throw Changed("File verification failed. Select the file again.");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); var buffer = new byte[65536]; long length = 0;
            while (true) { var count = await file.ReadAsync(buffer, length, token).ConfigureAwait(false); if (count == 0) break; length += count; hash.AppendData(buffer.AsSpan(0, count)); if (length > size) throw Changed("File verification failed. Select the file again."); }
            if (length != size || Convert.ToHexStringLower(hash.GetHashAndReset()) != digest) throw Changed("File verification failed. Select the file again.");
            return await MutateAsync(async () =>
            {
                if (!ReferenceEquals(transfers.GetValueOrDefault(key), transfer) || Hash(transfer) != selected.revision) throw Changed("File verification failed. Select the file again.");
                if (transfer.Data.ExpiresAt <= Now) throw Unavailable();
                if (file.Identity() != before || !file.MatchesVisibleObject(before)) throw Changed("File verification failed. Select the file again.");
                if (admit is not null) await admit().ConfigureAwait(false);
                var data = transfer.Data with { Size = length, ExpiresAt = Now + 86400000 };
                entries[key] = new(scope, transfer.Hash, data) { Digest = digest }; transfers.Remove(key); await SaveAsync().ConfigureAwait(false); return data.Public();
            }).ConfigureAwait(false);
        }).ConfigureAwait(false);
    });
    public Task<AttachmentTransferCancelled> CancelAsync(string scope, string operationId, Func<Task>? admit = null) => Own(async () =>
    {
        await InitializeAsync().ConfigureAwait(false); var key = LegacyJson.Key(scope, operationId);
        return await FileAsync(key, async () =>
        {
            await MutateAsync(async () => { if (admit is not null) await admit().ConfigureAwait(false); if (!entries.ContainsKey(key) && transfers.Remove(key, out var transfer)) { Discard(key, transfer.Data.Path); await SaveAsync().ConfigureAwait(false); } return true; }).ConfigureAwait(false);
            await SweepAsync(key).ConfigureAwait(false); return new AttachmentTransferCancelled(true);
        }).ConfigureAwait(false);
    });
}
