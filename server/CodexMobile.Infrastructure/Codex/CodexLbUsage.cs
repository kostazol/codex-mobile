using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using CodexMobile.Contracts;
using static CodexMobile.Infrastructure.Codex.UsageProjection;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Reads key-scoped usage from the verified local Codex LB route.</summary>
public sealed class CodexLbUsage(HttpClient http, Func<string?> readKey) : IDisposable
{
    private const int MaxResponseBytes = 128 * 1024;
    private const int MaxBuckets = 8;
    private const long WeeklyMinutes = 7 * 24 * 60;

    internal async Task<LimitMeasurements> ReadAsync(Uri route, Func<CancellationToken, Task> verifyRoute, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (route.Scheme != Uri.UriSchemeHttps && (route.Scheme != Uri.UriSchemeHttp || !route.IsLoopback) ||
            route.UserInfo.Length != 0 || route.Query.Length != 0 || route.Fragment.Length != 0 ||
            route.AbsolutePath.TrimEnd('/') is not ("/v1" or "/backend-api/codex"))
            return Unavailable("The active Codex LB route does not support a verified usage request.");

        var key = readKey();
        if (!CodexLbKey.IsValid(key))
            return Unavailable("The active Codex LB API key is unavailable to the Bridge.");
        await verifyRoute(ct).ConfigureAwait(false);
        if (readKey() != key) return Unavailable("The Codex LB API key changed before the usage request.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(route, "/v1/usage"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return Unavailable("Codex LB did not return usage for the configured API key.");

            await response.Content.LoadIntoBufferAsync(MaxResponseBytes, timeout.Token).ConfigureAwait(false);
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(body, new JsonDocumentOptions { MaxDepth = 16 }, timeout.Token).ConfigureAwait(false);
            if (readKey() != key) return Unavailable("The Codex LB API key changed during the usage request.");
            return Project(json.RootElement);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return Unavailable("Usage limits could not be read from the active Codex LB provider. Retry.");
        }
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
