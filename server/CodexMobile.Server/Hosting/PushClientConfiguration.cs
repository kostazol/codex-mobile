using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Push;

namespace CodexMobile.Server.Hosting;

public sealed class PushClientConfiguration(IPrivateDocuments documents)
{
    private const int MaximumBytes = 16 * 1024;
    private static readonly JsonSerializerOptions SettingsJson = new(ApiJson.Requests)
    {
        AllowDuplicateProperties = false,
        MaxDepth = 4,
    };

    public async Task<PushClientConfig> ReadAsync(string? activeRelay, CancellationToken ct)
    {
        var config = await ReadConfiguredAsync(ct).ConfigureAwait(false);
        if (config is null) return new(null);
        if (string.IsNullOrEmpty(activeRelay) || !new Uri(activeRelay).Equals(new Uri(config.RelayOrigin))) throw Unavailable();
        return new(new(config.FirebaseApplicationId, config.FirebaseApiKey, config.FirebaseProjectId, config.FirebaseSenderId));
    }

    internal async Task<string?> ReadFallbackRelayAsync(CancellationToken ct)
    {
        try { return (await ReadConfiguredAsync(ct).ConfigureAwait(false))?.RelayOrigin; }
        catch (ApiFault error) when (error.Code == "push_client_config_unavailable") { return null; }
    }

    private async Task<PushClientSettings?> ReadConfiguredAsync(CancellationToken ct)
    {
        try
        {
            var bytes = await documents.ReadAsync("push-client.json", MaximumBytes, ct).ConfigureAwait(false);
            if (bytes is null) return null;
            var offset = bytes.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0;
            var config = JsonSerializer.Deserialize<PushClientSettings>(bytes.AsSpan(offset), SettingsJson);
            if (config is not { Schema: 1 } || config.RelayOrigin.Length is 0 or > 2048 || config.RelayOrigin.Any(char.IsWhiteSpace) ||
                !ProjectId(config.FirebaseProjectId) || config.FirebaseApiKey.Length < 20 ||
                !Token(config.FirebaseApiKey, 128) || config.FirebaseSenderId.Length is 0 or > 32 || !config.FirebaseSenderId.All(char.IsAsciiDigit))
                throw Unavailable();

            var prefix = "1:" + config.FirebaseSenderId + ":android:";
            if (!config.FirebaseApplicationId.StartsWith(prefix, StringComparison.Ordinal) || !Token(config.FirebaseApplicationId[prefix.Length..], 96))
                throw Unavailable();

            PushBridge.ValidateRelay(config.RelayOrigin);
            return config;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw Unavailable();
        }
    }

    private static bool ProjectId(string value) =>
        value.Length is >= 6 and <= 30 && value[0] is >= 'a' and <= 'z' && value[^1] != '-' &&
        value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');

    private static bool Token(string value, int maximum) =>
        value.Length > 0 && value.Length <= maximum && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    private static ApiFault Unavailable() =>
        new(503, "push_client_config_unavailable", "The PC notification settings are unavailable.", true);

    private sealed record PushClientSettings(int Schema, string RelayOrigin, string FirebaseApplicationId,
        string FirebaseApiKey, string FirebaseProjectId, string FirebaseSenderId);
}
