using System.Net;
using System.Net.Http.Json;
using CodexMobile.Contracts;

namespace CodexMobile.Host;

/// <summary>Reads or changes the auto-continuation preference of the installed loopback Bridge.</summary>
public sealed class BridgeUsageLimitPreference(HostSettings settings, string bridgeExecutable)
{
    internal const string Route = "/internal/settings/usage-limit-continuation";
    private sealed record Preference(bool Enabled);

    public Task<bool> ReadAsync(CancellationToken ct) => UseAdminAsync(null, ct);

    public Task<bool> SetAsync(bool enabled, CancellationToken ct) => UseAdminAsync(enabled, ct);

    private async Task<bool> UseAdminAsync(bool? enabled, CancellationToken ct)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            using var admin = await BridgeLocalAdmin.OpenAsync(settings, bridgeExecutable, requireReadySource: false,
                maximumResponseBytes: 4096, deadline.Token).ConfigureAwait(false);
            return await SendAsync(admin.SendAsync, enabled, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new IOException("The Bridge preference request timed out."); }
        catch (Exception error) when (BridgeLocalAdmin.IsExpected(error))
        { throw new IOException("The Bridge preference could not be verified."); }
    }

    internal static async Task<bool> SendAsync(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send,
        bool? enabled, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(enabled is null ? HttpMethod.Get : HttpMethod.Put, Route);
        if (enabled is { } value) request.Content = JsonContent.Create(new Preference(value), options: ApiJson.Wire);
        using var response = await send(request, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) throw new IOException("The Bridge preference request did not succeed.");
        var saved = await response.Content.ReadFromJsonAsync<Preference>(ApiJson.Wire, ct).ConfigureAwait(false);
        if (saved is null || enabled is { } expected && saved.Enabled != expected)
            throw new IOException("The Bridge preference was not acknowledged.");
        return saved.Enabled;
    }
}
