using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Composer;

public static class ComposerCatalogProjection
{
    private static JsonElement Or(JsonElement value, JsonElement fallback) => UsageProjection.Truthy(value) ? value : fallback;
    private static string Label(JsonElement value, int bytes)
    {
        if (Text(value) is not { } text) throw Invalid(); return Clip(text, bytes);
    }
    private static ApiFault Invalid() => new(502, "composer_source_invalid", "Codex supplied an unavailable composer catalog.");
    public static ComposerModel[] Models(JsonElement response)
    {
        if (response.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) throw Invalid();
        var data = Field(response, "data"); if (!UsageProjection.Truthy(data)) return [];
        if (data.ValueKind != JsonValueKind.Array || data.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.Null)) throw Invalid();
        return data.EnumerateArray().Where(value => !UsageProjection.Truthy(Field(value, "hidden")) && Text(Field(value, "model")) is not null).Take(100).Select(value =>
        {
            var id = Text(Field(value, "model"))!; var efforts = Field(value, "supportedReasoningEfforts");
            if (UsageProjection.Truthy(efforts) && efforts.ValueKind != JsonValueKind.Array || efforts.ValueKind == JsonValueKind.Array && efforts.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.Null)) throw Invalid();
            var tiers = Field(value, "serviceTiers"); ComposerServiceTier[]? projected = null;
            if (tiers.ValueKind == JsonValueKind.Array)
            {
                var distinct = new Dictionary<string, ComposerServiceTier>(StringComparer.Ordinal);
                foreach (var tier in tiers.EnumerateArray().Where(tier => Text(Field(tier, "id")) is { Length: > 0 and <= 200 }).Take(16))
                {
                    var key = Text(Field(tier, "id"))!;
                    distinct[key] = new(key, Clip(Text(Field(tier, "name")) ?? key, 120), Clip(Text(Field(tier, "description")) ?? "", 300));
                }
                projected = distinct.Values.ToArray();
            }
            return new ComposerModel(id, Label(Or(Field(value, "displayName"), Field(value, "model")), 120), UsageProjection.Truthy(Field(value, "description")) ? Label(Field(value, "description"), 300) : "",
                efforts.ValueKind == JsonValueKind.Array ? efforts.EnumerateArray().Select(effort => String(Field(effort, "reasoningEffort"))).ToArray() : [],
                UsageProjection.Truthy(Field(value, "defaultReasoningEffort")) ? String(Field(value, "defaultReasoningEffort")) : "medium", projected);
        }).ToArray();
    }
    public static ComposerPlugin[] Plugins(JsonElement response)
    {
        var markets = Field(response, "marketplaces"); var errors = Field(response, "marketplaceLoadErrors");
        if (markets.ValueKind != JsonValueKind.Array || markets.EnumerateArray().Any(market => Field(market, "plugins").ValueKind != JsonValueKind.Array) || errors.ValueKind != JsonValueKind.Undefined && (errors.ValueKind != JsonValueKind.Array || errors.GetArrayLength() != 0)) throw Invalid();
        var distinct = new Dictionary<string, ComposerPlugin>(StringComparer.Ordinal);
        foreach (var value in markets.EnumerateArray().SelectMany(market => Field(market, "plugins").EnumerateArray()).Where(value => UsageProjection.Truthy(Field(value, "installed")) && UsageProjection.Truthy(Field(value, "enabled")) && Text(Field(value, "availability")) != "DISABLED_BY_ADMIN" && !UsageProjection.Truthy(Field(value, "disabledReason")) && Text(Field(value, "id")) is not null).Take(100))
        {
            var id = Text(Field(value, "id"))!; var label = Or(Field(Field(value, "interface"), "displayName"), Or(Field(value, "name"), Field(value, "id"))); var description = Field(Field(value, "interface"), "shortDescription");
            distinct[id] = new(id, Label(label, 120), UsageProjection.Truthy(description) ? Label(description, 300) : "");
        }
        return distinct.Values.ToArray();
    }
}

/// <summary>One bounded shared read; independent model/plugin freshness is scoped to the native incarnation.</summary>
public sealed class NativeComposerCatalog : IAsyncDisposable
{
    private readonly NativeSourceContext context;
    private readonly TimeProvider clock;
    private readonly NativeReadCache<ComposerCatalog> reads;
    private readonly object gate = new();
    private ComposerCatalog? cached;
    private long version = -1, modelAt, pluginAt;
    public NativeComposerCatalog(NativeSourceContext context, TimeProvider clock)
    { this.context = context; this.clock = clock; reads = new(context, clock, 4, TimeSpan.Zero); }
    public Task<ComposerCatalog> ReadAsync(string epoch, CancellationToken ct) => reads.ReadAsync("catalog", epoch, Read, ct);
    private async Task<NativeReadResult<ComposerCatalog>> Read(NativeReadScope scope, CancellationToken ct)
    {
        ComposerCatalog? old; long modelsTime, pluginsTime;
        lock (gate) { context.Check(scope); old = version == scope.Version ? cached : null; modelsTime = modelAt; pluginsTime = pluginAt; }
        var modelsCurrent = old is not null && clock.GetElapsedTime(modelsTime) < TimeSpan.FromMinutes(1);
        var pluginsCurrent = old is not null && clock.GetElapsedTime(pluginsTime) < TimeSpan.FromSeconds(old.PluginsAvailable ? 60 : 5);
        var modelsRead = modelsCurrent ? Task.FromResult(old!.Models) : ReadModels();
        var pluginsRead = pluginsCurrent ? Task.FromResult((old!.Plugins, old.PluginsAvailable)) : ReadPlugins();
        await Task.WhenAll(modelsRead, pluginsRead).ConfigureAwait(false);
        var plugins = await pluginsRead.ConfigureAwait(false); var result = new ComposerCatalog(await modelsRead.ConfigureAwait(false), plugins.Item1, plugins.Item2,
            plugins.Item2 ? null : "Plugins could not be loaded. Retry, or remove selected plugins before sending.");
        context.Check(scope);
        lock (gate)
        {
            context.Check(scope); cached = result; version = scope.Version;
            modelAt = modelsCurrent ? modelsTime : clock.GetTimestamp(); pluginAt = pluginsCurrent ? pluginsTime : clock.GetTimestamp();
        }
        return new(result, Cacheable: false);
        async Task<ComposerModel[]> ReadModels() => ComposerCatalogProjection.Models(await context.ReadAsync(scope, "model/list", new { limit = 100, includeHidden = false }, ct).ConfigureAwait(false));
        async Task<(ComposerPlugin[], bool)> ReadPlugins()
        {
            try { return (ComposerCatalogProjection.Plugins(await context.ReadAsync(scope, "plugin/installed", new { }, ct).ConfigureAwait(false)), true); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (ApiFault error) when (error.Code == "source_changed") { throw; }
            catch { return ([], false); }
        }
    }
    public ValueTask DisposeAsync() => reads.DisposeAsync();
}
