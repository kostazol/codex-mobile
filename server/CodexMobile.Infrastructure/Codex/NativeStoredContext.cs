using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Media;
using static CodexMobile.Infrastructure.Codex.UsageProjection;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Bounded reads from the exact local thread's persisted rollout.</summary>
public sealed partial class NativeStoredContext(string profileHome)
{
    private const int HeaderBytes = 32768;
    private const int TailBytes = 1048576;
    // The turn context precedes the reply and its tool output. Keep this
    // wider window exclusive to the turn-settings lookup.
    private const int TurnSettingsTailBytes = 8 * TailBytes;
    private readonly string[] sessionDirectories = [Path.GetFullPath(Path.Combine(profileHome, "sessions")), Path.GetFullPath(Path.Combine(profileHome, "archived_sessions"))];

    internal Task<ContextMeasurement?> ReadAsync(string id, JsonElement thread, CancellationToken ct) =>
        ReadRolloutAsync(id, thread, Latest, ct);

    internal Task<string?> ReadUserInputAnswerAsync(string id, JsonElement thread, string turnId, string itemId,
        JsonElement question, CancellationToken ct) => ReadRolloutAsync(id, thread,
            (tail, partial) => UserInputAnswer(tail, partial, turnId, itemId, question), ct);

    internal async Task<ComposerPredictionSettings?> ReadTurnSettingsAsync(string id, JsonElement thread, string turnId, CancellationToken ct)
    {
        try
        {
            return await ReadRolloutAsync(id, thread, (tail, partial) => TurnSettings(tail, partial, turnId), ct,
                TurnSettingsTailBytes, requireActiveSession: true).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    private (string Root, string Path)? RolloutPath(string id, JsonElement thread, bool requireActiveSession)
    {
        var nativePath = Text(Field(thread, "path"));
        // App Server can report a canonical Windows drive path with its
        // extended-length prefix. Validate only the equivalent local path.
        if (OperatingSystem.IsWindows() && nativePath is { Length: > 7 } &&
            nativePath.StartsWith(@"\\?\", StringComparison.Ordinal) &&
            char.IsAsciiLetter(nativePath[4]) && nativePath[5] == ':' && nativePath[6] == '\\')
            nativePath = nativePath[4..];
        if (Text(Field(thread, "id")) != id || nativePath is null || !HistoricalMediaReader.SafeLocalPath(nativePath) || !Path.IsPathFullyQualified(nativePath)) return null;
        var path = Path.GetFullPath(nativePath);
        var filename = Path.GetFileName(path);
        if (!MatchesRolloutFilename(filename, id)) return null;
        var root = sessionDirectories.FirstOrDefault(directory => HistoricalMediaReader.Inside(directory, path));
        if (root is null || requireActiveSession && root != sessionDirectories[0]) return null;
        return (root, path);
    }

    private static bool MatchesRolloutFilename(string filename, string id)
    {
        const string extension = ".jsonl";
        if (!filename.StartsWith("rollout-", StringComparison.Ordinal) || !filename.EndsWith(extension, StringComparison.Ordinal)) return false;
        var stem = filename.AsSpan(0, filename.Length - extension.Length);
        var threadSuffix = "-" + id;
        if (stem.EndsWith(threadSuffix, StringComparison.Ordinal)) return true;

        // A resumed native session names its rollout with a second identifier.
        // The caller still verifies the exact thread ID in the rollout header.
        var separator = stem.LastIndexOf('_');
        return separator >= 0 && stem.Length - separator == 37 &&
            stem[..separator].EndsWith(threadSuffix, StringComparison.Ordinal) &&
            Guid.TryParseExact(stem[(separator + 1)..], "D", out _);
    }

    private static async Task<bool> MatchesHeaderAsync(StableMediaFile file, string id, CancellationToken ct)
    {
        var head = await ReadAtAsync(file, 0, HeaderBytes, ct).ConfigureAwait(false);
        var newline = head.AsSpan().IndexOf((byte)'\n');
        if (newline < 0) return false;
        using var header = JsonDocument.Parse(head.AsMemory(0, newline));
        return Text(Field(header.RootElement, "type")) == "session_meta" && Text(Field(Field(header.RootElement, "payload"), "id")) == id;
    }

    private async Task<T?> ReadRolloutAsync<T>(string id, JsonElement thread, Func<byte[], bool, T?> project,
        CancellationToken ct, int tailBytes = TailBytes, bool requireActiveSession = false) where T : class
    {
        if (RolloutPath(id, thread, requireActiveSession) is not { } location) return null;
        using var file = StableMediaFile.Open(location.Root, location.Path);
        if (!await MatchesHeaderAsync(file, id, ct).ConfigureAwait(false)) return null;
        var offset = Math.Max(0, file.Length - tailBytes);
        var tail = await ReadAtAsync(file, offset, tailBytes, ct).ConfigureAwait(false);
        var result = project(tail, offset != 0);
        file.RequireUnchanged();
        return result;
    }

    private static ComposerPredictionSettings? TurnSettings(byte[] bytes, bool partial, string turnId)
    {
        ComposerPredictionSettings? settings = null;
        var start = 0;
        while (start < bytes.Length)
        {
            var remaining = bytes.AsMemory(start);
            var newline = remaining.Span.IndexOf((byte)'\n');
            if (newline < 0) break;
            var line = remaining[..newline];
            start += newline + 1;
            if (partial) { partial = false; continue; }
            if (line.Span.IndexOf("\"turn_context\""u8) < 0) continue;
            using var document = JsonDocument.Parse(line);
            var record = document.RootElement;
            var payload = Field(record, "payload");
            if (Text(Field(record, "type")) != "turn_context" || Text(Field(payload, "turn_id")) != turnId) continue;
            var model = ReadSetting(payload, "model");
            var effort = ReadSetting(payload, "effort");
            if (model is null || effort is null) return null;
            var observed = new ComposerPredictionSettings(model, effort);
            if (settings is not null && settings != observed) return null;
            settings = observed;
        }
        return settings;
    }

    private static string? ReadSetting(JsonElement payload, string key)
    {
        var value = Text(Field(payload, key));
        return value is { Length: > 0 and <= 200 } &&
            value.EnumerateRunes().All(rune => rune != Rune.ReplacementChar && !Rune.IsControl(rune) && !Rune.IsWhiteSpace(rune))
            ? value : null;
    }

    private static string? UserInputAnswer(byte[] bytes, bool partial, string turnId, string itemId, JsonElement question)
    {
        var start = 0;
        var activeTurn = false;
        string? direct = null;
        string? verified = null;
        while (start < bytes.Length)
        {
            var remaining = bytes.AsMemory(start);
            var newline = remaining.Span.IndexOf((byte)'\n');
            if (newline < 0) break;
            var line = remaining[..newline];
            start += newline + 1;
            if (partial) { partial = false; continue; }
            if (line.Span.IndexOf("\"task_started\""u8) < 0 && line.Span.IndexOf("\"function_call_output\""u8) < 0 &&
                line.Span.IndexOf("\"thread_rolled_back\""u8) < 0 && line.Span.IndexOf("\"verified_answer\""u8) < 0) continue;
            using var document = JsonDocument.Parse(line);
            var kind = Text(Field(document.RootElement, "type"));
            var payload = Field(document.RootElement, "payload");
            var itemKind = Text(Field(payload, "type"));
            if (kind == "event_msg" && itemKind == "thread_rolled_back") return null;
            if (kind == "event_msg" && itemKind == "task_started") activeTurn = Text(Field(payload, "turn_id")) == turnId;
            if (Text(Field(payload, "call_id")) != itemId) continue;
            if (kind == "retained_context" && itemKind == "verified_answer" && Text(Field(payload, "turn_id")) == turnId)
            {
                if (verified is not null || VerifiedUserInputAnswer(payload, question) is not { } selected) return null;
                verified = selected;
            }
            if (activeTurn && kind == "response_item" && itemKind == "function_call_output")
            {
                if (direct is not null || DirectUserInputAnswer(payload, question) is not { } selected) return null;
                direct = selected;
            }
        }
        if (direct is not null && verified is not null && direct != verified) return null;
        return verified ?? direct;
    }

    private static string? VerifiedUserInputAnswer(JsonElement payload, JsonElement question)
    {
        var stored = Field(payload, "questions");
        if (stored.ValueKind != JsonValueKind.Array || stored.GetArrayLength() != 1 ||
            Text(Field(stored[0], "answer")) is not { Length: > 0 and <= 4000 } selected) return null;

        // App Server retains the original prompt with the answered option and
        // its description. A typed answer outside the choices has no suffix.
        var option = Field(question, "options").EnumerateArray()
            .FirstOrDefault(candidate => Text(Field(candidate, "label")) == selected);
        if (Text(Field(question, "question")) is not { } prompt) return null;
        if (option.ValueKind == JsonValueKind.Object)
            prompt += $"\n{selected}: {Text(Field(option, "description"))}";
        return Text(Field(stored[0], "question")) == prompt ? selected : null;
    }

    private static string? DirectUserInputAnswer(JsonElement payload, JsonElement question)
    {
        if (Text(Field(payload, "output")) is not { Length: > 0 and <= 32768 } output ||
            Text(Field(question, "id")) is not { } questionId) return null;
        using var value = JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = 8 });
        var choices = Field(Field(Field(value.RootElement, "answers"), questionId), "answers");
        return choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() == 1 &&
            Text(choices[0]) is { Length: > 0 and <= 4000 } selected ? selected : null;
    }

    private static async Task<byte[]> ReadAtAsync(StableMediaFile file, long start, int maximum, CancellationToken ct)
    {
        var bytes = new byte[(int)Math.Min(file.Length - start, maximum)];
        await FillAsync(file, start, bytes, ct).ConfigureAwait(false);
        return bytes;
    }

    private static async Task FillAsync(StableMediaFile file, long start, Memory<byte> bytes, CancellationToken ct)
    {
        var read = 0;
        while (read < bytes.Length)
        {
            var count = await file.ReadAtAsync(bytes[read..], start + read, ct).ConfigureAwait(false);
            if (count == 0) throw new IOException("Stored context changed while reading.");
            read += count;
        }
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
