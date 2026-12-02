using System.Globalization;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex.Catalog;

internal static class CatalogCodec
{
    public static JsonElement Field(JsonElement value, string name) => NativeReadJson.Field(value, name);
    public static string? Text(JsonElement value) => NativeReadJson.Text(value);
    public static int Bytes(JsonElement value) => NativeReadJson.Bytes(value);
    public static string Revision<T>(T value) => NativeReadJson.Revision(value);
    public static bool Identifier(string value) => NativeReadJson.Identifier(value);
    public static string Clip(string value, int limit = 160) => NativeReadJson.Clip(value, limit);
    public static string Lower(string value) => LegacyText.Lower(value);
    public static string Trim(string value) => NativeReadJson.Trim(value);
    public static CatalogThread Thread(JsonElement value)
    {
        var id = Text(Field(value, "id")); var time = Field(value, "updatedAt");
        if (id is null || !Identifier(id) || time.ValueKind != JsonValueKind.Number || !time.TryGetDouble(out var seconds) || !double.IsFinite(seconds * 1000)) throw new ApiFault(502, "catalog_source_invalid", "Codex supplied unavailable thread metadata.");
        var title = Field(value, "name"); if (!UsageProjection.Truthy(title)) title = Field(value, "preview");
        if (UsageProjection.Truthy(title) && title.ValueKind != JsonValueKind.String) throw new ApiFault(502, "catalog_source_invalid", "Codex supplied unavailable thread metadata.");
        var project = Field(value, "projectId");
        return new(id, Clip(UsageProjection.Truthy(title) ? Text(title)! : "Untitled chat"), seconds * 1000, Text(project), project.ValueKind == JsonValueKind.Null);
    }
    public static ThreadSummary Copy(ThreadSummary value) => value with { Additional = value.Additional?.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal) };
    public static Dictionary<string, object?> Row(ThreadSummary row)
    {
        var value = new Dictionary<string, object?> { ["id"] = row.Id, ["title"] = row.Title, ["updatedAt"] = row.UpdatedAt, ["phase"] = row.Phase, ["queued"] = row.Queued };
        if (row.HasProjectId && row.ProjectIdPrecedesProject) value["projectId"] = row.ProjectId;
        value["project"] = row.Project;
        if (row.HasProjectId && !row.ProjectIdPrecedesProject) value["projectId"] = row.ProjectId;
        if (row.Additional is not null) foreach (var pair in row.Additional) value[pair.Key] = pair.Value;
        return value;
    }
    public static string Encode<T>(T value) => NativeReadJson.Encode(value);
    public static JsonElement Decode(string value) => NativeReadJson.Decode(value);
    public static (string Kind, string Revision, int Offset) ProjectCursor(string value)
    {
        try
        {
            var data = Decode(value); var kind = Text(Field(data, "kind")); var revision = Text(Field(data, "revision")); var offset = UsageProjection.Counter(Field(data, "offset"));
            if (kind is null || revision is null || offset is null or > 1000) throw new InvalidDataException();
            return (kind, revision, (int)offset.Value);
        }
        catch { throw new ApiFault(400, "invalid_cursor", "Invalid project cursor."); }
    }
    public static IEnumerable<KeyValuePair<string, JsonElement>> Entries(JsonElement value)
    {
        var entries = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject()) entries[property.Name] = property.Value;
        static uint? Index(string key) => uint.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value != uint.MaxValue && value.ToString(CultureInfo.InvariantCulture) == key ? value : null;
        return entries.OrderBy(pair => Index(pair.Key) is null ? 1 : 0).ThenBy(pair => Index(pair.Key) ?? 0);
    }
}

internal sealed record CatalogThread(string Id, string Title, double UpdatedAt, string? ProjectId, bool Projectless);
