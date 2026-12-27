using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Commands;
using CodexMobile.Core.History;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Composer;

public interface IComposerOptionsSource
{
    Task<ComposerOptions> ComposerAsync(string id, string epoch, CancellationToken ct);
    Task<ComposerOptions> NewComposerAsync(string epoch, CancellationToken ct) =>
        Task.FromException<ComposerOptions>(new ApiFault(501, "not_supported", "Update the PC backend to use the new chat composer."));
}
public interface IComposerSpeedSource { Task ChangeSpeedAsync(string id, ComposerSpeedChange request, CommandContext authority, CancellationToken ct); }
public interface IComposerPredictionSource
{
    Task<ComposerPrediction> PredictAsync(string id, string turnId, bool manual, CommandContext authority, CancellationToken ct);
}
public interface IConnectSessionSource
{
    Task ConnectSessionAsync(string id, CommandContext authority, CancellationToken ct);
    Task ConnectDesktopHandoffAsync(string id, CommandContext authority, CancellationToken ct) =>
        Task.FromException(new ApiFault(501, "not_supported", "Desktop session handoff is unavailable."));
}

public sealed class ComposerQuery(IComposerOptionsSource source)
{
    public async Task<ComposerOptions> ReadAsync(string id, string epoch, bool uploads, CancellationToken ct)
    {
        HistoryQuery.Validate(id, null); var page = await source.ComposerAsync(id, epoch, ct).ConfigureAwait(false);
        return Bound(page, uploads);
    }

    public async Task<ComposerOptions> ReadNewAsync(string epoch, bool uploads, CancellationToken ct) =>
        Bound(await source.NewComposerAsync(epoch, ct).ConfigureAwait(false), uploads);

    private static ComposerOptions Bound(ComposerOptions page, bool uploads)
    {
        using var data = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(page, ApiJson.Wire));
        if (Encoding.UTF8.GetByteCount(LegacyJson.Stringify(data.RootElement)) > 131072) throw new ApiFault(502, "source_budget_exceeded", "Composer options exceeded their response budget.");
        return uploads ? page with { FileUpload = new("chunks-v1", AttachmentStore.ChunkBytes, null, 8) } : page;
    }
}
public sealed class ComposerSpeedCommand(IComposerSpeedSource source, CommandJournal journal)
{
    public static void Validate(string id, ComposerSpeedChange request)
    {
        HistoryQuery.Validate(id, null); OperationIdentifier.Validate(request.OperationId);
        static bool Label(string? value, bool required) => value is null ? !required : value.EnumerateRunes().Count() >= (required ? 1 : 0) && value.EnumerateRunes().Count() <= 200;
        if (request.Expected.Known == false && request.Expected.Tier is not null) throw ApiFault.InvalidRequest();
        if (!Label(request.Model, true) || !Label(request.Effort, false) || !Label(request.Tier, false) || !Label(request.Expected.Model, true) || !Label(request.Expected.Effort, false) || !Label(request.Expected.Tier, false)) throw ApiFault.InvalidRequest();
    }
    private static bool Same(JsonElement expected, JsonElement actual)
    {
        if (expected.ValueKind != actual.ValueKind) return false;
        if (expected.ValueKind is JsonValueKind.Null or JsonValueKind.True or JsonValueKind.False) return true;
        if (expected.ValueKind == JsonValueKind.String) return expected.Deserialize<string>(ApiJson.Wire) == actual.Deserialize<string>(ApiJson.Wire);
        if (expected.ValueKind != JsonValueKind.Object) return false;
        var names = expected.EnumerateObject().Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var field in actual.EnumerateObject()) if (!names.Remove(field.Name) || !Same(expected.GetProperty(field.Name), field.Value)) return false;
        return names.Count == 0;
    }
    public Task<CommandResult> ExecuteAsync(string id, ComposerSpeedChange request, JsonElement body, CommandContext authority, CancellationToken ct)
    {
        Validate(id, request);
        if (!Same(JsonSerializer.SerializeToElement(request, ApiJson.Wire), body)) throw ApiFault.InvalidRequest();
        var raw = LegacyJson.Stringify(body); using var intent = JsonDocument.Parse("{\"thread\":" + JsonSerializer.Serialize(id, ApiJson.Wire) + ",\"kind\":\"speed\"," + raw[1..]);
        return journal.ExecuteAsync(authority.Scope, request.OperationId, intent.RootElement.Clone(), CommandAction.Settings, async () =>
        {
            await authority.Admit().ConfigureAwait(false); await source.ChangeSpeedAsync(id, request, authority, CancellationToken.None).ConfigureAwait(false); return new(CommandAction.Settings);
        }, authority.Admit, ct);
    }
}
public sealed class SessionConnect(IConnectSessionSource source)
{
    public async Task<ConnectedSession> ExecuteAsync(string id, CommandContext authority, CancellationToken ct, bool desktopHandoff = false)
    {
        HistoryQuery.Validate(id, null); await authority.Admit().ConfigureAwait(false);
        if (desktopHandoff) await source.ConnectDesktopHandoffAsync(id, authority, ct).ConfigureAwait(false);
        else await source.ConnectSessionAsync(id, authority, ct).ConfigureAwait(false);
        await authority.Admit().ConfigureAwait(false); return new(true);
    }
}
