using System.Net.WebSockets;
using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Chats;

internal static partial class Program
{
    private static async Task<int> CheckRetainedBridgeAsync(string installedLauncher)
    {
        try
        {
            Require(IsInstalledLauncherConfiguration(installedLauncher),
                "The update requires the current user's installed launcher.");
            var profile = ReadVerifiedProbeProfile(ReadInstalledUpdateQualification(), requireTestedPackage: false, null);
            await RequireIndependentWorkAsync(profile);
            return 0;
        }
        catch (Exception error) when (IsUpdateProbeFailure(error) || error is ApiFault)
        {
            Console.Error.WriteLine(UpdateFailureMessage(error));
            return 1;
        }
    }

    private static async Task RequireIndependentWorkAsync(BridgeProfile profile)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
        using var connection = new HttpMessageInvoker(handler, disposeHandler: false);
        await using var gateway = Gateway.Start(profile.NativePackage.Executable, profile.Home, profile.Socket);
        using var peer = new ClientWebSocket();
        await peer.ConnectAsync(gateway.Url, connection, ct);
        var sequence = 1;
        using var initialized = await RpcAsync(peer, sequence, "initialize", new
        {
            clientInfo = new { name = "codex_app_server_daemon", version = "1.0" },
            capabilities = new { experimentalApi = true }
        }, ct);
        Require(PathEquals(initialized.RootElement.GetProperty("codexHome").GetString()!, profile.Home),
            "The native App Server profile changed.");
        await peer.SendAsync("{\"method\":\"initialized\"}"u8.ToArray().AsMemory(), WebSocketMessageType.Text, true, ct);

        async Task<string[]> ReadLoadedAsync()
        {
            using var result = await RpcAsync(peer, ++sequence, "thread/loaded/list", new { limit = 128 }, ct);
            var page = result.RootElement;
            Require(page.GetProperty("nextCursor").ValueKind == JsonValueKind.Null, "The loaded thread inventory is incomplete.");
            var ids = page.GetProperty("data").EnumerateArray().Select(id => id.GetString()!).ToArray();
            Require(ids.Length <= 128 && ids.All(id => Guid.TryParseExact(id, "D", out _)) && ids.Distinct().Count() == ids.Length,
                "The loaded thread inventory is invalid.");
            return ids.Order(StringComparer.Ordinal).ToArray();
        }

        async Task<string?> ReadActiveTurnAsync(string id)
        {
            using var result = await RpcAsync(peer, ++sequence, "thread/read", new { threadId = id, includeTurns = false }, ct);
            var thread = result.RootElement.GetProperty("thread");
            if (IsIdleUpdateThread(thread, id)) return null;
            var status = thread.GetProperty("status");
            Require(thread.GetProperty("id").GetString() == id && status.GetProperty("type").GetString() == "active",
                "A loaded native thread could not be verified.");
            Require(!status.TryGetProperty("activeFlags", out var flags) ||
                flags.ValueKind == JsonValueKind.Array && flags.GetArrayLength() == 0,
                "An active native turn has pending input or another unverified requirement.");
            using var history = await RpcAsync(peer, ++sequence, "thread/turns/list",
                new { threadId = id, limit = 1, sortDirection = "desc", itemsView = "summary" }, ct);
            var latest = history.RootElement.GetProperty("data");
            Require(latest.GetArrayLength() == 1 && latest[0].GetProperty("status").GetString() == "inProgress",
                "An active native turn changed while Setup checked its owner.");
            var turnId = latest[0].GetProperty("id").GetString();
            Require(Guid.TryParseExact(turnId, "D", out _), "The active native turn identity is invalid.");
            return turnId;
        }

        var desktop = new DesktopProjectTools(new DesktopProjectToolsTransport(profile.Home, requireSharedDesktopOwner: true));
        var active = new Dictionary<string, string>(StringComparer.Ordinal);
        var loaded = await ReadLoadedAsync();
        foreach (var id in loaded)
        {
            var turn = await ReadActiveTurnAsync(id);
            if (turn is null) continue;
            Require(await desktop.PhaseAsync(id, turn, ct) == "running",
                "Setup could not verify an independent shared Desktop owner for an active turn.");
            active.Add(id, turn);
        }

        // Reobserve the exact active turns after Desktop ownership checks.
        // Changes here leave Setup on the original Bridge.
        var current = await ReadLoadedAsync();
        Require(loaded.SequenceEqual(current), "The loaded thread inventory changed.");
        foreach (var id in current)
        {
            var turn = await ReadActiveTurnAsync(id);
            Require(turn is null || turn == active.GetValueOrDefault(id),
                "Native work changed while Setup verified Desktop ownership.");
        }
        var final = await ReadLoadedAsync();
        Require(current.SequenceEqual(final), "The loaded thread inventory changed.");
        peer.Abort();
    }
}
