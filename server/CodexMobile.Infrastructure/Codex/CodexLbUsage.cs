using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using static CodexMobile.Infrastructure.Codex.UsageProjection;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Reads key-scoped usage from the verified local Codex LB route.</summary>
public sealed class CodexLbUsage(HttpClient http, Func<string?> readKey) : IDisposable
{
    private const int MaxResponseBytes = 128 * 1024;
    private const int MaxBuckets = 8;
    private const long WeeklyMinutes = 7 * 24 * 60;

    internal Task<LimitMeasurements> ReadAsync(Uri route, Func<CancellationToken, Task> verifyRoute, CancellationToken ct) =>
        ReadAsync(route, verifyRoute, (payload, _) => Project(payload), (reason, _) => Unavailable(reason), ct);

    internal Task<UsageLimitContinuationReadiness> ReadContinuationAsync(Uri route, Func<CancellationToken, Task> verifyRoute, long now, CancellationToken ct) =>
        ReadAsync(route, verifyRoute, (payload, key) => ContinuationReadiness(payload, Authority(key), now), (_, key) =>
            key is null ? throw new ApiFault(503, "usage_limit_unavailable", "The active Codex LB quota source could not be verified.", true)
                : new UsageLimitContinuationReadiness(null, null, Authority(key)), ct);

    internal bool MatchesContinuationAuthority(string expected) => readKey() is { } key && Authority(key) == expected;

    private static string Authority(string key) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("codex-lb-usage\0" + key)));

    private async Task<T> ReadAsync<T>(Uri route, Func<CancellationToken, Task> verifyRoute,
        Func<JsonElement, string, T> project, Func<string, string?, T> unavailable, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (route.Scheme != Uri.UriSchemeHttps && (route.Scheme != Uri.UriSchemeHttp || !route.IsLoopback) ||
            route.UserInfo.Length != 0 || route.Query.Length != 0 || route.Fragment.Length != 0 ||
            route.AbsolutePath.TrimEnd('/') is not ("/v1" or "/backend-api/codex"))
            return unavailable("The active Codex LB route does not support a verified usage request.", null);

        var key = readKey();
        if (!CodexLbKey.IsValid(key))
            return unavailable("The active Codex LB API key is unavailable to the Bridge.", null);
        await verifyRoute(ct).ConfigureAwait(false);
        if (readKey() != key) return unavailable("The Codex LB API key changed before the usage request.", null);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(route, "/v1/usage"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return unavailable("Codex LB did not return usage for the configured API key.", key);

            await response.Content.LoadIntoBufferAsync(MaxResponseBytes, timeout.Token).ConfigureAwait(false);
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(body, new JsonDocumentOptions { MaxDepth = 16 }, timeout.Token).ConfigureAwait(false);
            if (readKey() != key) return unavailable("The Codex LB API key changed during the usage request.", null);
            return project(json.RootElement, key!);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return unavailable("Usage limits could not be read from the active Codex LB provider. Retry.", key);
        }
    }

    internal static UsageLimitContinuationReadiness ContinuationReadiness(JsonElement payload, string authority, long now)
    {
        var pool = Field(payload, "account_pool_usage");
        var primary = PoolWindow(Field(pool, "primary"), 300);
        var secondary = PoolWindow(Field(pool, "secondary"), WeeklyMinutes);
        var rows = Field(payload, "limits");
        if (primary is null || secondary is null || rows.ValueKind != JsonValueKind.Array)
            return new(null, null, authority);
        if (primary.RemainingPercent == 0 || secondary.RemainingPercent == 0)
            return new(false, null, authority);

        var exhausted = new List<LimitWindow>();
        foreach (var row in rows.EnumerateArray())
        {
            if (Text(Field(row, "source")) is not { } source) return new(null, null, authority);
            if (source != "api_key_limit") continue;
            if (KeyWindow(row, 0)?.Primary is not { } window) return new(null, null, authority);
            if (window.RemainingPercent == 0) exhausted.Add(window);
        }
        if (exhausted.Count == 0) return new(true, null, authority);
        var reset = exhausted.All(window => window.ResetsAt > now) ? exhausted.Max(window => window.ResetsAt) : null;
        return new(false, reset, authority);
    }

    private static LimitMeasurements Project(JsonElement payload)
    {
        var pool = Field(payload, "account_pool_usage");
        var primary = PoolWindow(Field(pool, "primary"), 300);
        var secondary = PoolWindow(Field(pool, "secondary"), WeeklyMinutes);
        var poolBucket = primary is null && secondary is null ? null : new LimitBucket("codex-lb-pool", "Codex LB pool", primary, secondary);
        var ownBudget = poolBucket is null ? MaxBuckets : MaxBuckets - 1;
        var limits = new List<LimitBucket>();
        var truncated = false;
        var rows = Field(payload, "limits");
        if (rows.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in rows.EnumerateArray())
            {
                if (Text(Field(row, "source")) != "api_key_limit" || KeyWindow(row, limits.Count) is not { } bucket) continue;
                if (limits.Count == ownBudget) { truncated = true; break; }
                limits.Add(bucket);
            }
        }
        if (poolBucket is not null) limits.Add(poolBucket);
        return limits.Count == 0 ? Unavailable("Codex LB did not expose a key limit or pool quota.") : new(limits.ToArray(), null, truncated);
    }

    private static LimitWindow? PoolWindow(JsonElement value, long minutes) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var percent) && percent is >= 0 and <= 100
            ? new(percent, minutes, null) : null;

    private static LimitBucket? KeyWindow(JsonElement row, int index)
    {
        var type = Text(Field(row, "limit_type"));
        var unit = type switch
        {
            "credits" => "credits", "cost_usd" => "USD", "total_tokens" => "total tokens",
            "input_tokens" => "input tokens", "output_tokens" => "output tokens", _ => null
        };
        var window = Text(Field(row, "limit_window"));
        var maximumField = Field(row, "max_value");
        if (unit is null || maximumField.ValueKind != JsonValueKind.Number || !maximumField.TryGetInt64(out var maximum) ||
            maximum <= 0 || window is not ("5h" or "daily" or "7d" or "weekly" or "monthly"))
            return null;
        var remainingField = Field(row, "remaining_value");
        decimal? remaining = remainingField.ValueKind == JsonValueKind.Number && remainingField.TryGetInt64(out var rounded) ? rounded : null;
        if (type == "credits" && decimal.TryParse(Text(Field(row, "remaining_credits")), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var exact))
            remaining = exact;
        if (remaining is null or < 0 || remaining > maximum) return null;

        long? minutes = window switch { "5h" => 300, "daily" => 1440, "7d" or "weekly" => WeeklyMinutes, _ => null };
        var reset = Field(row, "reset_at");
        long? resetsAt = reset.ValueKind == JsonValueKind.String && reset.TryGetDateTimeOffset(out var resetTime) && resetTime > DateTimeOffset.UnixEpoch
            ? resetTime.ToUnixTimeMilliseconds() : null;
        var model = Text(Field(row, "model_filter"));
        var name = $"Codex LB key ({(window == "monthly" ? "monthly " : "")}{unit})";
        if (model is { Length: > 0 and <= 96 } && model.All(value => char.IsAsciiLetterOrDigit(value) || value is '-' or '_' or '.' or '/' or ':'))
            name += $" · {model}";
        return new($"codex-lb-key-{index}", name, new((double)(remaining.Value / maximum * 100), minutes, resetsAt), null);
    }

    private static LimitMeasurements Unavailable(string reason) => new([], reason, false);

    public void Dispose() => http.Dispose();
}
