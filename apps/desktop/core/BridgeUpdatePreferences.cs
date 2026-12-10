namespace CodexMobile.Host;

public static class BridgeUpdatePreferences
{
    public static bool Load(string settingsFile)
    {
        try
        {
            var path = PreferencePath(settingsFile);
            CheckFile(path);
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (input.Length != 4) return false;
            Span<byte> value = stackalloc byte[4];
            input.ReadExactly(value);
            return value.SequenceEqual("true"u8);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    public static void Save(string settingsFile, bool enabled)
    {
        var path = PreferencePath(settingsFile);
        CheckFile(path);
        var staged = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var created = false;
        try
        {
            using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                output.Write(enabled ? "true"u8 : "false"u8);
                output.Flush(flushToDisk: true);
            }
            CheckFile(path);
            File.Move(staged, path, overwrite: true);
            created = false;
        }
        finally
        {
            if (created)
                try { File.Delete(staged); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string PreferencePath(string settingsFile)
    {
        if (!Path.IsPathFullyQualified(settingsFile) || settingsFile.Any(char.IsControl))
            throw new InvalidOperationException("The Bridge settings path must be absolute.");
        var directory = Path.GetDirectoryName(Path.GetFullPath(settingsFile))!;
        HostSettings.RejectLinkedAncestors(directory);
        return Path.Combine(directory, "bridge.update-preferences.json");
    }

    private static void CheckFile(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new IOException("Bridge update preferences require a regular file.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }
}
