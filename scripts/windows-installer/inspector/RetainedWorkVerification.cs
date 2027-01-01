using System.Text.Json;

internal static class RetainedWorkVerification
{
    private static readonly string[] SourceKinds =
    [
        "cli", "vscode", "exec", "appServer", "subAgent", "subAgentReview", "subAgentCompact",
        "subAgentThreadSpawn", "subAgentOther", "unknown"
    ];

    internal static async Task VerifyAsync(Func<string, object, Task<JsonDocument>> rpc,
        Func<string, string, Task<string?>> phase)
    {
        async Task<string[]> ReadLoadedAsync()
        {
            using var result = await rpc("thread/loaded/list", new { limit = 128 });
            var page = result.RootElement;
            Require(page.GetProperty("nextCursor").ValueKind == JsonValueKind.Null, "The loaded thread inventory is incomplete.");
            var ids = page.GetProperty("data").EnumerateArray().Select(id => id.GetString()!).ToArray();
            Require(ids.Length <= 128 && ids.All(IsId) && ids.Distinct().Count() == ids.Length,
                "The loaded thread inventory is invalid.");
            return ids.Order(StringComparer.Ordinal).ToArray();
        }

        async Task<HashSet<string>> ReadUnloadedAsync(string[] ids)
        {
            var unloaded = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in ids.Chunk(16))
            {
                using var result = await rpc("thread/list", new
                {
                    limit = group.Length, includedThreadIds = group, archived = false, useStateDbOnly = true,
                    currentAccountOnly = false, modelProviders = Array.Empty<string>(), sourceKinds = SourceKinds
                });
                var page = result.RootElement;
                Require(page.GetProperty("nextCursor").ValueKind == JsonValueKind.Null,
                    "The native status inventory is incomplete.");
                var expected = group.ToHashSet(StringComparer.Ordinal);
                foreach (var row in page.GetProperty("data").EnumerateArray())
                {
                    var id = row.GetProperty("id").GetString()!;
                    Require(expected.Remove(id), "The native status inventory returned an unexpected thread.");
                    if (row.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Object &&
                        status.TryGetProperty("type", out var type) && type.GetString() == "notLoaded" && NoActiveFlags(status))
                        unloaded.Add(id);
                }
            }
            return unloaded;
        }

        async Task<(string? Id, string? Status, bool UsageLimit)> ReadLatestAsync(string threadId)
        {
            using var history = await rpc("thread/turns/list",
                new { threadId, limit = 1, sortDirection = "desc", itemsView = "summary" });
            var turns = history.RootElement.GetProperty("data");
            Require(turns.GetArrayLength() <= 1, "The latest native turn could not be verified.");
            if (turns.GetArrayLength() == 0) return default;
            var turn = turns[0];
            var turnId = turn.GetProperty("id").GetString();
            Require(IsId(turnId), "The native turn identity is invalid.");
            var status = turn.GetProperty("status").GetString();
            var usageLimit = status == "failed" && turn.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.Object && error.TryGetProperty("codexErrorInfo", out var code) &&
                code.ValueKind == JsonValueKind.String && code.GetString() == "usageLimitExceeded";
            return (turnId, status, usageLimit);
        }

