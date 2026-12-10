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
        var (attributes, tag) = WindowsFileReparsePoint.Read(alias);
        Require((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.ReparsePoint &&
            tag == AppExecLinkTag, "Псевдоним установленного приложения не зарегистрирован Windows как AppExecLink.");
    }
}
