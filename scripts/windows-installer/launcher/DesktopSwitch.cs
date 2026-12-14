using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;

internal static partial class Program
{
    private static bool IsInstalledLauncher(Qualification qualification) =>
        PathEquals(Path.TrimEndingDirectorySeparator(InstallDirectory), Path.Combine(ManagedWindowsRoot, "shared-launcher")) &&
        PathEquals(qualification.DescriptorPath, Path.Combine(ManagedWindowsRoot, "launch.json"));

    private static void RequireInstalledDesktopSwitch(Qualification qualification) =>
        Require(IsInstalledLauncher(qualification), "Переключение доступно из установленного PC Bridge.");

    private static void RequireUnchangedBridge(Qualification qualification, BridgeProfile expected)
    {
        var current = Read<Qualification>(Path.Combine(InstallDirectory, "launcher.json"));
        Require(current == qualification && ReadBridge(current, _ => { }) == expected,
            "Установленный Bridge или App Server изменился. Повтори проверку перед запуском Desktop.");
    }

    private static void RecordSharedDesktopOwner(Process process, int expectedSession)
    {
        try
        {
            if (process.SessionId == expectedSession)
                TryWriteStatus(DesktopOwnerPath, new { desktopPid = process.Id, startedAtUtc = process.StartTime.ToUniversalTime(), sessionId = expectedSession });
        }
        // The launch reservation remains a safety fence if the process has already ended or its identity cannot be refreshed.
        catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
    }

    private static void RequireOrdinaryDesktop(DesktopOwner owner)
    {
        const string message = "Этот Codex Desktop ранее был запущен через общий режим. Заверши его через «Выход» перед новым запуском.";
        Require(!IsSharedDesktop(owner, InstallDirectory), message);
    }

    private static DesktopOwner ObserveOrdinaryDesktop(AppPackage package, SecurityIdentifier expectedUser) =>
        ObserveDesktopOwner(package, expectedUser)
        ?? throw new LauncherRefusal("Не удалось выделить один процесс обычного Codex Desktop.");

    private static bool ConfirmDesktopSwitch()
    {
        const uint yesNoQuestion = 0x24;
        const uint defaultNo = 0x100;
        const uint setForeground = 0x10000;
        return MessageBoxW(IntPtr.Zero,
            "Bridge попросит Windows штатно закрыть обычный ChatGPT Desktop и затем откроет его в общем режиме.\n\n" +
            "Проверь, что работа во всех чатах завершилась и изменения сохранены. Выбери «Да», только если приложение можно закрыть.",
            WindowTitle, yesNoQuestion | defaultNo | setForeground) == 6;
    }
}
