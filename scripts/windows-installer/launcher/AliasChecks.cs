using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Xml.Linq;

internal static partial class Program
{
    private const string ExecutionAlias = "chatgpt-desktop.exe";
    private const uint AppExecLinkTag = 0x8000001B;

    private static string RegisteredDesktopAlias(XElement application)
    {
        XNamespace uap3 = "http://schemas.microsoft.com/appx/manifest/uap/windows10/3";
        XNamespace desktop = "http://schemas.microsoft.com/appx/manifest/desktop/windows10";
        var qualified = application.Elements().SingleOrDefault(element => element.Name.LocalName == "Extensions")?
            .Elements(uap3 + "Extension")
            .Where(extension => (string?)extension.Attribute("Category") == "windows.appExecutionAlias"
                && extension.Attribute("Executable") is null && extension.Attribute("EntryPoint") is null)
            .Elements(uap3 + "AppExecutionAlias")
            .Elements(desktop + "ExecutionAlias")
            .Count(alias => (string?)alias.Attribute("Alias") == ExecutionAlias) == 1;
        Require(qualified, "Манифест установленного Codex Desktop не содержит нужный псевдоним приложения.");

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Require(Path.IsPathFullyQualified(local), "Не найдена папка текущего пользователя для псевдонима приложения.");
        return Path.Combine(local, "Microsoft", "WindowsApps", PackageFamily, ExecutionAlias);
    }

    private static void RequireRegisteredAppExecLink(string alias)
    {
        var handle = FindFirstFileW(alias, out var data);
        if (handle == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            Require((data.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.ReparsePoint
                && data.ReparseTag == AppExecLinkTag,
                "Псевдоним установленного приложения не зарегистрирован Windows как AppExecLink.");
        }
        finally { _ = FindClose(handle); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindData
    {
        public FileAttributes Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint SizeHigh;
        public uint SizeLow;
        public uint ReparseTag;
        public uint Reserved;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string FileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string AlternateFileName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr FindFirstFileW(string name, out FindData data);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr handle);
}
