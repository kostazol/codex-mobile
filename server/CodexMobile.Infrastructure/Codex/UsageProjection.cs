using System.Globalization;
using System.Text.Json;
using CodexMobile.Contracts;

namespace CodexMobile.Infrastructure.Codex;

public sealed record ContextMeasurement(long? Window, long? TotalTokens, long? SavedAt = null);
public sealed record LimitMeasurements(LimitBucket[] Limits, string? LimitsUnavailableReason, bool Truncated);

/// <summary>Selected model-window and quota measurements; no cumulative usage or inferred model sizes.</summary>
public static class UsageProjection
{
    internal const long MaximumSafeInteger = 9007199254740991;
    internal static JsonElement Field(JsonElement source, string name) => source.ValueKind == JsonValueKind.Object && source.TryGetProperty(name, out var field) ? field : default;
    internal static string? Text(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String) return null;
        try { return value.GetString(); }
        catch (InvalidOperationException) { return value.Deserialize<string>(ApiJson.Wire); }
    }
    internal static long? Counter(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number) && number >= 0 && number <= MaximumSafeInteger && number == Math.Truncate(number) ? (long)number : null;
    public static ContextMeasurement? Measurement(JsonElement source) => source.ValueKind is JsonValueKind.Object or JsonValueKind.Array
        ? new(Counter(Field(source, "modelContextWindow")), Counter(Field(Field(source, "last"), "totalTokens"))) : null;
    public static ContextUsage Context(ContextMeasurement? sample)
    {
        var window = sample?.Window is > 0 ? sample.Window : null; var last = sample?.TotalTokens;
        var used = last is null ? null : window is null ? last : Math.Min(last.Value, window.Value);
        return new(used, window, window is not null && used is not null ? Math.Max(0, window.Value - used.Value) : null,
            window is not null && used is not null ? (double)used.Value / window.Value * 100 : null,
            window is null || used is null ? "The current context measurement is unavailable. No session was resumed to obtain it." : null, sample?.SavedAt);
    }
    private static LimitWindow? Window(JsonElement value)
    {
        var used = Field(value, "usedPercent");
        if (used.ValueKind != JsonValueKind.Number || !used.TryGetDouble(out var percent) || !double.IsFinite(percent) || percent < 0) return null;
        var reset = Counter(Field(value, "resetsAt")); var minutes = Counter(Field(value, "windowDurationMins"));
        return new(Math.Max(0, 100 - percent), minutes is > 0 ? minutes : null, reset is > 0 && reset <= MaximumSafeInteger / 1000 ? reset * 1000 : null);
    }
    public static LimitMeasurements Limits(JsonElement source)
    {
        var multiple = Field(source, "rateLimitsByLimitId");
        List<KeyValuePair<string, JsonElement>> rows;
        if (multiple.ValueKind == JsonValueKind.Object && multiple.EnumerateObject().Any())
            rows = Entries(multiple).ToList();
        else
        {
            var single = Field(source, "rateLimits"); var key = Field(single, "limitId");
            rows = Truthy(single) ? [new(Truthy(key) ? JsString(key) : "codex", single)] : [];
        }
        var ordered = rows.Where(row => row.Key == "codex").Concat(rows.Where(row => row.Key != "codex"));
        var limits = new List<LimitBucket>();
        foreach (var (key, value) in ordered.Take(8))
        {
            var primary = Window(Field(value, "primary")); var secondary = Window(Field(value, "secondary"));
            if (primary is null && secondary is null) continue;
            var name = Field(value, "limitName");
            limits.Add(new(Slice(key), Slice(Truthy(name) ? JsString(name) : key), primary, secondary));
        }
        return new(limits.ToArray(), limits.Count == 0 ? "The account did not return usage limit measurements." : null, rows.Count > 8);
    }
    internal static bool Truthy(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.False => false,
        JsonValueKind.String => Text(value)!.Length > 0,
        JsonValueKind.Number => value.TryGetDouble(out var number) && number != 0 && !double.IsNaN(number), _ => true
    };
    private static string Slice(string text) => text.Length <= 200 ? text : text[..200];
    private static string JsString(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => Text(value)!, JsonValueKind.True => "true", JsonValueKind.False => "false", JsonValueKind.Null => "null", JsonValueKind.Undefined => "undefined",
        JsonValueKind.Array => string.Join(",", value.EnumerateArray().Select(item => item.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? "" : JsString(item))),
        JsonValueKind.Number => Core.Persistence.LegacyJson.Stringify(value), _ => "[object Object]"
    };
    private static IEnumerable<KeyValuePair<string, JsonElement>> Entries(JsonElement source)
    {
        // JSON.parse/Object.entries sorts canonical array-index property names
        // ahead of ordinary keys, retaining insertion order for all others.
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in source.EnumerateObject()) fields[property.Name] = property.Value;
        static uint? Index(string key) => uint.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value != uint.MaxValue && value.ToString(CultureInfo.InvariantCulture) == key ? value : null;
        return fields.OrderBy(pair => Index(pair.Key) is null ? 1 : 0).ThenBy(pair => Index(pair.Key) ?? 0);
    }
}
