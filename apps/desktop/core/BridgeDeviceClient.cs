using CodexMobile.Contracts;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace CodexMobile.Host;

/// <summary>Returns the active phones and whether this request completed a revoke and verified its effect.</summary>
public sealed record BridgeRevokeResult(IReadOnlyList<DeviceInfo> Devices, bool RevocationConfirmed);

/// <summary>Reads paired phones and revokes one exact device through local Bridge control.</summary>
public sealed class BridgeDeviceClient(HostSettings settings, string bridgeExecutable)
{
    private sealed record DeviceList(DeviceInfo[] Devices);
    internal delegate Task<HttpResponseMessage> SendRequest(HttpRequestMessage request, CancellationToken ct);

    public Task<IReadOnlyList<DeviceInfo>> ListAsync(CancellationToken ct = default) =>
        UseAdminAsync(ReadDevicesAsync, "The paired phone list is unavailable.", ct);

    public Task<BridgeRevokeResult> RevokeAsync(string deviceId, CancellationToken ct = default)
    {
        if (deviceId is not { Length: 36 } || !Guid.TryParseExact(deviceId, "D", out var id))
            throw new ArgumentException("A complete device ID is required.", nameof(deviceId));
        return UseAdminAsync((send, deadline) => RevokeDeviceAsync(send, id, deadline),
            "The phone's access revocation could not be confirmed.", ct);
    }

    private async Task<T> UseAdminAsync<T>(Func<SendRequest, CancellationToken, Task<T>> operation, string unavailable, CancellationToken ct)
    {
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            using var admin = await BridgeLocalAdmin.OpenAsync(settings, bridgeExecutable, requireReadySource: false,
                maximumResponseBytes: 32 * 1024, deadline.Token).ConfigureAwait(false);
            return await operation(admin.SendAsync, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException(unavailable); }
        catch (Exception error) when (BridgeLocalAdmin.IsExpected(error)) { throw new IOException(unavailable); }
    }

    internal static async Task<IReadOnlyList<DeviceInfo>> ReadDevicesAsync(SendRequest send, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/internal/devices");
        using var response = await send(request, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) throw new IOException("The Bridge device query did not succeed.");
        var devices = (await response.Content.ReadFromJsonAsync<DeviceList>(ApiJson.Wire, ct).ConfigureAwait(false))?.Devices;
        var ids = new HashSet<Guid>();
        if (devices is not { Length: <= 32 } || devices.Any(device => device is null || device.Name is null ||
            device.Id is not { Length: 36 } || !Guid.TryParseExact(device.Id, "D", out var id) || !ids.Add(id) || device.ExpiresAt < 0))
            throw new InvalidDataException("The Bridge device list is invalid.");
        return devices;
    }

    internal static async Task<BridgeRevokeResult> RevokeDeviceAsync(SendRequest send, Guid id, CancellationToken ct)
    {
        var devices = await ReadDevicesAsync(send, ct).ConfigureAwait(false);
        var target = devices.FirstOrDefault(device => Guid.ParseExact(device.Id, "D") == id);
        if (target is null) return new(devices, RevocationConfirmed: false);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/internal/revoke")
        { Content = JsonContent.Create(new RevokeRequest(target.Id), options: ApiJson.Wire) };
        using var response = await send(request, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) throw new IOException("The Bridge revoke request did not succeed.");
        using var result = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        if (result.RootElement.ValueKind != JsonValueKind.Object || !result.RootElement.TryGetProperty("revoked", out var revoked) ||
            revoked.ValueKind != JsonValueKind.True) throw new IOException("Bridge did not acknowledge the revocation.");
        var current = await ReadDevicesAsync(send, ct).ConfigureAwait(false);
        if (current.Any(device => Guid.ParseExact(device.Id, "D") == id))
            throw new IOException("Bridge did not confirm the selected device was revoked.");
        return new(current, RevocationConfirmed: true);
    }
}
