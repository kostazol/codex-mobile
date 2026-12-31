using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Infrastructure.Codex;

public sealed class LocalCodexLbAuthority(string codexHome, Func<HostIdentity> hostIdentity, bool followAccountMode = false)
{
    internal string CodexHome { get; } = codexHome;
    internal Func<HostIdentity> HostIdentity { get; } = hostIdentity;
    internal bool FollowAccountMode { get; } = followAccountMode;
}

public sealed partial class NativeRpc
{
    internal const string CodexLbProviderId = "codex-lb";
    private const string ProviderListMethod = "modelProvider/list";

    private bool LocalCodexLbOnly => localCodexLb is { FollowAccountMode: false };

    private bool UsesLocalCodexLb(Connection connection) =>
        LocalCodexLbOnly || Volatile.Read(ref connection.AccountRoute) is { ProviderOnly: true };

    private static ApiFault LocalCodexLbHomeMismatch() =>
        new(503, "codex_lb_home_mismatch", "The shared App Server did not confirm the configured local Codex home.", true);

    private bool ConfirmLocalCodexLbHome(JsonElement initialize) =>
        mode == NativeRpcMode.Shared && localCodexLb is not null &&
        SameAbsoluteHome(localCodexLb.CodexHome, CodexLbText(initialize, "codexHome"));

    private static bool IsAccountlessProvider(JsonElement account) =>
        CodexLbField(account, "requiresOpenaiAuth").ValueKind == JsonValueKind.False &&
        CodexLbField(account, "account").ValueKind == JsonValueKind.Null;

    private static bool SameAbsoluteHome(string expected, string? reported)
    {
        if (reported is null || !Path.IsPathFullyQualified(expected) || !Path.IsPathFullyQualified(reported)) return false;
        try
        {
            return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(expected)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(reported)),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
        {
            return false;
        }
    }

    private async Task<NativeAccountObservation> ReadLocalCodexLbAsync(Connection connection, CancellationToken cancellationToken,
        Admission firstRead = Admission.IdentityRead)
    {
        if (!connection.LocalCodexLbHomeVerified) throw LocalCodexLbHomeMismatch();
        var before = CodexLbRoute(await DispatchAsync(connection, ProviderListMethod, new { }, false, cancellationToken, admission: firstRead).ConfigureAwait(false));
        // Once the first route was observed, an incomplete comparison must fail closed.
        var account = await DispatchAsync(connection, "account/read", new { refreshToken = false }, false, cancellationToken, admission: Admission.Identity).ConfigureAwait(false);
        if (!IsAccountlessProvider(account)) throw CodexLbUnavailable();
        // Both calls read current config separately. Reject a changed route
        // observed around the account read before publishing an identity.
        var after = CodexLbRoute(await DispatchAsync(connection, ProviderListMethod, new { }, false, cancellationToken, admission: Admission.Identity).ConfigureAwait(false));
        if (before != after) throw ApiFault.SourceChanged();

        var host = localCodexLb!.HostIdentity();
        var epoch = LegacyJson.Revision(JsonSerializer.SerializeToElement(new
        {
            authority = "codex-mobile/local-codex-lb/v1", host.ServerId, host.AccountEpoch, route = after
        }, ApiJson.Wire));
        return ObserveAccount(connection, epoch, null, providerOnly: true);
    }

