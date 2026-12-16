using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Commands;

internal interface IReceipt
{
    string Hash { get; }
    CommandResult Result { get; }
}

/// <summary>Only committed, unchanged rows can leave the hot snapshot. The owning journal serializes all access.</summary>
internal sealed class ReceiptStore<T>(IPrivateDocuments documents, IReceiptArchive archive, string name, Func<ApiFault> unavailable) where T : class, IReceipt
{
    private OrderedDictionary<string, T> rows = new(StringComparer.Ordinal);
    private Dictionary<string, JsonElement> extras = new(StringComparer.Ordinal);
    private bool loaded, archived;
    private const int MaximumSnapshotBytes = 16 * 1024 * 1024;
    public T Hot(string key) => rows[key];
    public bool ContainsHot(string key) => rows.ContainsKey(key);
    public static bool Digest(string value) => value.Length == 24 && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (loaded) return;
        try
        {
            var bytes = await documents.ReadAsync(name + ".json", MaximumSnapshotBytes, cancellationToken).ConfigureAwait(false);
            var next = new OrderedDictionary<string, T>(StringComparer.Ordinal);
            var other = new Dictionary<string, JsonElement>(StringComparer.Ordinal); var requiresArchive = false;
            if (bytes is not null)
            {
                using var document = JsonDocument.Parse(bytes);
                var data = document.RootElement; var schema = data.GetProperty("schema").GetInt32();
                if (schema != 1 && !(schema == 2 && data.GetProperty("archive").GetInt32() == 1)) throw new InvalidDataException("Unsupported receipt schema.");
                requiresArchive = schema == 2;
                foreach (var row in data.GetProperty("rows").EnumerateObject())
                {
                    if (!Digest(row.Name)) throw new InvalidDataException("Invalid receipt identity.");
                    next.Add(row.Name, Decode(row.Value));
                }
                foreach (var field in data.EnumerateObject()) if (field.Name is not ("schema" or "archive" or "rows")) other[field.Name] = field.Value.Clone();
            }
            if (requiresArchive) await archive.VerifyAsync(cancellationToken).ConfigureAwait(false);
            rows = next; extras = other; archived = requiresArchive; loaded = true;
        }
        catch (OperationCanceledException) { throw; }
        catch { throw unavailable(); }
    }
    private static T Decode(JsonElement value)
    {
        var result = value.GetProperty("result");
        var action = result.GetProperty("action").GetString();
        var originalEditAction = action == "edit_message" && typeof(T) == typeof(CommandOutcome);
        if (result.GetProperty("status").ValueKind != JsonValueKind.String || result.GetProperty("status").GetString() is not ("accepted" or "uncertain")
            || (!originalEditAction && action is not ("send" or "steer" or "stop" or "answer" or "queue" or "settings" or "create" or "branch" or "retry_turn")))
            throw new InvalidDataException("Invalid receipt result.");
        var row = value.Deserialize<T>(ApiJson.Wire) ?? throw new InvalidDataException("Missing receipt.");
        if (!Digest(row.Hash) || string.IsNullOrEmpty(row.Result.OperationId)) throw new InvalidDataException("Invalid receipt.");
        // Preserve the receipt and use the rollback-compatible action on the next normal snapshot.
        if (row is CommandOutcome edit && originalEditAction)
            return (T)(IReceipt)(edit with { Result = edit.Result with { Action = CommandAction.Settings } });
        return row;
    }
    public async Task<T?> LookupAsync(string key, CancellationToken cancellationToken = default)
    {
        if (rows.TryGetValue(key, out var row)) return row;
        if (!archived) return default;
        try
        {
            var value = await archive.GetAsync(key, cancellationToken).ConfigureAwait(false);
            return value is null ? default : Decode(value.Value);
        }
        catch (OperationCanceledException) { throw; }
        catch { throw unavailable(); }
    }
    public async Task CommitAsync(string key, T row, Func<string, bool> protectedRow)
    {
        var next = new OrderedDictionary<string, T>(rows, StringComparer.Ordinal) { [key] = row };
        var cold = rows.Keys.Where(candidate => candidate != key && !protectedRow(candidate)).Take(Math.Max(0, next.Count - 256)).ToArray();
        var useArchive = archived;
        if (cold.Length > 0)
        {
            var batch = cold.ToDictionary(candidate => candidate, candidate => JsonSerializer.SerializeToElement(next[candidate], ApiJson.Wire), StringComparer.Ordinal);
            await archive.PutAsync(batch, archived).ConfigureAwait(false); useArchive = true;
            foreach (var candidate in cold) next.Remove(candidate);
        }
        var snapshot = new Dictionary<string, object?>(StringComparer.Ordinal) { ["schema"] = useArchive ? 2 : 1 };
        if (useArchive) snapshot["archive"] = 1;
        snapshot["rows"] = next;
        foreach (var extra in extras) snapshot[extra.Key] = extra.Value;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, ApiJson.Wire);
        if (bytes.Length > MaximumSnapshotBytes) throw new IOException("Receipt snapshot exceeded its bounded hot-state budget.");
        await documents.WriteAsync(name + ".json", bytes).ConfigureAwait(false);
        // No volatile outcome enters this view until publication acknowledges.
        rows = next; archived = useArchive;
    }
    public static CommandResult CopyResult(CommandResult value) => JsonSerializer.Deserialize<CommandResult>(JsonSerializer.SerializeToUtf8Bytes(value, ApiJson.Wire), ApiJson.Wire)!;
    public static T Snapshot(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value, ApiJson.Wire), ApiJson.Wire)!;
}
