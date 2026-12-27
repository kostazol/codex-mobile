using System.Buffers;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Attachments;
using CodexMobile.Infrastructure.Media;
using static CodexMobile.Infrastructure.Codex.UsageProjection;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeStoredContext
{
    private sealed record HistorySnapshot(UploadFileIdentity Identity, IReadOnlyDictionary<string, HistoryTurnSettings?> Settings, long Order);
    private readonly Dictionary<(long Version, string Id, string Path, string Window), HistorySnapshot> historyWindows = [];
    private readonly SemaphoreSlim historyReader = new(1, 1);
    private long historyOrder;

    // One bounded scan for all ten summaries. Remember negative observations as
    // well, but never retain rollout bytes, messages or unrelated turn settings.
    internal async Task<IReadOnlyDictionary<string, HistoryTurnSettings?>?> ReadHistorySettingsAsync(
        string id, JsonElement thread, long version, JsonElement[] turns, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var requested = turns.Select(turn => Text(Field(turn, "id"))).OfType<string>()
            .Where(NativeReadJson.Identifier).GroupBy(value => value, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        if (requested.Count is 0 or > 10) return null;
        await historyReader.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (RolloutPath(id, thread, requireActiveSession: true) is not { } location) return null;
            using var file = StableMediaFile.Open(location.Root, location.Path, requireSingleLink: true);
            var identity = file.UploadIdentity();
            if (identity.Size != file.Length) return null;
            var key = (version, id, location.Path, string.Join('|', requested.Order(StringComparer.Ordinal)));
            if (historyWindows.TryGetValue(key, out var hit) && identity == hit.Identity)
            {
                if (!file.UploadMatchesVisible(identity)) return null;
                historyWindows[key] = hit with { Order = ++historyOrder };
                return hit.Settings;
            }

            if (!await MatchesHeaderAsync(file, id, ct).ConfigureAwait(false)) return null;
            var settings = await ReadHistoryTailAsync(file, requested, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!file.UploadMatchesVisible(identity)) return null;
            if (historyWindows.Count >= 32 && hit is null) historyWindows.Remove(historyWindows.MinBy(pair => pair.Value.Order).Key);
            historyWindows[key] = new(identity, settings, ++historyOrder);
            return settings;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        finally { historyReader.Release(); }
    }

    private static async Task<Dictionary<string, HistoryTurnSettings?>> ReadHistoryTailAsync(
        StableMediaFile file, HashSet<string> requested, CancellationToken ct)
    {
        // Growth alone cannot prove that earlier records are unchanged. Recheck
        // the bounded slice without a large heap allocation on every live poll.
        var length = (int)Math.Min(file.Length, TurnSettingsTailBytes);
        var offset = file.Length - length;
        var buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            var tail = buffer.AsMemory(0, length);
            await FillAsync(file, offset, tail, ct).ConfigureAwait(false);
            return HistorySettings(tail, offset != 0, requested, ct);
        }
        catch (JsonException) { return []; }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    private static Dictionary<string, HistoryTurnSettings?> HistorySettings(
        ReadOnlyMemory<byte> bytes, bool partial, HashSet<string> requested, CancellationToken ct)
    {
        var result = new Dictionary<string, HistoryTurnSettings?>(StringComparer.Ordinal);
        var start = 0;
        while (start < bytes.Length)
        {
            ct.ThrowIfCancellationRequested();
            var remaining = bytes[start..];
            var newline = remaining.Span.IndexOf((byte)'\n');
            if (newline < 0) break;
            var line = remaining[..newline];
            start += newline + 1;
            if (partial) { partial = false; continue; }
            if (line.Span.IndexOf("\"turn_context\""u8) < 0) continue;
            using var document = JsonDocument.Parse(line);
            var record = document.RootElement;
            var payload = Field(record, "payload");
            if (Text(Field(record, "type")) != "turn_context" || Text(Field(payload, "turn_id")) is not { } turnId ||
                !requested.Contains(turnId)) continue;
            var model = ReadSetting(payload, "model");
            var effort = ReadSetting(payload, "effort");
            var tier = ReadSetting(payload, "service_tier");
            if (result.TryGetValue(turnId, out var previous))
            {
                // Never resolve a conflict with the newest record. Disagreement
                // about tier alone does not invalidate a verified model/effort.
                if (previous is null || previous.Model != model || previous.Effort != effort) model = null;
                else if (previous.ServiceTier != tier) tier = null;
            }
            result[turnId] = model is not null && effort is not null ? new(model, effort, tier) : null;
        }
        return result;
    }
}