    private static string CodexLbRoute(JsonElement reply)
    {
        var providers = CodexLbField(reply, "data");
        if (CodexLbText(reply, "defaultProviderId") != CodexLbProviderId || providers.ValueKind != JsonValueKind.Array)
            throw CodexLbUnavailable();

        JsonElement provider = default;
        foreach (var row in providers.EnumerateArray())
        {
            var id = CodexLbText(row, "id");
            if (id is null) throw CodexLbUnavailable();
            if (id != CodexLbProviderId) continue;
            if (provider.ValueKind != JsonValueKind.Undefined) throw CodexLbUnavailable();
            provider = row;
        }

        var settings = CodexLbField(provider, "settings");
        var auth = CodexLbField(settings, "auth");
        var baseUrl = CodexLbText(provider, "baseUrl");
        if (CodexLbText(settings, "type") != "customGateway" || CodexLbText(auth, "mode") != "environmentVariable" ||
            CodexLbText(auth, "envKey") != "CODEXLB_API_KEY" || baseUrl is not { Length: > 0 and <= 2048 } ||
            !Uri.IsWellFormedUriString(baseUrl, UriKind.Absolute) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw CodexLbUnavailable();
        // Persist only a hash of the configured route, never the native URL.
        return LegacyJson.Revision(JsonSerializer.SerializeToElement(uri.AbsoluteUri));
    }

    private static JsonElement CodexLbField(JsonElement obj, string name)
    {
        JsonElement value = default;
        if (obj.ValueKind != JsonValueKind.Object) return value;
        foreach (var property in obj.EnumerateObject())
        {
            if (!property.NameEquals(name)) continue;
            if (value.ValueKind != JsonValueKind.Undefined) return default;
            value = property.Value;
        }
        return value;
    }

    private static string? CodexLbText(JsonElement obj, string name) =>
        CodexLbField(obj, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static ApiFault CodexLbUnavailable() =>
        new(503, "codex_lb_provider_unverified", "The shared App Server did not confirm the configured codex-lb provider.", true);

    private static bool UsesCodexLbModel(NativeCommand command) => command is NativeCommand.CreateThread or NativeCommand.ForkThread or
        NativeCommand.ResumeThread or NativeCommand.UpdateSettings or NativeCommand.StartTurn or NativeCommand.SteerTurn or
        NativeCommand.SetGoal or NativeCommand.AddQueueItem or NativeCommand.UpdateQueueItem or NativeCommand.ReorderQueue or NativeCommand.StartQueuedTurn;

    private async Task<JsonElement> CommandLocalCodexLbAsync(NativeCommand command, object parameters, CancellationToken ct,
        long? expectedGeneration, Action? verify)
    {
        using var document = JsonDocument.Parse(NativeJson.Serialize(parameters), new JsonDocumentOptions { MaxDepth = 128 });
        var input = document.RootElement;
        var selectsProvider = command is NativeCommand.CreateThread or NativeCommand.ForkThread or NativeCommand.ResumeThread;
        if (input.ValueKind != JsonValueKind.Object) throw ApiFault.InvalidRequest();
        if (selectsProvider) parameters = PinCodexLbProvider(input);

        var generation = expectedGeneration ?? (await ConnectedAsync(ct).ConfigureAwait(false)).Generation;
        if (command != NativeCommand.CreateThread)
        {
            var threadId = CodexLbText(input, "threadId") ?? throw ApiFault.InvalidRequest();
            await RequireCodexLbThreadAsync(generation, threadId, ct).ConfigureAwait(false);
        }

        var result = await InvokeAsync(CommandMethods[command], parameters, true, ct, generation, verify).ConfigureAwait(false);
        if (selectsProvider && CodexLbText(CodexLbField(result, "thread"), "modelProvider") != CodexLbProviderId)
            throw UnknownCommand();
        return result;
    }

    private async Task RequireCodexLbThreadAsync(long generation, string threadId, CancellationToken ct)
    {
        // Native 0.172 reads loaded metadata (including an ephemeral thread)
        // without acquiring its writer, materializing a first turn or reading history.
        var reply = await ReadAsync("thread/read", new { threadId, includeTurns = false }, ct, generation).ConfigureAwait(false);
        var thread = CodexLbField(reply, "thread");
        if (CodexLbText(thread, "id") != threadId || CodexLbText(thread, "modelProvider") != CodexLbProviderId)
            throw CodexLbThreadUnavailable();
    }

    private static JsonObject PinCodexLbProvider(JsonElement input)
    {
        var parameters = (JsonObject)NativeJson.Own(input)!;
        if (parameters["modelProvider"] is { } selected &&
            (selected is not JsonValue value || !value.TryGetValue<string>(out var id) || id != CodexLbProviderId))
            throw CodexLbThreadUnavailable();

        if (parameters["config"] is JsonObject config && config.Any(row =>
            row.Key.Split('.', 2)[0].Trim().Trim('"', '\'') is "model_provider" or "model_providers"))
            throw CodexLbThreadUnavailable();

        parameters["modelProvider"] = CodexLbProviderId;
        return parameters;
    }

    private static ApiFault CodexLbThreadUnavailable() =>
        new(409, "codex_lb_thread_provider_unverified", "This action requires a chat using the configured codex-lb provider.");
}
