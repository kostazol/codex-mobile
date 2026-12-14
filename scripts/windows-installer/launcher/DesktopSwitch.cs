using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

internal static partial class Program
{
    private static string ManagedWindowsRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexMobile", "Windows");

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

    private static bool IsSharedDesktop(DesktopOwner owner, string launcherDirectory, Process? verifiedLauncher = null)
    {
        using var shared = ReadDesktopEvidence(DesktopOwnerPath);
        if (shared is not null)
        {
            var data = shared.RootElement.GetProperty("status");
            if (data.GetProperty("sessionId").GetInt32() == owner.SessionId)
            {
                if (data.TryGetProperty("desktopPid", out var pid))
                {
                    if (pid.GetInt32() == owner.Id && data.GetProperty("startedAtUtc").GetDateTime().ToUniversalTime() == owner.StartedAtUtc)
                        return true;
                }
                else if (data.GetProperty("launcherPid").GetInt32() == owner.ParentId &&
                    data.GetProperty("launcherStartedAtUtc").GetDateTime().ToUniversalTime() <= owner.StartedAtUtc)
                {
                    var delay = owner.StartedAtUtc - shared.RootElement.GetProperty("time").GetDateTimeOffset().UtcDateTime;
                    if (delay >= TimeSpan.Zero && delay <= TimeSpan.FromSeconds(15)) return true;
                }
            }
        }

        var statusPath = Path.Combine(launcherDirectory, "status.json");
        using var legacy = ReadDesktopEvidence(statusPath);
        if (legacy is not null)
        {
            var data = legacy.RootElement.GetProperty("status");
            if (data.GetProperty("phase").GetString() is "connected" or "connection-not-confirmed" &&
                data.TryGetProperty("desktopPid", out var pid) && pid.GetInt32() == owner.Id)
            {
                var recordedAt = legacy.RootElement.GetProperty("time").GetDateTimeOffset().UtcDateTime;
                if (recordedAt >= owner.StartedAtUtc && File.GetLastWriteTimeUtc(statusPath) >= owner.StartedAtUtc) return true;
            }
        }

        if (verifiedLauncher is not null)
            return owner.ParentId == verifiedLauncher.Id && !verifiedLauncher.HasExited &&
                verifiedLauncher.SessionId == owner.SessionId && verifiedLauncher.StartTime.ToUniversalTime() <= owner.StartedAtUtc;

        var launchers = Process.GetProcessesByName("SharedDesktopLauncher");
        try
        {
            var parent = launchers.SingleOrDefault(process => process.Id == owner.ParentId);
            if (parent is not null && parent.SessionId == owner.SessionId && parent.StartTime.ToUniversalTime() <= owner.StartedAtUtc)
            {
                var image = parent.MainModule?.FileName;
                return image is null || PathEquals(image, Path.Combine(launcherDirectory, "SharedDesktopLauncher.exe"));
            }
        }
        catch (InvalidOperationException) when (launchers.All(process => process.Id != owner.ParentId || process.HasExited)) { }
        finally { foreach (var launcher in launchers) launcher.Dispose(); }
        return false;
    }

    private static JsonDocument? ReadDesktopEvidence(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            Require(file.Length is > 0 and <= 32768, "Не удалось прочитать данные о предыдущем запуске Codex Desktop.");
            return JsonDocument.Parse(file);
        }
        catch (FileNotFoundException) { return null; }
    }

    private static DesktopOwner ObserveOrdinaryDesktop(AppPackage package, SecurityIdentifier expectedUser) =>
        ObserveDesktopOwner(package, expectedUser)
        ?? throw new LauncherRefusal("Не удалось выделить один процесс обычного Codex Desktop.");

    private static DesktopOwner? ObserveDesktopOwner(AppPackage package, SecurityIdentifier expectedUser,
        Func<DesktopOwner, bool>? inScope = null)
    {
        var executable = Path.Combine(package.InstallLocation, "app", "ChatGPT.exe");
        var familyPrefix = Path.Combine(Path.GetDirectoryName(package.InstallLocation)!, "OpenAI.Codex_");
        using var current = Process.GetCurrentProcess();
        var session = current.SessionId;
        var parents = ReadProcessParents();
        var rows = new Dictionary<int, DesktopOwner>();
        var processes = Process.GetProcessesByName("ChatGPT");
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (process.SessionId != session) continue;
                    var image = process.MainModule?.FileName;
                    Require(image is not null, "Не удалось определить процесс ChatGPT Desktop. Закрой приложение через «Выход» и повтори запуск.");
                    if (!image!.StartsWith(familyPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    Require(PathEquals(image, executable) && parents.ContainsKey(process.Id),
                        "Обнаружен другой или изменившийся процесс Codex Desktop. Закрой приложение через «Выход» и повтори запуск.");
                    Require(OwnedBy(process, expectedUser), "Не удалось подтвердить, что Codex Desktop принадлежит текущему пользователю.");
                    rows.Add(process.Id, new(process.Id, process.StartTime.ToUniversalTime(), session, parents[process.Id]));
                }
                catch (InvalidOperationException) when (process.HasExited) { }
                catch (Win32Exception error)
                {
                    throw new LauncherRefusal("Не удалось подтвердить владельца Codex Desktop. Закрой приложение через «Выход» и повтори запуск.", error);
                }
            }
        }
        finally { foreach (var process in processes) process.Dispose(); }

        var owners = DesktopRestartManager.FindOwnerCandidates(rows, inScope);
        Require(owners.Length <= 1, inScope is null
            ? "Не удалось выделить один процесс Codex Desktop в текущем сеансе."
            : "Setup found multiple Desktop processes that match the installed shared launcher.");
        return owners.SingleOrDefault();
    }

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

    private static async Task WaitForDesktopExitAsync(AppPackage package,
        string failureMessage = "Codex Desktop остался открыт. Заверши его через «Выход» и повтори запуск в общем режиме.")
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            while (DesktopRunning(package.InstallLocation)) await Task.Delay(150, timeout.Token);
        }
        catch (OperationCanceledException error)
        {
            throw new LauncherRefusal(failureMessage, error);
        }
    }

    private static bool OwnedBy(Process process, SecurityIdentifier expectedUser)
    {
        if (!OpenProcessToken(process.SafeHandle, 0x0008, out var token)) throw new Win32Exception(Marshal.GetLastWin32Error());
        using (token)
        using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
            return identity.User is { } user && expectedUser.Equals(user);
    }

    private static Dictionary<int, int> ReadProcessParents()
    {
        using var snapshot = CreateToolhelp32Snapshot(0x00000002, 0);
        if (snapshot.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var row = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (!Process32FirstW(snapshot, ref row)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var result = new Dictionary<int, int>();
        do { result[(int)row.Id] = (int)row.ParentId; }
        while (Process32NextW(snapshot, ref row));
        var error = Marshal.GetLastWin32Error();
        if (error != 18) throw new Win32Exception(error);
        return result;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint Id;
        public UIntPtr DefaultHeap;
        public uint ModuleId;
        public uint Threads;
        public uint ParentId;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Image;
    }

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry row);

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry row);

    [DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
}
