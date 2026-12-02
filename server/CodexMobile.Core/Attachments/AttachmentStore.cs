using System.Text.Json;
using System.Text.RegularExpressions;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Attachments;

public sealed partial class AttachmentStore(IPrivateDocuments documents, IAttachmentFiles files, StorageCapacity capacity, TimeProvider? time = null, Func<string>? uuid = null, int? maximumMetadataBytes = null) : IAsyncDisposable, IObservedAttachmentRetention
{
    public const int ChunkBytes = 512 * 1024;
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly Func<string> newId = uuid ?? (() => Guid.NewGuid().ToString());
    private readonly int? metadataBudget = maximumMetadataBytes is null or >= 1024 ? maximumMetadataBytes : throw new ArgumentOutOfRangeException(nameof(maximumMetadataBytes));
    private readonly SemaphoreSlim gate = new(1);
    private readonly SemaphoreSlim initialization = new(1);
    private readonly object lifecycle = new();
    private readonly Dictionary<string, Task> fileGates = new(StringComparer.Ordinal);
    private readonly HashSet<Task> active = [];
    private readonly HashSet<string> retentionPending = new(StringComparer.Ordinal);
    private Dictionary<string, AttachmentEntry> entries = new(StringComparer.Ordinal);
    private Dictionary<string, AttachmentTransfer> transfers = new(StringComparer.Ordinal);
    private Dictionary<string, AttachmentGarbage> garbage = new(StringComparer.Ordinal);
    private bool ready, closing;
    private Task? disposal;
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    private static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value, AttachmentStateJson.Options), AttachmentStateJson.Options)!;
    private static string Hash<T>(T value) => LegacyJson.Revision(JsonSerializer.SerializeToElement(value, AttachmentStateJson.Options));
    private static bool Match(string value, string pattern) => Regex.IsMatch(value, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static ApiFault Unavailable() => new(404, "upload_unavailable", "This file transfer expired. Select the file again.");
    private static ApiFault Changed(string message = "The selected file changed during upload. Select it again.") => new(409, "upload_changed", message);
    private async Task InitializeAsync()
    {
        await initialization.WaitAsync().ConfigureAwait(false);
        try
        {
            if (ready) return;
            await files.InitializeAsync().ConfigureAwait(false);
            AttachmentState? state;
            if (metadataBudget is { } budget)
            {
                var bytes = await documents.ReadAsync("uploads.json", budget).ConfigureAwait(false);
                state = bytes is null ? null : JsonSerializer.Deserialize<AttachmentState>(bytes, AttachmentStateJson.Options) ?? throw new InvalidDataException();
            }
            else state = await documents.ReadStreamAsync("uploads.json", async (stream, ct) => await JsonSerializer.DeserializeAsync<AttachmentState>(stream, AttachmentStateJson.Options, ct).ConfigureAwait(false) ?? throw new InvalidDataException()).ConfigureAwait(false);
            if (state is not null)
            {
                if (state.Schema != 1 && !(state.Schema == 2 && state.MaintenanceVersion == 1)) throw new InvalidDataException();
                if (state.Entries is null || state.Entries.Values.Any(entry => entry is null || entry.Data is null || entry.Pins is { Count: > 32 } || entry.Pins?.Any(pin => pin is null || pin.ThreadId is null || pin.ClientUserMessageId is null || pin.Token is null || pin.Origin is not null && !ValidOrigin(pin.Origin)) == true)) throw new InvalidDataException();
                var loadedTransfers = state.Transfers ?? new(StringComparer.Ordinal); var loadedGarbage = state.Garbage ?? new(StringComparer.Ordinal);
                if (loadedTransfers.Values.Any(value => value is null || value.Data is null) || loadedGarbage.Values.Any(value => value is null || value.Key is null || value.Path is null)) throw new InvalidDataException();
                entries = state.Entries; transfers = loadedTransfers; garbage = loadedGarbage;
                if (state.RetentionVersion != 1) { foreach (var entry in entries.Values) entry.MigrationGraceUntil = Now + 86400000; await SaveAsync().ConfigureAwait(false); }
            }
            ready = true;
        }
        catch (AttachmentStorageException) { throw; }
        catch { throw new AttachmentStorageException(); }
        finally { initialization.Release(); }
    }
    private async Task SaveAsync()
    {
        var pending = retentionPending.ToArray();
        foreach (var entry in entries.Values) if (retentionPending.Contains(entry.Data.Id)) entry.Retained = true;
        var state = new AttachmentState(2, entries) { MaintenanceVersion = 1, RetentionVersion = 1, Transfers = transfers, Garbage = garbage };
        try
        {
            if (metadataBudget is { } budget)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(state, AttachmentStateJson.Options);
                if (bytes.Length > budget) throw new InvalidDataException("Attachment metadata exceeds its restart-safe budget; preserve the current document for maintenance.");
                await documents.WriteAsync("uploads.json", bytes).ConfigureAwait(false);
            }
            else await documents.WriteStreamAsync("uploads.json", (stream, ct) => JsonSerializer.SerializeAsync(stream, state, AttachmentStateJson.Options, ct)).ConfigureAwait(false);
        }
        catch (AttachmentStorageException) { throw; }
        catch { throw new AttachmentStorageException(); }
        foreach (var id in pending) retentionPending.Remove(id);
    }
    private async Task<T> SerializeAsync<T>(Func<Task<T>> work)
    { await gate.WaitAsync().ConfigureAwait(false); try { return await work().ConfigureAwait(false); } finally { gate.Release(); } }
    private Task<T> MutateAsync<T>(Func<Task<T>> work) => SerializeAsync(async () =>
    {
        var previousEntries = entries; var previousTransfers = transfers; var previousGarbage = garbage;
        entries = Copy(entries); transfers = new(transfers, StringComparer.Ordinal); garbage = new(garbage, StringComparer.Ordinal);
        try { return await work().ConfigureAwait(false); }
        catch { entries = previousEntries; transfers = previousTransfers; garbage = previousGarbage; throw; }
    });
    private Task<T> Own<T>(Func<Task<T>> work)
    {
        lock (lifecycle)
        {
            ObjectDisposedException.ThrowIf(closing, this);
            Task<T>? task = null; task = RunAsync(); active.Add(task); return task;
            async Task<T> RunAsync()
            {
                await Task.Yield();
                try { return await work().ConfigureAwait(false); }
                finally { lock (lifecycle) active.Remove(task!); }
            }
        }
    }
    private Task<T> FileAsync<T>(string key, Func<Task<T>> work)
    {
        lock (lifecycle)
        {
            var previous = fileGates.GetValueOrDefault(key) ?? Task.CompletedTask;
            Task<T>? task = null; task = RunAsync(); fileGates[key] = task; return task;
            async Task<T> RunAsync()
            {
                await Task.Yield(); try { await previous.ConfigureAwait(false); } catch { }
                try { return await work().ConfigureAwait(false); }
                finally { lock (lifecycle) if (fileGates.GetValueOrDefault(key) == task) fileGates.Remove(key); }
            }
        }
    }
    private bool Busy(string key) { lock (lifecycle) return fileGates.ContainsKey(key); }
    private bool Expired(AttachmentEntry entry) => entry.Data.ExpiresAt <= Now && entry.Pins is not { Count: > 0 } && entry.Retained != true && !retentionPending.Contains(entry.Data.Id) && (entry.MigrationGraceUntil ?? 0) <= Now;
    private void Discard(string key, string path) { files.AssertOwnedPath(path); garbage[Hash(new { key, file = path })] = new(key, path); }
    private bool Prune(string? owned = null)
    {
        var removed = false;
        foreach (var (key, transfer) in transfers.ToArray()) if (transfer.Data.ExpiresAt <= Now && (!Busy(key) || key == owned)) { if (!entries.ContainsKey(key)) Discard(key, transfer.Data.Path); transfers.Remove(key); removed = true; }
        foreach (var (key, entry) in entries.ToArray()) if (Expired(entry) && (!Busy(key) || key == owned)) { Discard(key, entry.Data.Path); entries.Remove(key); removed = true; }
        return removed;
    }
    private async Task SweepAsync(string? owned = null)
    {
        var rows = await SerializeAsync(() => Task.FromResult(garbage.Take(64).ToArray())).ConfigureAwait(false);
        foreach (var (id, row) in rows)
        {
            if (Busy(row.Key) && row.Key != owned) continue;
            async Task<bool> Work()
            {
                var eligible = await SerializeAsync(() => Task.FromResult(garbage.GetValueOrDefault(id)?.Path == row.Path && !entries.Values.Any(value => value.Data.Path == row.Path) && !transfers.Values.Any(value => value.Data.Path == row.Path))).ConfigureAwait(false);
                if (!eligible) return false;
                files.AssertOwnedPath(row.Path); await files.RemoveAsync(row.Path).ConfigureAwait(false);
                return await MutateAsync(async () => { garbage.Remove(id); await SaveAsync().ConfigureAwait(false); return true; }).ConfigureAwait(false);
            }
            if (row.Key == owned) await Work().ConfigureAwait(false); else await FileAsync(row.Key, Work).ConfigureAwait(false);
        }
    }
    private async Task ExpireCoreAsync()
    {
        await InitializeAsync().ConfigureAwait(false);
        await MutateAsync(async () => { if (Prune() || retentionPending.Count > 0) await SaveAsync().ConfigureAwait(false); return true; }).ConfigureAwait(false);
        await SweepAsync().ConfigureAwait(false);
    }
    public Task ExpireAsync() => Own(async () => { await ExpireCoreAsync().ConfigureAwait(false); return true; });
    public Task<ResolvedUpload[]> ResolveAsync(string scope, string[] ids) => Own(async () =>
    {
        await ExpireCoreAsync().ConfigureAwait(false);
        return await SerializeAsync(() => Task.FromResult(ids.Select(id =>
        {
            var data = entries.Values.FirstOrDefault(entry => entry.Scope == scope && entry.Data.Id == id)?.Data ?? throw new ApiFault(404, "attachment_unavailable", "An attachment expired or belongs to another device. Select it again.");
            return new ResolvedUpload(data.Public(), data.Path);
        }).ToArray())).ConfigureAwait(false);
    });
    public ValueTask DisposeAsync()
    {
        lock (lifecycle) { closing = true; return new(disposal ??= DrainAsync(active.ToArray())); }
        static async Task DrainAsync(Task[] tasks) { try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { } }
    }
}
