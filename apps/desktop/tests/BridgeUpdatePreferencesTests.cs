using CodexMobile.Host;

internal static partial class Program
{
    private static Task UpdateDownloadPreference()
    {
        var directory = Directory.CreateTempSubdirectory("codex-update-preferences-");
        var settings = Path.Combine(directory.FullName, "bridge.settings.json");
        var preferences = Path.Combine(directory.FullName, "bridge.update-preferences.json");
        try
        {
            File.WriteAllText(settings, "{}");

            Check(BridgeUpdatePreferences.Load(settings), "Existing profiles must default to background downloads.");
            BridgeUpdatePreferences.Save(settings, false);
            Check(!BridgeUpdatePreferences.Load(settings), "The opt-out did not persist.");
            BridgeUpdatePreferences.Save(settings, true);
            Check(BridgeUpdatePreferences.Load(settings), "Re-enabling downloads did not replace the opt-out.");
            Check(File.ReadAllText(settings) == "{}" && directory.GetFiles().Length == 2,
                "The update preference altered the Bridge profile or left a staged file.");

            File.WriteAllText(preferences, "invalid");
            Check(!BridgeUpdatePreferences.Load(settings), "An invalid stored preference enabled an automatic download.");
        }
        finally
        {
            File.Delete(settings);
            File.Delete(preferences);
            directory.Delete();
        }
        return Task.CompletedTask;
    }
}
