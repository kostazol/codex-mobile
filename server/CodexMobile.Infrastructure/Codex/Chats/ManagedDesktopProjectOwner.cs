using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace CodexMobile.Infrastructure.Codex.Chats;

/// <summary>Verifies the installed shared launcher's current Desktop process for one exact Codex profile.</summary>
[SupportedOSPlatform("windows")]
internal static class ManagedDesktopProjectOwner
{
    private const string PackageFamily = "OpenAI.Codex_2p2nqsd0c76g0";
    private const int MaxEvidenceBytes = 32 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Launch(int Schema, string Settings, string Cli);
    private sealed record Settings(string CodexHome, bool Preview, bool NativeEnabled, bool StartDaemon, string NativeObservationMode);
    private sealed record Qualification(string DescriptorPath);
    private sealed record Evidence<T>(DateTimeOffset Time, T Status);
    private sealed record Owner(int DesktopPid, DateTimeOffset StartedAtUtc, int SessionId);
    private sealed record Connection(string Phase, int DesktopPid);

    public static SharedDesktopProjectOwner? Read(string codexHome)
    {
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!Path.IsPathFullyQualified(local)) throw DesktopProjectToolsTransport.Unavailable();
            var install = Path.Combine(local, "CodexMobile", "Windows");
            var launcherDirectory = Path.Combine(install, "shared-launcher");
            var descriptorPath = Path.Combine(install, "launch.json");
            var settingsPath = Path.Combine(install, "bridge.settings.json");
            var ownerPath = Path.Combine(install, "desktop-owner.json");
            var qualificationPath = Path.Combine(launcherDirectory, "launcher.json");
            var managedRuntime = SamePath(AppContext.BaseDirectory, Path.Combine(install, "runtime"));

            var descriptor = ReadDescriptor(install, descriptorPath, settingsPath, ownerPath, qualificationPath, managedRuntime);
            if (descriptor is null) return null;
            if (descriptor.Schema != 1 || !SamePath(descriptor.Settings, settingsPath) ||
                !SamePath(descriptor.Cli, Path.Combine(install, "app", "CodexMobileBridge.Cli.exe")))
                throw DesktopProjectToolsTransport.Unavailable();
            var settings = ReadEvidence<Settings>(settingsPath);
            if (!Path.IsPathFullyQualified(settings.CodexHome)) throw DesktopProjectToolsTransport.Unavailable();
            if (!SamePath(settings.CodexHome, codexHome))
            {
                if (managedRuntime) throw DesktopProjectToolsTransport.Unavailable();
                return null;
            }

            RequirePlainPath(launcherDirectory);
            var qualification = ReadEvidence<Qualification>(qualificationPath);
            if (settings.Preview || !settings.NativeEnabled || !settings.StartDaemon || settings.NativeObservationMode != "shared" ||
                !SamePath(qualification.DescriptorPath, descriptorPath))
                throw DesktopProjectToolsTransport.Unavailable();

            var ownerReceipt = ReadEvidence<Evidence<Owner>>(ownerPath);
            var connected = ReadEvidence<Evidence<Connection>>(Path.Combine(launcherDirectory, "status.json"));
            var owner = ownerReceipt.Status;
            using var current = Process.GetCurrentProcess();
            if (owner is null || owner.DesktopPid <= 0 || owner.SessionId != current.SessionId ||
                ownerReceipt.Time < owner.StartedAtUtc || connected.Time < owner.StartedAtUtc ||
                connected.Status is not { Phase: "connected" } || connected.Status.DesktopPid != owner.DesktopPid)
                throw DesktopProjectToolsTransport.Unavailable();
            return VerifyProcess(owner, Path.Combine(launcherDirectory, "SharedDesktopLauncher.exe"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or
            Win32Exception or InvalidOperationException or ArgumentException or OverflowException)
        { throw DesktopProjectToolsTransport.Unavailable(); }
    }

