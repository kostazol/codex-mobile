internal static partial class Program
{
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

    private static async Task RequireUpdateNativeIdleAsync(bool nativeUpdate, string? packagedAppServerSha256,
        string? selectedAppServerSha256)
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
        var profile = ReadVerifiedProbeProfile(qualification,
            (nativeUpdate && selectedAppServerSha256 is null) || packagedAppServerSha256 is not null, selectedAppServerSha256);
        await RequireNativeIdleAsync(profile, requirePendingWorkIdle: nativeUpdate);
    }

    private static string UpdateFailureMessage(Exception error) => error switch
    {
        LauncherRefusal => error.Message,
        InvalidDataException => error.Message,
        OperationCanceledException => "The application did not respond before the installer timeout.",
        System.ComponentModel.Win32Exception native => $"Windows did not confirm shutdown (Win32 {native.NativeErrorCode}).",
        _ => "Setup could not verify the application owner or its current work."
    };
}
