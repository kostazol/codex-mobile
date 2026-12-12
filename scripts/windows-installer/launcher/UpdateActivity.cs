using System.Net.WebSockets;
using System.Text.Json;

internal static partial class Program
{
    private sealed record PackagedAppServerPin(int Schema, string Version, string Sha256);
    private static string InstalledLauncherConfiguration => Path.Combine(ManagedWindowsRoot, "shared-launcher", "launcher.json");

    private static bool IsInstalledLauncherConfiguration(string path)
    {
        try { return Path.IsPathFullyQualified(path) && PathEquals(path, InstalledLauncherConfiguration); }
        catch (ArgumentException) { return false; }
    }

    private static PackagedAppServerPin ReadPackagedAppServerPin(string root)
    {
        var path = Path.Combine(root, "app", "app-server-compatibility.json");
        Require(new FileInfo(path).Length is > 0 and <= 2048, "The packaged App Server pin is invalid.");
        var pin = Read<PackagedAppServerPin>(path);
        Require(pin.Schema == 1 && ManagedAppServerPackage.ParseVersion(pin.Version) is not null &&
            ManagedAppServerPackage.ValidSha256(pin.Sha256), "The packaged App Server pin is invalid.");
        return pin;
    }

    private static Version? ReadTestedAppServerVersion(Qualification qualification)
    {
        if (qualification.NativeVersion is not null)
            return ManagedAppServerPackage.ParseVersion(qualification.NativeVersion) ??
                throw new InvalidDataException("The tested App Server version is invalid.");
        if (ManagedAppServerPackage.LegacyTestedVersion(qualification.NativeSha256) is { } legacy) return legacy;
        try
        {
            var packaged = ReadPackagedAppServerPin(Path.GetDirectoryName(qualification.DescriptorPath)!);
            return ManagedAppServerPackage.SameDigest(packaged.Sha256, qualification.NativeSha256) ?
                ManagedAppServerPackage.ParseVersion(packaged.Version) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or LauncherRefusal)
        {
            // Older launcher configurations may contain only an exact digest.
            return null;
        }
    }

    private static async Task<int> CheckUpdateIdleAsync(string installedLauncher, bool nativeUpdate = false,
        string? packagedAppServerSha256 = null, string? selectedAppServerSha256 = null)
    {
        try
        {
            Require(IsInstalledLauncherConfiguration(installedLauncher),
                "The update requires the current user's installed launcher.");
            AppPackage? desktop = null;
            if (nativeUpdate)
            {
                desktop = await FindDesktopAsync();
                Require(!DesktopRunning(desktop.InstallLocation), "Close Codex Desktop before updating App Server.");
            }
            await RequireUpdateNativeIdleAsync(nativeUpdate, packagedAppServerSha256, selectedAppServerSha256);
            if (desktop is not null) Require(!DesktopRunning(desktop.InstallLocation), "Codex Desktop opened during the update check.");
            return 0;
        }
        catch (Exception error) when (IsUpdateProbeFailure(error))
        {
            Console.Error.WriteLine(UpdateFailureMessage(error));
            return 1;
        }
    }

    private static Qualification ReadInstalledUpdateQualification()
    {
        var qualification = Read<Qualification>(InstalledLauncherConfiguration);
        Require(PathEquals(qualification.DescriptorPath, Path.Combine(ManagedWindowsRoot, "launch.json")),
            "The installed Bridge descriptor changed.");
        return qualification;
    }

