using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

internal static partial class Program
{
    private static async Task<bool> WaitForSharedRestartAsync(Process desktop, Task exited, SecurityIdentifier user,
        AppPackage package, Qualification qualification, Gateway gateway, HttpClient http, HttpMessageInvoker connection)
    {
        while (!exited.IsCompleted)
        {
            try
            {
                if (!await SharedRestartRequest.WaitAsync(desktop.Id, desktop.StartTime.ToUniversalTime(), exited,
                    pid => IsInstalledBridgeClient(pid, desktop.SessionId, user))) continue;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
            {
                // A missing control endpoint must not tear down the gateway serving an open Desktop.
                return false;
            }

            var closing = false;
            try
            {
                var bridge = ReadBridge(qualification, _ => { });
                var accepted = gateway.AcceptedConnections;
                DesktopOwner VerifyOwner()
                {
                    var owner = ObserveDesktopOwner(package, user);
                    if (owner is null || desktop.HasExited || owner.Id != desktop.Id ||
                        owner.StartedAtUtc != desktop.StartTime.ToUniversalTime() || owner.SessionId != desktop.SessionId ||
                        gateway.AcceptedConnections != accepted || gateway.ActiveConnections == 0 || gateway.ActiveProxyProcesses == 0)
                        throw new LauncherRefusal("Не удалось подтвердить, что этот Desktop открыт в общем режиме.");
                    using var receipt = ReadDesktopEvidence(DesktopOwnerPath);
                    using var status = ReadDesktopEvidence(StatusPath);
                    Require(receipt?.RootElement.GetProperty("status") is { } recorded &&
                        recorded.GetProperty("desktopPid").GetInt32() == owner.Id &&
                        recorded.GetProperty("sessionId").GetInt32() == owner.SessionId &&
                        recorded.GetProperty("startedAtUtc").GetDateTime().ToUniversalTime() == owner.StartedAtUtc &&
                        status?.RootElement.GetProperty("status") is { } launch &&
                        launch.GetProperty("phase").GetString() == "connected" &&
                        launch.GetProperty("supportsSharedRestart").GetBoolean() &&
                        launch.GetProperty("desktopPid").GetInt32() == owner.Id &&
                        launch.GetProperty("desktopVersion").GetString() == package.Version,
                        "Не удалось подтвердить сведения об общем сеансе Desktop.");
                    return owner;
                }

                async Task RequireIdleAsync()
                {
                    Require(await FindDesktopAsync() == package, "Установленный ChatGPT Desktop изменился.");
                    RequireRegisteredAppExecLink(DesktopApplicationAlias(package));
                    RequireUnchangedBridge(qualification, bridge);
                    await VerifyBridgeAsync(http, bridge);
                    // A probe must never count as a live connection from the Desktop being checked.
                    await using (var probe = Gateway.Start(bridge.NativePackage.Executable, bridge.Home, bridge.Socket))
                        await PreflightAsync(probe, bridge, connection);
                    try
                    {
                        var probeProfile = ReadVerifiedProbeProfile(ReadInstalledUpdateQualification(),
                            requireTestedPackage: false, selectedAppServerSha256: bridge.NativePackage.Sha256);
                        await RequireNativeIdleAsync(probeProfile, requirePendingWorkIdle: true,
                            verifySharedRestartOwner: () => RequireUnchangedBridge(qualification, bridge));
                    }
                    catch (Exception error) when (IsUpdateProbeFailure(error))
                    {
                        throw new LauncherRefusal("Есть незавершённая работа или не удалось проверить состояние Bridge, чатов, очередей и целей. Повторите перезапуск позже.", error);
                    }
                }

                async Task VerifyExitAsync()
                {
                    await WaitForDesktopExitAsync(package, "Windows не подтвердила выход из ChatGPT Desktop.");
                    Require(desktop.HasExited && await FindDesktopAsync() == package, "Состояние ChatGPT Desktop изменилось.");
                    RequireUnchangedBridge(qualification, bridge);
                }

                // A natural exit while the prompt is open must release the launcher lease without a reply.
                if (await SharedRestartRequest.RunAsync(VerifyOwner, () => Task.Run(ConfirmSharedRestart), exited, RequireIdleAsync,
                    target =>
                    {
                        closing = true;
                        DesktopRestartManager.Shutdown(target.Id, target.StartedAtUtc, target.SessionId);
                    }, VerifyExitAsync))
                    return true;
            }
            catch (Exception error)
            {
                // The original gateway must keep serving the current owner after a refusal or a veto.
                var message = error is LauncherRefusal refusal ? refusal.Message :
                    "Не удалось подтвердить безопасный перезапуск ChatGPT Desktop. Проверьте состояние приложения.";
                if (!exited.IsCompleted) await Task.WhenAny(exited, Task.Run(() => Show(message)));
                else if (closing) Show(message);
            }
        }
        return false;
    }

    private static bool IsInstalledBridgeClient(int pid, int session, SecurityIdentifier user)
    {
        try
        {
            using var client = Process.GetProcessById(pid);
            return !client.HasExited && client.SessionId == session && OwnedBy(client, user) &&
                client.MainModule?.FileName is { } image &&
                PathEquals(image, Path.Combine(ManagedWindowsRoot, "app", "CodexMobileBridge.exe"));
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }

    private static bool ConfirmSharedRestart()
    {
        const uint yesNoQuestion = 0x24, defaultNo = 0x100, setForeground = 0x10000;
        return MessageBoxW(IntPtr.Zero,
            "Перезапустить ChatGPT Desktop в общем режиме?\n\n" +
            "Сохраните изменения и завершите работу во всех чатах. Bridge проверит активность, попросит Windows закрыть Desktop и снова откроет его.",
            WindowTitle, yesNoQuestion | defaultNo | setForeground) == 6;
    }
}
