using CodexMobile.Host;

namespace CodexMobile.Bridge;

internal sealed partial class StatusWindow
{
    private readonly BridgeUi.Switch usageLimitContinuation = new(UiText.Get("UsageLimitAutoContinue")) { AutoCheck = false };
    private readonly Label usageLimitPreferenceStatus = BridgeUi.Label("", 9.5f);
    private (int Port, int ProcessId)? usageLimitOwner;
    private bool? usageLimitEnabled;
    private bool usageLimitBusy;
    private string? usageLimitNotice;
    private DateTimeOffset usageLimitObservedAt;

    private (int Port, int ProcessId)? CurrentUsageLimitOwner()
    {
        var snapshot = supervisor.Snapshot;
        return snapshot is { ProcessId: int processId, Phase: BridgePhase.Ready or BridgePhase.WaitingForCodex } && processId > 0
            ? (supervisor.Settings.Port, processId) : null;
    }

    private void ObserveUsageLimitOwner()
    {
        var owner = CurrentUsageLimitOwner();
        if (owner == usageLimitOwner) return;
        usageLimitOwner = owner;
        usageLimitObservedAt = default;
        usageLimitEnabled = null;
        usageLimitNotice = null;
    }

    private void RenderUsageLimitPreference()
    {
        usageLimitContinuation.Checked = usageLimitEnabled == true;
        usageLimitContinuation.Enabled = CanUseConnectionActions && !usageLimitBusy && usageLimitEnabled.HasValue;
        usageLimitPreferenceStatus.Text = usageLimitNotice ?? (usageLimitOwner is null
            ? UiText.Get("UsageLimitPreferenceUnavailable")
            : usageLimitEnabled is null ? UiText.Get("UsageLimitPreferenceLoading") : string.Empty);
        usageLimitPreferenceStatus.Visible = usageLimitPreferenceStatus.Text.Length > 0;
    }

    private Task RefreshUsageLimitPreferenceAsync() => ReadOrChangeUsageLimitPreferenceAsync(null);

    private async Task ReadOrChangeUsageLimitPreferenceAsync(bool? enabled)
    {
        if (!Visible || IsDisposed || !CanUseConnectionActions || usageLimitBusy || usageLimitOwner is not { } owner ||
            owner != CurrentUsageLimitOwner()) return;
        usageLimitBusy = true;
        usageLimitObservedAt = DateTimeOffset.UtcNow;
        usageLimitNotice = enabled.HasValue ? UiText.Get("UsageLimitPreferenceSaving") : null;
        RenderUsageLimitPreference();
        PerformLayout();
        var client = new BridgeUsageLimitPreference(supervisor.Settings, Path.Combine(AppContext.BaseDirectory, "CodexMobileBridge.exe"));
        try
        {
            var value = enabled is { } requested ? await client.SetAsync(requested, lifetime.Token) : await client.ReadAsync(lifetime.Token);
            if (owner == CurrentUsageLimitOwner()) usageLimitEnabled = value;
        }
        catch (OperationCanceledException) when (stopping || IsDisposed) { }
        catch (IOException)
        {
            if (owner == CurrentUsageLimitOwner())
            {
                usageLimitEnabled = null;
                usageLimitNotice = enabled.HasValue
                    ? UiText.Get("UsageLimitPreferenceSaveUnconfirmed")
                    : UiText.Get("UsageLimitPreferenceUnavailable");
            }
        }
        finally
        {
            usageLimitBusy = false;
            if (!IsDisposed && !stopping)
            {
                if (owner != CurrentUsageLimitOwner()) _ = RefreshUsageLimitPreferenceAsync();
                else if (usageLimitEnabled.HasValue) usageLimitNotice = null;
                RenderUsageLimitPreference();
                PerformLayout();
            }
        }
    }
}
