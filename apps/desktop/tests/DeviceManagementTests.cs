using CodexMobile.Contracts;
using CodexMobile.Host;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;

internal static partial class Program
{
    private static async Task RuntimeDeviceManagement(string runtime)
    {
        var dir = Directory.CreateTempSubdirectory("codex-phones-test-");
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            var settings = Settings with { StateDirectory = Path.Combine(dir.FullName, "state"), RuntimeDirectory = runtime,
                Port = port, NativeEnabled = false, StartDaemon = false };
            Directory.CreateDirectory(settings.StateDirectory);
            var firstId = Guid.NewGuid().ToString("D");
            var otherId = Guid.NewGuid().ToString("D");
            await File.WriteAllTextAsync(Path.Combine(settings.StateDirectory, "devices.json"), JsonSerializer.Serialize(new
            {
                schema = 1, serverId = Guid.NewGuid().ToString("D"), accountEpoch = Guid.NewGuid().ToString("D"),
                devices = new[] { firstId, otherId }.Select(id => new { id, name = "Android", accessHash = new string('0', 64),
                    refreshHash = new string('1', 64), accessExpiresAt = 0, refreshExpiresAt = 253402300799999, revoked = false }),
                enrollments = Array.Empty<object>()
            }), deadline.Token);

            using var probe = new LocalBridgeProbe();
            await using var supervisor = new BackendSupervisor(settings, new ServerBackendFactory(), probe);
            await using var control = new BridgeControlServer(settings, supervisor, new LaunchApplication(), () => { });
            await control.Ready.WaitAsync(deadline.Token);
            await supervisor.StartAsync();
            await UntilReady(() => Task.FromResult(supervisor.Snapshot.Phase == BridgePhase.WaitingForCodex), deadline.Token);
            var client = new BridgeDeviceClient(settings, Environment.ProcessPath!);
            Check((await client.ListAsync(deadline.Token)).Select(device => device.Id).ToHashSet().SetEquals([firstId, otherId]),
                "The protected local endpoint did not return both seeded phones.");
            var remaining = await client.RevokeAsync(firstId, deadline.Token);
            Check(remaining.RevocationConfirmed && remaining.Devices.Single().Id == otherId && (await client.ListAsync(deadline.Token)).Single().Id == otherId,
                "The real runtime did not preserve the other phone or confirm revocation on refresh.");
        }
        finally { dir.Delete(recursive: true); }
    }

    private static async Task DeviceManagementProtocol()
    {
        var target = new DeviceInfo("E7A1281D-B65A-4284-8935-B49AB78B01DC", "Android", 253402300799999);
        var other = new DeviceInfo("780f3287-2f2f-4ba8-a788-71dad319f71c", "Android", 253402300799999);
        var id = Guid.Parse(target.Id);
        Check(BridgeLocalAdmin.CanUseBackend(new(BridgePhase.WaitingForCodex, 1), requireReadySource: false), "Waiting for Desktop hid the phone list.");
        Check(!BridgeLocalAdmin.CanUseBackend(new(BridgePhase.WaitingForCodex, 1), requireReadySource: true), "Pairing admitted a source which was waiting for Desktop.");
        Check(!BridgeLocalAdmin.CanUseBackend(new(BridgePhase.Ready), requireReadySource: false), "Admin access accepted an unowned backend.");
        Check(!BridgeLocalAdmin.IsLocalOperation(HttpMethod.Post, "/internal/devices") &&
            !BridgeLocalAdmin.IsLocalOperation(HttpMethod.Post, "/internal/revoke?device=all") &&
            !BridgeLocalAdmin.IsLocalOperation(HttpMethod.Get, "https://example.invalid/internal/devices"), "Admin admitted an unexpected method or route.");
        var preferenceRoute = BridgeUsageLimitPreference.Route;
        Check(BridgeLocalAdmin.IsLocalOperation(HttpMethod.Get, preferenceRoute) && BridgeLocalAdmin.IsLocalOperation(HttpMethod.Put, preferenceRoute) &&
            !BridgeLocalAdmin.IsLocalOperation(HttpMethod.Post, preferenceRoute) &&
            !BridgeLocalAdmin.IsLocalOperation(HttpMethod.Put, preferenceRoute + "?enabled=true"), "The preference escaped its exact loopback route.");
        var preferenceWrites = 0;
        async Task<HttpResponseMessage> PreferenceReply(HttpRequestMessage request, CancellationToken ct)
        {
            Check(request.RequestUri is { IsAbsoluteUri: false, OriginalString: var route } && route == preferenceRoute,
                "Unexpected preference wire route.");
            if (request.Method == HttpMethod.Get)
                Check(request.Content is null, "The preference read sent a body.");
            else
            {
                Check(request.Method == HttpMethod.Put, "Unexpected preference mutation method.");
                using var posted = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
                Check(posted.RootElement.GetProperty("enabled").ValueKind == JsonValueKind.True, "The mutation did not request the selected value.");
                preferenceWrites++;
            }
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { enabled = preferenceWrites > 1 }) };
        }
        Check(!await BridgeUsageLimitPreference.SendAsync(PreferenceReply, null, CancellationToken.None), "The preference read changed its value.");
        await Refused(() => BridgeUsageLimitPreference.SendAsync(PreferenceReply, true, CancellationToken.None));
        Check(preferenceWrites == 1, "A mismatched acknowledgement repeated the write.");
        Check(await BridgeUsageLimitPreference.SendAsync(PreferenceReply, true, CancellationToken.None), "A matching acknowledgement was discarded.");

        var effective = new DeviceWire { Devices = [target, other] };
        var current = await BridgeDeviceClient.RevokeDeviceAsync(effective.SendAsync, id, CancellationToken.None);
        Check(current.RevocationConfirmed && current.Devices.SequenceEqual([other]), "Revocation changed a different phone with the same name.");
        Check(effective.PostedIds.SequenceEqual([target.Id]) && effective.Reads == 2,
            "Revocation did not send the exact persisted UUID once and verify readback.");

        var absent = new DeviceWire { Devices = [other] };
        var remaining = await BridgeDeviceClient.RevokeDeviceAsync(absent.SendAsync, id, CancellationToken.None);
        Check(!remaining.RevocationConfirmed && remaining.Devices.SequenceEqual([other]) && absent.PostedIds.Count == 0,
            "An already-absent device caused or confirmed another write.");

        var failedSave = new DeviceWire { Devices = [target, other], RevokeStatus = HttpStatusCode.ServiceUnavailable };
        await Refused(() => BridgeDeviceClient.RevokeDeviceAsync(failedSave.SendAsync, id, CancellationToken.None));
        Check(failedSave.PostedIds.Count == 1 && failedSave.Reads == 1 && failedSave.Devices.SequenceEqual([other]),
            "A failed save must stay unconfirmed even when the device is already absent from the active list.");

        var staleReadback = new DeviceWire { Devices = [target, other], KeepRevoked = true };
        await Refused(() => BridgeDeviceClient.RevokeDeviceAsync(staleReadback.SendAsync, id, CancellationToken.None));
        Check(staleReadback.PostedIds.Count == 1 && staleReadback.Reads == 2, "A stale readback retried the write.");

        var lostReply = new DeviceWire { Devices = [target, other], LoseRevokeReply = true };
        await Refused(() => BridgeDeviceClient.RevokeDeviceAsync(lostReply.SendAsync, id, CancellationToken.None));
        Check(lostReply.PostedIds.Count == 1, "A lost mutation reply was replayed.");

        var duplicate = new DeviceWire { Devices = [target, target with { Id = id.ToString("D") }] };
        await Refused(() => BridgeDeviceClient.ReadDevicesAsync(duplicate.SendAsync, CancellationToken.None));

        static async Task Refused(Func<Task> action)
        {
            try { await action(); }
            catch (Exception error) when (error is IOException or InvalidDataException) { return; }
            throw new Exception("An unproved device operation reported success.");
        }
    }

    private sealed class DeviceWire
    {
        public DeviceInfo[] Devices { get; set; } = [];
        public List<string> PostedIds { get; } = [];
        public int Reads { get; private set; }
        public bool KeepRevoked { get; init; }
        public bool LoseRevokeReply { get; init; }
        public HttpStatusCode RevokeStatus { get; init; } = HttpStatusCode.OK;

        public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Check(request.RequestUri is { IsAbsoluteUri: false }, "The device action escaped local admin transport.");
            if (request.Method == HttpMethod.Get && request.RequestUri!.OriginalString == "/internal/devices")
            {
                Reads++;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { devices = Devices }, options: ApiJson.Wire) };
            }
            Check(request.Method == HttpMethod.Post && request.RequestUri!.OriginalString == "/internal/revoke", "Unexpected device wire route.");
            var body = await request.Content!.ReadFromJsonAsync<RevokeRequest>(ApiJson.Wire, ct) ?? throw new Exception("Missing revoke body.");
            PostedIds.Add(body.DeviceId);
            if (!KeepRevoked) Devices = Devices.Where(device => device.Id != body.DeviceId).ToArray();
            if (LoseRevokeReply) throw new IOException("Synthetic loss after commit.");
            return new HttpResponseMessage(RevokeStatus) { Content = JsonContent.Create(new { revoked = true }) };
        }
    }
}
