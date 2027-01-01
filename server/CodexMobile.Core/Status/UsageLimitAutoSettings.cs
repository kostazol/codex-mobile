using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Status;

/// <summary>Machine-wide consent inside the Bridge state directory.</summary>
public sealed class UsageLimitAutoSettings(IPrivateDocuments documents)
{
    private const string Document = "usage-limit-auto-settings.json";
    private readonly SemaphoreSlim gate = new(1, 1);
    private UsageLimitAutoSetting? current;

    public async Task<UsageLimitAutoSetting> ReadAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await LoadAsync(ct).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    public async Task<UsageLimitAutoSetting> SetAsync(bool enabled, Action verify, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var prior = await LoadAsync(ct).ConfigureAwait(false);
            verify();
            if (prior.Enabled == enabled) return prior;
            var next = new UsageLimitAutoSetting(enabled);
            await documents.WriteAsync(Document, JsonSerializer.SerializeToUtf8Bytes(next, ApiJson.Wire)).ConfigureAwait(false);
            Volatile.Write(ref current, next);
            return next;
        }
        finally { gate.Release(); }
    }

    public bool IsCurrent(UsageLimitAutoSetting setting) => setting.Enabled && ReferenceEquals(setting, Volatile.Read(ref current));

    public void RequireCurrent(UsageLimitAutoSetting setting)
    {
        if (!IsCurrent(setting))
            throw new ApiFault(409, "usage_limit_auto_disabled", "Automatic continuation has changed in the PC settings.", true);
    }

    private async Task<UsageLimitAutoSetting> LoadAsync(CancellationToken ct)
    {
        if (Volatile.Read(ref current) is { } known) return known;
        var bytes = await documents.ReadAsync(Document, 4096, ct).ConfigureAwait(false);
        var stored = bytes is null ? new UsageLimitAutoSetting(false) :
            JsonSerializer.Deserialize<UsageLimitAutoSetting>(bytes, ApiJson.Wire) ?? throw new InvalidDataException("Invalid usage-limit setting.");
        Volatile.Write(ref current, stored);
        return stored;
    }
}