    private static async Task RequireUpdateNativeIdleAsync(bool nativeUpdate, string? packagedAppServerSha256,
        string? selectedAppServerSha256, Action? verifySharedRestartOwner = null)
    {
        var qualification = ReadInstalledUpdateQualification();
        if (packagedAppServerSha256 is not null)
        {
            var pin = ReadPackagedAppServerPin(Path.Combine(InstallDirectory, ".."));
            Require(pin.Sha256 == packagedAppServerSha256 &&
                pin.Sha256.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f'),
                "The packaged App Server pin is invalid.");
            qualification = qualification with { NativeSha256 = pin.Sha256, NativeVersion = pin.Version };
        }
        var profile = ReadBridge(qualification, _ => { }, requireBridgeOwner: false,
            requireTestedPackage: (nativeUpdate && selectedAppServerSha256 is null) || packagedAppServerSha256 is not null);
        if (selectedAppServerSha256 is not null)
            Require(profile.NativePackage.Sha256 == selectedAppServerSha256, "The selected App Server digest changed.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
        using var connection = new HttpMessageInvoker(handler, disposeHandler: false);
        await using var gateway = Gateway.Start(profile.NativePackage.Executable, profile.Home, profile.Socket);
        using var peer = new ClientWebSocket();
        await peer.ConnectAsync(gateway.Url, connection, timeout.Token);
        using var initialized = await RpcAsync(peer, 1, "initialize", new
        {
            clientInfo = new { name = "codex_app_server_daemon", version = "1.0" },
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

        async Task RequireIdleThreadAsync(string id)
        {
            using var result = await RpcAsync(peer, ++sequence, "thread/read", new { threadId = id, includeTurns = false }, timeout.Token);
            Require(IsIdleUpdateThread(result.RootElement.GetProperty("thread"), id), "A loaded native thread is active or unverified.");
        }

        var before = await ReadLoadedAsync();
        foreach (var id in before)
        {
            await RequireIdleThreadAsync(id);
            if (nativeUpdate)
            {
                using var queue = await RpcAsync(peer, ++sequence, "thread/queue/list", new { threadId = id, limit = 1 }, timeout.Token);
                Require(IsEmptyUpdateQueue(queue.RootElement), "A loaded native thread has queued or unverified work.");
                using var goal = await RpcAsync(peer, ++sequence, "thread/goal/get", new { threadId = id }, timeout.Token);
                Require(IsInactiveUpdateGoal(goal.RootElement, id), "A loaded native thread has an active or unverified goal.");
            }
        }
        var after = await ReadLoadedAsync();
        Require(before.SequenceEqual(after), "The loaded thread inventory changed.");
        if (verifySharedRestartOwner is not null)
        {
            // Manual restart only. A thread can start work without changing the loaded IDs.
            // Finish hashing the selected package before the last lightweight status sweep.
            verifySharedRestartOwner();
            foreach (var id in after) await RequireIdleThreadAsync(id);
            var final = await ReadLoadedAsync();
            Require(after.SequenceEqual(final), "The loaded thread inventory changed during restart.");
        }
        peer.Abort();
    }

    private static bool IsUpdateProbeFailure(Exception error) => error is IOException or InvalidDataException or ArgumentException or InvalidOperationException or
        JsonException or KeyNotFoundException or OperationCanceledException or WebSocketException or
        System.ComponentModel.Win32Exception or UnauthorizedAccessException or System.Net.Sockets.SocketException;

    private static string UpdateFailureMessage(Exception error) => error switch
    {
        LauncherRefusal => error.Message,
        InvalidDataException => error.Message,
        OperationCanceledException => "The application did not respond before the installer timeout.",
        System.ComponentModel.Win32Exception native => $"Windows did not confirm shutdown (Win32 {native.NativeErrorCode}).",
        _ => "Setup could not verify the application owner or its current work."
    };

    private static bool IsIdleUpdateThread(JsonElement thread, string id)
    {
        if (thread.GetProperty("id").GetString() != id) return false;
        var status = thread.GetProperty("status");
        return status.GetProperty("type").GetString() == "idle" &&
            (!status.TryGetProperty("activeFlags", out var flags) || flags.ValueKind == JsonValueKind.Array && flags.GetArrayLength() == 0);
    }

    private static bool IsEmptyUpdateQueue(JsonElement queue) =>
        queue.TryGetProperty("data", out var rows) && rows.ValueKind == JsonValueKind.Array && rows.GetArrayLength() == 0 &&
        queue.TryGetProperty("nextCursor", out var cursor) && cursor.ValueKind == JsonValueKind.Null;

    private static bool IsInactiveUpdateGoal(JsonElement result, string id) =>
        result.TryGetProperty("goal", out var goal) && (goal.ValueKind == JsonValueKind.Null ||
            goal.ValueKind == JsonValueKind.Object && goal.TryGetProperty("threadId", out var thread) && thread.GetString() == id &&
            goal.TryGetProperty("status", out var status) && status.GetString() is "paused" or "complete");
}
