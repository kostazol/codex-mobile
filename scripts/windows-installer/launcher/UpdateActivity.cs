using System.Net.WebSockets;
using System.Text.Json;

internal static partial class Program
{
    private static async Task<int> CheckUpdateIdleAsync(string installedLauncher)
    {
        try
        {
            var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CodexMobile", "Windows", "shared-launcher", "launcher.json");
            Require(Path.IsPathFullyQualified(installedLauncher) && PathEquals(installedLauncher, expected),
                "The update requires the current user's installed launcher.");
            var profile = ReadBridge(Read<Qualification>(expected), _ => { });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
            using var connection = new HttpMessageInvoker(handler, disposeHandler: false);
            await using var gateway = Gateway.Start(profile.NativeExecutable, profile.Home, profile.Socket);
            using var peer = new ClientWebSocket();
            await peer.ConnectAsync(gateway.Url, connection, timeout.Token);
            using var initialized = await RpcAsync(peer, 1, "initialize", new
            {
                clientInfo = new { name = "codex_mobile_update_observer", version = "1.0" },
                capabilities = new { experimentalApi = true }
            }, timeout.Token);
            Require(PathEquals(initialized.RootElement.GetProperty("codexHome").GetString()!, profile.Home),
                "The native app server profile changed.");
            await peer.SendAsync("{\"method\":\"initialized\"}"u8.ToArray().AsMemory(), WebSocketMessageType.Text, true, timeout.Token);
            var sequence = 1;

            async Task<string[]> ReadLoadedAsync()
            {
                using var result = await RpcAsync(peer, ++sequence, "thread/loaded/list", new { limit = 128 }, timeout.Token);
                var page = result.RootElement;
                Require(page.GetProperty("nextCursor").ValueKind == JsonValueKind.Null, "The loaded thread inventory is incomplete.");
                var ids = page.GetProperty("data").EnumerateArray().Select(id => id.GetString()!).ToArray();
                Require(ids.Length <= 128 && ids.All(id => Guid.TryParseExact(id, "D", out _)) && ids.Distinct().Count() == ids.Length,
                    "The loaded thread inventory is invalid.");
                return ids.Order(StringComparer.Ordinal).ToArray();
            }

            var before = await ReadLoadedAsync();
            foreach (var id in before)
            {
                using var result = await RpcAsync(peer, ++sequence, "thread/read", new { threadId = id, includeTurns = false }, timeout.Token);
                Require(IsIdleUpdateThread(result.RootElement.GetProperty("thread"), id), "A loaded native thread is active or unverified.");
            }
            var after = await ReadLoadedAsync();
            Require(before.SequenceEqual(after), "The loaded thread inventory changed.");
            peer.Abort();
            return 0;
        }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException or JsonException or
            KeyNotFoundException or OperationCanceledException or WebSocketException or System.ComponentModel.Win32Exception)
        {
            return 1;
        }
    }

    private static bool IsIdleUpdateThread(JsonElement thread, string id)
    {
        if (thread.GetProperty("id").GetString() != id) return false;
        var status = thread.GetProperty("status");
        return status.GetProperty("type").GetString() == "idle" &&
            (!status.TryGetProperty("activeFlags", out var flags) || flags.ValueKind == JsonValueKind.Array && flags.GetArrayLength() == 0);
    }
}
