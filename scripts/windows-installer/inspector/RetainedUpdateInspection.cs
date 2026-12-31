using System.Net.WebSockets;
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

        var desktop = new DesktopProjectTools(new DesktopProjectToolsTransport(profile.Home, requireSharedDesktopOwner: true));
        await RetainedWorkVerification.VerifyAsync(
            (method, parameters) => RpcAsync(peer, ++sequence, method, parameters, ct),
            (id, turn) => desktop.PhaseAsync(id, turn, ct));
        peer.Abort();
    }
}