        var terminals = new Dictionary<string, string>(StringComparer.Ordinal);
        var quotaFailures = new Dictionary<string, string>(StringComparer.Ordinal);
        async Task<string?> ReadActiveTurnAsync(string id, HashSet<string> unloaded, bool recheck)
        {
            if (unloaded.Contains(id) && !quotaFailures.ContainsKey(id))
            {
                // App Server can retain an unloaded entry in thread/loaded/list. Its
                // exact thread/read may never reply, even after the last turn completed.
                var latest = await ReadLatestAsync(id);
                if (latest.Status == "completed")
                {
                    if (terminals.TryGetValue(id, out var previous))
                        Require(previous == latest.Id, "A completed native turn changed during the update check.");
                    else
                        terminals.Add(id, latest.Id!);
                    return null;
                }
            }

            using var result = await rpc("thread/read", new { threadId = id, includeTurns = false });
            var thread = result.RootElement.GetProperty("thread");
            var status = thread.GetProperty("status");
            var type = status.GetProperty("type").GetString();
            Require(thread.GetProperty("id").GetString() == id && type is "idle" or "active" or "systemError",
                "A loaded native thread could not be verified.");
            Require(NoActiveFlags(status), "A native turn has pending input or another unverified requirement.");
            if (type == "systemError")
            {
                Require(thread.TryGetProperty("ephemeral", out var ephemeral) && ephemeral.ValueKind == JsonValueKind.False,
                    "A quota-failed native thread could not be verified.");
                var failed = await ReadLatestAsync(id);
                Require(failed.UsageLimit, "A loaded native thread could not be verified.");
                if (recheck)
                    Require(quotaFailures.TryGetValue(id, out var previous) && previous == failed.Id,
                        "A quota-failed native turn changed during the update check.");
                else
                    quotaFailures.Add(id, failed.Id!);

                // The retained launcher and App Server keep this thread. Verify
                // its terminal failure is free of runnable or unverified work.
                using var queue = await rpc("thread/queue/list", new { threadId = id, limit = 1 });
                Require(EmptyQueue(queue.RootElement), "A quota-failed native thread has queued or unverified work.");
                using var goal = await rpc("thread/goal/get", new { threadId = id });
                Require(InactiveGoal(goal.RootElement, id), "A quota-failed native thread has an active or unverified goal.");
                return null;
            }
            Require(!quotaFailures.ContainsKey(id), "A quota-failed native turn changed during the update check.");
            if (type == "idle") return null;
            var active = await ReadLatestAsync(id);
            Require(active.Status == "inProgress", "An active native turn changed while Setup checked its owner.");
            return active.Id;
        }

        var active = new Dictionary<string, string>(StringComparer.Ordinal);
        var loaded = await ReadLoadedAsync();
        var unloaded = await ReadUnloadedAsync(loaded);
        foreach (var id in loaded)
        {
            var turn = await ReadActiveTurnAsync(id, unloaded, recheck: false);
            if (turn is null) continue;
            Require(await phase(id, turn) == "running",
                "Setup could not verify an independent shared Desktop owner for an active turn.");
            active.Add(id, turn);
        }

        var current = await ReadLoadedAsync();
        Require(loaded.SequenceEqual(current), "The loaded thread inventory changed.");
        unloaded = await ReadUnloadedAsync(current);
        foreach (var id in current)
        {
            var turn = await ReadActiveTurnAsync(id, unloaded, recheck: true);
            Require(turn is null || turn == active.GetValueOrDefault(id),
                "Native work changed while Setup verified Desktop ownership.");
        }
        var final = await ReadLoadedAsync();
        Require(current.SequenceEqual(final), "The loaded thread inventory changed.");
    }

    private static bool IsId(string? value) => Guid.TryParseExact(value, "D", out _);

    private static bool NoActiveFlags(JsonElement status) =>
        !status.TryGetProperty("activeFlags", out var flags) ||
        flags.ValueKind == JsonValueKind.Array && flags.GetArrayLength() == 0;

    private static bool EmptyQueue(JsonElement queue) =>
        queue.TryGetProperty("data", out var rows) && rows.ValueKind == JsonValueKind.Array && rows.GetArrayLength() == 0 &&
        queue.TryGetProperty("nextCursor", out var cursor) && cursor.ValueKind == JsonValueKind.Null;

    private static bool InactiveGoal(JsonElement result, string id) =>
        result.TryGetProperty("goal", out var goal) && (goal.ValueKind == JsonValueKind.Null ||
            goal.ValueKind == JsonValueKind.Object && goal.TryGetProperty("threadId", out var thread) && thread.GetString() == id &&
            goal.TryGetProperty("status", out var status) && status.GetString() is "paused" or "complete");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }
}
