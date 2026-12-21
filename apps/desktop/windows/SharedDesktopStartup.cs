using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CodexMobile.Bridge;

internal enum SharedDesktopStartupState { Off, On, BlockedByWindows, Unavailable }

internal sealed class SharedDesktopStartup(string startupFolder, string launcherDirectory, Func<string, bool> isBlocked)
{
    internal const string ShortcutName = "Codex Desktop - Shared App Server.lnk";
    private const string Arguments = "--logon";
    private string ShortcutPath => Path.IsPathFullyQualified(startupFolder)
        ? Path.Combine(startupFolder, ShortcutName)
        : throw new InvalidOperationException("Current-user Startup folder is unavailable.");
    private string LauncherPath => Path.Combine(launcherDirectory, "SharedDesktopLauncher.exe");

    internal static SharedDesktopStartup ForInstalledProfile(string settingsFile) => new(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsFile))!, "shared-launcher"),
        WindowsBlocksStartup);

    public SharedDesktopStartupState Read()
    {
        try
        {
            if (!ReadRegistration()) return SharedDesktopStartupState.Off;
            CodexLauncher.RequireLauncherFiles(launcherDirectory);
            return isBlocked(ShortcutName) ? SharedDesktopStartupState.BlockedByWindows : SharedDesktopStartupState.On;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or COMException or System.Security.SecurityException)
        {
            return SharedDesktopStartupState.Unavailable;
        }
    }

    public void SetEnabled(bool enabled)
    {
        var path = ShortcutPath;
        if (ReadRegistration())
        {
            if (!enabled) File.Delete(path);
            return;
        }
        if (!enabled) return;

        CodexLauncher.RequireLauncherFiles(launcherDirectory);
        Directory.CreateDirectory(startupFolder);
        var temporary = Path.Combine(startupFolder, $".cd-{Path.GetRandomFileName()}.lnk");
        try
        {
            WithShortcut(temporary, shortcut =>
            {
                shortcut.TargetPath = LauncherPath;
                shortcut.Arguments = Arguments;
                shortcut.WorkingDirectory = launcherDirectory;
                shortcut.Description = "Start ChatGPT Desktop in shared mode at Windows sign-in";
                shortcut.Save();
                return true;
            });
            RequireOwned(temporary);
            try { File.Move(temporary, path); }
            catch (IOException) when (ReadRegistration()) { }
        }
        finally { File.Delete(temporary); }
    }

    private bool ReadRegistration()
    {
        var path = ShortcutPath;
        try { RequireOwned(path); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        return true;
    }

    private void RequireOwned(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
            new FileInfo(path).Length is <= 0 or > 32768 ||
            !WithShortcut(path, shortcut =>
                LauncherPath.Equals((string)shortcut.TargetPath, StringComparison.OrdinalIgnoreCase) &&
                Arguments.Equals((string)shortcut.Arguments, StringComparison.Ordinal) &&
                launcherDirectory.Equals((string)shortcut.WorkingDirectory, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Another or unreadable item owns the shared Desktop startup entry.");
    }

    private static bool WithShortcut(string path, Func<dynamic, bool> action)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
        try
        {
            dynamic shortcut = shell.CreateShortcut(path);
            try { return action(shortcut); }
            finally { Marshal.FinalReleaseComObject(shortcut); }
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    private static bool WindowsBlocksStartup(string shortcutName)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder");
        return key?.GetValue(shortcutName) switch
        {
            null => false,
            byte[] { Length: > 0 } value => value[0] is 3 or 7,
            _ => throw new InvalidOperationException("Windows startup approval has an unknown format.")
        };
    }
}
