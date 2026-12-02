using System.Text.Json;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Media;
using static CodexMobile.Infrastructure.Codex.UsageProjection;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Last measured token occupancy from the exact local thread's persisted rollout.</summary>
public sealed class NativeStoredContext(string profileHome)
{
    private const int HeaderBytes = 32768;
    private const int TailBytes = 1048576;
    private readonly string[] sessionDirectories = [Path.GetFullPath(Path.Combine(profileHome, "sessions")), Path.GetFullPath(Path.Combine(profileHome, "archived_sessions"))];

    internal Task<ContextMeasurement?> ReadAsync(string id, JsonElement thread, CancellationToken ct) =>
        ReadRolloutAsync(id, thread, Latest, ct);

    internal Task<string?> ReadUserInputAnswerAsync(string id, JsonElement thread, string turnId, string itemId,
        string questionId, CancellationToken ct) => ReadRolloutAsync(id, thread,
            (tail, partial) => UserInputAnswer(tail, partial, turnId, itemId, questionId), ct);

    private async Task<T?> ReadRolloutAsync<T>(string id, JsonElement thread, Func<byte[], bool, T?> project,
        CancellationToken ct) where T : class
    {
        var nativePath = Text(Field(thread, "path"));
        if (Text(Field(thread, "id")) != id || nativePath is null || !HistoricalMediaReader.SafeLocalPath(nativePath) || !Path.IsPathFullyQualified(nativePath)) return null;
        var path = Path.GetFullPath(nativePath);
        var filename = Path.GetFileName(path);
        if (!filename.StartsWith("rollout-", StringComparison.Ordinal) || !filename.EndsWith("-" + id + ".jsonl", StringComparison.Ordinal)) return null;
        var root = sessionDirectories.FirstOrDefault(directory => HistoricalMediaReader.Inside(directory, path));
        if (root is null) return null;

        using var file = StableMediaFile.Open(root, path);
        var head = await ReadAtAsync(file, 0, HeaderBytes, ct).ConfigureAwait(false);
        var newline = head.AsSpan().IndexOf((byte)'\n');
        if (newline < 0) return null;
        using var header = JsonDocument.Parse(head.AsMemory(0, newline));
        if (Text(Field(header.RootElement, "type")) != "session_meta" || Text(Field(Field(header.RootElement, "payload"), "id")) != id) return null;

        var offset = Math.Max(0, file.Length - TailBytes);
        var tail = await ReadAtAsync(file, offset, TailBytes, ct).ConfigureAwait(false);
        var result = project(tail, offset != 0);
        file.RequireUnchanged();
        return result;
    }

    private static string? UserInputAnswer(byte[] bytes, bool partial, string turnId, string itemId, string questionId)
    {
        var start = 0;
        var activeTurn = false;
        string? answer = null;
        while (start < bytes.Length)
        {
            var remaining = bytes.AsMemory(start);
            var newline = remaining.Span.IndexOf((byte)'\n');
            if (newline < 0) break;
            var line = remaining[..newline];
            start += newline + 1;
            if (partial) { partial = false; continue; }
            if (line.Span.IndexOf("\"task_started\""u8) < 0 && line.Span.IndexOf("\"function_call_output\""u8) < 0 &&
                line.Span.IndexOf("\"thread_rolled_back\""u8) < 0) continue;
            using var document = JsonDocument.Parse(line);
            var kind = Text(Field(document.RootElement, "type"));
            var payload = Field(document.RootElement, "payload");
            var itemKind = Text(Field(payload, "type"));
            if (kind == "event_msg" && itemKind == "thread_rolled_back") return null;
            if (kind == "event_msg" && itemKind == "task_started") activeTurn = Text(Field(payload, "turn_id")) == turnId;
            if (!activeTurn || kind != "response_item" || itemKind != "function_call_output" ||
                Text(Field(payload, "call_id")) != itemId) continue;
            if (answer is not null || Text(Field(payload, "output")) is not { Length: > 0 and <= 32768 } output) return null;
            using var value = JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = 8 });
            var choices = Field(Field(Field(value.RootElement, "answers"), questionId), "answers");
            if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() != 1 ||
                Text(choices[0]) is not { Length: > 0 and <= 4000 } selected) return null;
            answer = selected;
        }
        return answer;
    }

    private static async Task<byte[]> ReadAtAsync(StableMediaFile file, long start, int maximum, CancellationToken ct)
    {
        var bytes = new byte[(int)Math.Min(file.Length - start, maximum)];
        var read = 0;
        while (read < bytes.Length)
        {
            var count = await file.ReadAtAsync(bytes.AsMemory(read), start + read, ct).ConfigureAwait(false);
            if (count == 0) throw new IOException("Stored context changed while reading.");
            read += count;
        }
        return bytes;
    }

    private static ContextMeasurement? Latest(byte[] bytes, bool startsMidFile)
    {
        var begin = startsMidFile ? bytes.AsSpan().IndexOf((byte)'\n') + 1 : 0;
        var end = bytes.AsSpan().LastIndexOf((byte)'\n');
        while (end > begin)
        {
            var start = bytes.AsSpan(begin, end - begin).LastIndexOf((byte)'\n') + begin + 1;
            var line = bytes.AsMemory(start, end - start);
            end = start - 1;
            // Filter unrelated text and tool records before parsing JSON. All
            // candidate markers are then verified on their schema positions.
            if (line.Span.IndexOf("\"token_count\""u8) < 0 && line.Span.IndexOf("\"compacted\""u8) < 0
                && line.Span.IndexOf("\"thread_rolled_back\""u8) < 0) continue;
            using var document = JsonDocument.Parse(line);
            var record = document.RootElement;
            var kind = Text(Field(record, "type"));
            if (kind == "compacted") return null;
            if (kind != "event_msg") continue;
            var payload = Field(record, "payload");
            var eventKind = Text(Field(payload, "type"));
            if (eventKind == "thread_rolled_back") return null;
            if (eventKind != "token_count") continue;
            var info = Field(payload, "info");
            // Codex also writes quota-only notices with explicit null info.
            if (info.ValueKind == JsonValueKind.Null) continue;
            var window = Counter(Field(info, "model_context_window"));
            var used = Counter(Field(Field(info, "last_token_usage"), "total_tokens"));
            var timestamp = Field(record, "timestamp");
            return window is > 0 && used is not null && timestamp.ValueKind == JsonValueKind.String && timestamp.TryGetDateTimeOffset(out var at)
                && at.ToUnixTimeMilliseconds() > 0 ? new(window, used, at.ToUnixTimeMilliseconds()) : null;
        }
        return null;
    }
}
