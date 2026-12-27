using System.Text.Json;
using CodexMobile.Core;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Chats;

public interface IDesktopSpeedTools
{
    Task SetSpeedAsync(string threadId, string turnId, string operationId, string speed, Func<Task> admit, CancellationToken ct);
}

public sealed partial class DesktopProjectTools : IDesktopSpeedTools
{
    public async Task SetSpeedAsync(string threadId, string turnId, string operationId, string speed, Func<Task> admit, CancellationToken ct)
    {
        const string tool = "set_thread_speed";
        if (speed is not ("standard" or "fast" or "ultrafast")) throw ApiFault.InvalidRequest();
        ApiFault? admissionFailure = null;
        async Task BeforeWrite()
        {
            try { await admit().ConfigureAwait(false); }
            catch (ApiFault fault) { admissionFailure = fault; throw; }
        }

        JsonElement response;
        try
        {
            // Bind discovery and dispatch to the same launcher-verified Desktop process.
            var pinned = (transport as DesktopProjectToolsTransport)?.ForHistory();
            if (pinned is { HasPinnedHistoryOwner: false }) throw Unavailable();
            var client = pinned is null ? this : new DesktopProjectTools(pinned);
            var catalog = await client.ExchangeAsync("tools/list", new { threadStartKind = "all" }, null, ct).ConfigureAwait(false);
            var tools = Field(catalog, "tools");
            if (tools.ValueKind != JsonValueKind.Array) throw Unavailable();
            var matches = tools.EnumerateArray().Where(t => Text(Field(t, "namespace")) == "codex_app" &&
                Text(Field(t, "name")) == tool).Take(2).ToArray();
            if (matches.Length != 1) throw DesktopCompatibilityFault.SpeedHandler();
            var fields = Field(Field(matches[0], "inputSchema"), "properties");
            var allowed = Field(Field(fields, "speed"), "enum");
            if (Text(Field(Field(fields, "threadId"), "type")) != "string" ||
                Text(Field(Field(fields, "hostId"), "type")) != "string" ||
                allowed.ValueKind != JsonValueKind.Array || !allowed.EnumerateArray().Any(v => Text(v) == speed))
                throw DesktopCompatibilityFault.SpeedHandler();
            response = await client.CallAsync(tool, threadId, turnId, operationId,
                new { threadId, hostId = "local", speed }, BeforeWrite, ct).ConfigureAwait(false);
        }
        catch (ApiFault) when (admissionFailure is not null) { throw admissionFailure; }
        catch (ApiFault error) when (error.Code == "desktop_projects_unavailable")
        { throw new ApiFault(503, "composer_settings_unavailable", "Open Codex Desktop before changing speed.", true, error); }
        catch (ApiFault error) when (error.Code == "desktop_project_outcome_unknown") { throw SpeedUnconfirmed(); }

        if (Field(response, "success").ValueKind == JsonValueKind.False && Message(response) == "Unsupported dynamic tool: set_thread_speed")
            throw DesktopCompatibilityFault.SpeedHandler();
        try
        {
            var ack = Content(response);
            var tier = Field(ack, "serviceTier");
            if (Text(Field(ack, "threadId")) == threadId && Text(Field(ack, "hostId")) == "local" &&
                Text(Field(ack, "speed")) == speed && (speed switch
                {
                    "standard" => tier.ValueKind == JsonValueKind.Null || Text(tier) == "default",
                    "fast" => Text(tier) is "priority" or "fast",
                    _ => Text(tier) == "ultrafast"
                })) return;
        }
        catch (Exception error) when (error is JsonException or ApiFault) { }
        throw SpeedUnconfirmed();

        static ApiFault SpeedUnconfirmed() => new(504, "command_outcome_unknown",
            "Desktop could not confirm the speed change. Refresh the chat settings before trying again.");
    }
}