    private static Launch? ReadDescriptor(string install, string descriptorPath, string settingsPath, string ownerPath,
        string qualificationPath, bool managedRuntime)
    {
        try
        {
            RequirePlainPath(Path.GetDirectoryName(install)!);
            RequirePlainPath(install);
            return ReadEvidence<Launch>(descriptorPath);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            // A missing installation is normal for an independent shared profile. A missing
            // descriptor in a managed runtime cannot make that runtime trust an ordinary Desktop.
            if (managedRuntime || File.Exists(settingsPath) || File.Exists(ownerPath) || File.Exists(qualificationPath))
                throw DesktopProjectToolsTransport.Unavailable();
            return null;
        }
    }

    private static T ReadEvidence<T>(string path) where T : class
    {
        RequirePlainPath(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = file.Length;
        if (length is <= 0 or > MaxEvidenceBytes) throw DesktopProjectToolsTransport.Unavailable();
        var bytes = new byte[(int)length];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw DesktopProjectToolsTransport.Unavailable();
        return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw DesktopProjectToolsTransport.Unavailable();
    }

    private static void RequirePlainPath(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw DesktopProjectToolsTransport.Unavailable();
    }

    private static bool SamePath(string? actual, string expected) =>
        actual is not null && Path.IsPathFullyQualified(actual) &&
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(actual)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(expected)), StringComparison.OrdinalIgnoreCase);

    private static SharedDesktopProjectOwner VerifyProcess(Owner owner, string launcherImage)
    {
        using var desktop = Process.GetProcessById(owner.DesktopPid);
        using var launcher = Process.GetProcessById(ParentOf(owner.DesktopPid));
        using var currentUser = WindowsIdentity.GetCurrent();
        var desktopBirth = desktop.StartTime.ToUniversalTime();
        if (desktopBirth != owner.StartedAtUtc.UtcDateTime || desktop.SessionId != owner.SessionId ||
            !string.Equals(Path.GetFileName(desktop.MainModule?.FileName), "ChatGPT.exe", StringComparison.OrdinalIgnoreCase) ||
            !IsCodexPackage(desktop.SafeHandle) || launcher.SessionId != owner.SessionId || launcher.StartTime.ToUniversalTime() > desktopBirth ||
            !SamePath(launcher.MainModule?.FileName, launcherImage) || currentUser.User is not { } expectedUser ||
            !OwnedBy(desktop, expectedUser) || !OwnedBy(launcher, expectedUser) || desktop.HasExited || launcher.HasExited)
            throw DesktopProjectToolsTransport.Unavailable();
        return new(owner.DesktopPid, desktopBirth, owner.SessionId);
    }

    private static bool IsCodexPackage(SafeProcessHandle process)
    {
        uint length = 128;
        var family = new StringBuilder((int)length);
        return GetPackageFamilyName(process, ref length, family) == 0 &&
            string.Equals(family.ToString(), PackageFamily, StringComparison.OrdinalIgnoreCase);
    }

    private static bool OwnedBy(Process process, SecurityIdentifier expectedUser)
    {
        const uint tokenQuery = 0x0008;
        if (!OpenProcessToken(process.SafeHandle, tokenQuery, out var token)) return false;
        using (token)
        using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
            return identity.User is { } user && expectedUser.Equals(user);
    }

    private static int ParentOf(int desktopPid)
    {
        const uint processSnapshot = 0x00000002;
        using var snapshot = CreateToolhelp32Snapshot(processSnapshot, 0);
        var row = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (!snapshot.IsInvalid && Process32FirstW(snapshot, ref row))
        {
            do
            {
                if (row.Id == desktopPid && row.ParentId is > 0 and <= int.MaxValue) return (int)row.ParentId;
            }
            while (Process32NextW(snapshot, ref row));
        }
        throw DesktopProjectToolsTransport.Unavailable();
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

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry row);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry row);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackageFamilyName(SafeProcessHandle process, ref uint length, StringBuilder family);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
}
