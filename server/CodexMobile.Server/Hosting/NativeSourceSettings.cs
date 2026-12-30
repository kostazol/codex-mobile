using CodexMobile.Infrastructure.Codex;

namespace CodexMobile.Server.Hosting;

public sealed class NativeSourceSettings
{
    public const string LocalCodexLbMode = "local-codex-lb";
    public bool Enabled { get; init; }
    public bool StartDaemon { get; init; }
    public string CodexExecutable { get; init; } = "";
    public string CodexHome { get; init; } = "";
    public string ObservationMode { get; init; } = "desktop";
    public string AccountMode { get; init; } = "chatgpt";
    internal bool SharedManagedProfile => Enabled && ObservationMode == "shared" && StartDaemon &&
        Path.IsPathFullyQualified(CodexExecutable) && Path.IsPathFullyQualified(CodexHome) &&
        ManagedCodexExecutable.UsesManagedPackage(CodexExecutable, CodexHome);
    public void Validate()
    {
        if (AccountMode is not ("chatgpt" or LocalCodexLbMode) || AccountMode == LocalCodexLbMode && !SharedManagedProfile)
            throw new InvalidDataException("Local codex-lb identity requires the shared profile and its managed Codex App Server.");
        if (!Enabled) return;
        if (!Path.IsPathFullyQualified(CodexExecutable) || CodexExecutable.Any(char.IsControl) ||
            !Path.IsPathFullyQualified(CodexHome) || !Directory.Exists(CodexHome) || CodexHome.Any(char.IsControl) ||
            ObservationMode is not ("desktop" or "session" or "shared") || ObservationMode == "shared" && !StartDaemon ||
            !ManagedCodexExecutable.UsesManagedPackage(CodexExecutable, CodexHome) && !File.Exists(CodexExecutable))
            throw new InvalidDataException("Native access requires an existing absolute Codex executable, explicit profile and a supported observation mode. Shared Desktop requires the managed App Server.");
    }
}
