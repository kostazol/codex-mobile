using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodexMobile.Contracts;
using Microsoft.Data.Sqlite;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeStoredContext
{
    // This evidence describes a sampling attempt. Never use it to initialise
    // current composer settings or to grant a command authority.
    private async Task<IReadOnlyDictionary<string, HistoryTurnSettings?>> ObserveSamplingTiersAsync(
        string id, HistorySnapshot rollout, CancellationToken ct)
    {
        var candidates = rollout.Settings.Where(pair => pair.Value is { ServiceTier: null } &&
            !rollout.RecordedTiers.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value!, StringComparer.Ordinal);
        if (candidates.Count == 0) return rollout.Settings;
        var root = Path.GetDirectoryName(sessionDirectories[0])!;
        var path = Path.Combine(root, "logs_2.sqlite");
        if (!File.Exists(path)) return rollout.Settings;
        try
        {
            return await ProfileSqliteReader.ReadAsync(root, path, command =>
            {
                var start = Stopwatch.GetTimestamp();
                command.CommandText = "SELECT 1 FROM pragma_table_list() WHERE schema='main' AND type='table' AND name='logs' LIMIT 1";
                if (command.ExecuteScalar() is not 1L) return rollout.Settings;
                // Require the native chronological index. A schema without this
                // index must not silently turn a foreground refresh into a scan.
                command.CommandText = """
                    SELECT CASE WHEN typeof(feedback_log_body) = 'text' AND length(CAST(feedback_log_body AS BLOB)) <= 32768
                                THEN feedback_log_body END
                    FROM main.logs INDEXED BY idx_logs_thread_id_ts
                    WHERE thread_id = $id COLLATE BINARY AND target = 'feedback_tags' COLLATE BINARY
                    ORDER BY ts DESC, ts_nanos DESC, id DESC
                    LIMIT 96
                    """;
                command.Parameters.AddWithValue("$id", id);
                Dictionary<string, HistoryTurnSettings?>? result = null;
                using (var rows = command.ExecuteReader())
                {
                    while (candidates.Count > 0 && rows.Read())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (Stopwatch.GetElapsedTime(start).TotalMilliseconds > 100) return rollout.Settings;
                        if (rows.IsDBNull(0)) continue;
                        var observation = SamplingTier(rows.GetString(0), id, candidates);
                        if (observation is not { } found || !candidates.Remove(found.Turn, out var settings)) continue;
                        if (found.Tier is null) continue;
                        result ??= new(rollout.Settings, StringComparer.Ordinal);
                        result[found.Turn] = settings with { ServiceTier = found.Tier };
                    }
                }
                return result ?? rollout.Settings;
            }, ct, budgetMs: 100, instructionLimit: 50_000).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is SqliteException or IOException or UnauthorizedAccessException or
            NotSupportedException or ArgumentException or FormatException or OverflowException or DllNotFoundException or
            RegexMatchTimeoutException or InvalidOperationException)
        {
            ct.ThrowIfCancellationRequested();
            return rollout.Settings;
        }
    }

    // Rust tracing formats successive spans as name{key=value ...}: and
    // appends the event fields after the final colon. Consume quoted values
    // whole so text inside an unrelated field cannot supply a turn identity.
    [GeneratedRegex("""(?:"(?:\\.|[^"\\])*")|(?:^|[ {])(?<key>turn\.id|turn_id|thread_id|conversation\.id|codex\.op|model)=(?<value>"(?:\\.|[^"\\])*"|[^\s{}"]*)""",
        RegexOptions.CultureInvariant, 50)]
    private static partial Regex SamplingFields();

    private static (string Turn, string? Tier)? SamplingTier(string body, string thread,
        IReadOnlyDictionary<string, HistoryTurnSettings> candidates)
    {
        const string tags = " tags_json=";
        var index = body.IndexOf(tags, StringComparison.Ordinal);
        if (index is <= 0 or > 8192) return null;
        var prefix = body[..index];
        var eventStart = prefix.LastIndexOf("}: model=", StringComparison.Ordinal);
        if (eventStart < 0) return null;
        string? turn = null, model = null;
        bool operation = false, threadSeen = false, turnSpan = false, request = false, eventModel = false;
        foreach (Match match in SamplingFields().Matches(prefix))
        {
            if (!match.Groups["key"].Success) continue;
            var end = match.Index + match.Length;
            if (end < prefix.Length && prefix[end] is not (' ' or '}')) return null;
            var value = match.Groups["value"].Value;
            if (value.StartsWith('"')) value = value[1..^1];
            switch (match.Groups["key"].Value)
            {
                case "thread_id":
                case "conversation.id":
                    if (value != thread) return null;
                    threadSeen = true;
                    break;
                case "codex.op":
                    if (value != "turn_input") return null;
                    operation = true;
                    break;
                case "turn.id":
                case "turn_id":
                    if (turn is not null && turn != value) return null;
                    turn = value;
                    if (match.Groups["key"].Value == "turn.id") turnSpan = true;
                    else request = true;
                    break;
                case "model":
                    if (model is not null && model != value) return null;
                    model = value;
                    if (match.Index == eventStart + 2) eventModel = true;
                    break;
            }
        }
        if (!threadSeen || !turnSpan || !request || !operation || !eventModel || turn is null ||
            !candidates.TryGetValue(turn, out var settings) || settings.Model != model) return null;
        try
        {
            using var document = JsonDocument.Parse(body.AsMemory(index + tags.Length),
                new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
            var fields = document.RootElement;
            if (fields.ValueKind != JsonValueKind.Object || !fields.TryGetProperty("service_tier", out var tier)) return (turn, null);
            // An unset value on the newest attempt must not resurrect an older choice.
            return (turn, tier.ValueKind == JsonValueKind.String && tier.GetString() is
                "default" or "priority" or "fast" or "flex" or "ultrafast" ? tier.GetString() : null);
        }
        catch (JsonException) { return (turn, null); }
    }
}
