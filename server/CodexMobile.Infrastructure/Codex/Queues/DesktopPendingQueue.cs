using System.Text.Json;
using CodexMobile.Core;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Queues;

/// <summary>Read-only, bounded, no-follow view of the original coordinator's per-chat queue. Never writes profile state.</summary>
public sealed class DesktopPendingQueue : IDesktopPendingQueue
{
    public const int MaximumFileBytes = 64 * 1024 * 1024;
    public static DesktopPendingQueue ForProfile(string home) => new(Path.Combine(home, DesktopProfileState.LegacyFile));
    private readonly string file;
    public DesktopPendingQueue(string stateFile)
    {
        file = Path.GetFullPath(stateFile);
        if (Path.GetDirectoryName(file) is null) throw new ArgumentException("A profile state file is required.", nameof(stateFile));
    }
    public async Task<JsonElement> ReadAsync(string id, CancellationToken ct)
    {
        try
        {
            var pending = await DesktopProfileState.ReadAsync(file, queue: true, MaximumFileBytes, ct).ConfigureAwait(false);
            var value = Field(pending, id);
            if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return JsonSerializer.SerializeToElement(Array.Empty<object>());
            Validate(value); return value.Clone();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or ApiFault)
        { throw Unavailable(); }
    }
    internal static void Validate(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > 20 || Bytes(value) > NativeQueueProjection.ContextBytes || value.EnumerateArray().Any(row => Text(Field(row, "id")) is not { Length: <= 128 } || Text(Field(row, "text")) is null || Field(row, "context").ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))) throw Unavailable();
    }
    private static ApiFault Unavailable() => new(503, "queue_state_unavailable", "The current queue could not be read. Refresh before changing it.", true);
}
