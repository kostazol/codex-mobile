using System.Net;
using CodexMobile.Contracts;
using CodexMobile.Infrastructure.Persistence;

namespace CodexMobile.Server.Hosting;

public enum ServerDeploymentMode { Preview, Production }
public sealed record ServerDeploymentTarget(string StateDirectory, int Port);

public sealed class ServerSettings
{
    public ServerDeploymentMode DeploymentMode { get; init; } = ServerDeploymentMode.Preview;
    public ServerDeploymentTarget? ProductionTarget { get; init; }
    public string StateDirectory { get; init; } = "";
    public int Port { get; init; } = 8790;
    public string[] ProtectedStateDirectories { get; init; } = [];
    public int[] ProtectedPorts { get; init; } = [8787, 8789];
    public bool Maintenance { get; init; } = true;
    public string? PushRelay { get; init; }
    public string? PublicOrigin { get; init; }
    public bool HostControlEnabled { get; init; }
    public MobileListenerOptions? MobileListener { get; init; }

    public void Validate()
    {
        if (!Enum.IsDefined(DeploymentMode)) throw new InvalidDataException("Unknown server deployment mode.");
        var production = DeploymentMode == ServerDeploymentMode.Production;
        if (Port is < 1024 or > 65535 || !production && (ProtectedPorts.Contains(Port) || Port is 8787 or 8789))
            throw new InvalidDataException("Choose an independent preview port.");
        var root = PrivateDirectory.Normalize(StateDirectory);
        if (Path.GetPathRoot(root) == root || ProtectedStateDirectories.Length < 2)
            throw new InvalidDataException("Explicit production and tray state exclusions are required.");
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (production)
        {
            // Local, explicitly staged target only. This is not cutover approval;
            // deployment tooling separately checks acceptance and user consent.
            if (ProductionTarget is not { } target || target.Port != Port || !string.Equals(PrivateDirectory.Normalize(target.StateDirectory), root, comparison))
                throw new InvalidDataException("Production requires its exact declared state and port target.");
        }
        else if (ProductionTarget is not null) throw new InvalidDataException("Preview cannot declare a production target.");
        if (ProtectedStateDirectories.Any(directory => PrivateDirectory.Overlaps(root, directory) && !(production && string.Equals(root, PrivateDirectory.Normalize(directory), comparison))))
            throw new InvalidDataException("State overlaps another protected deployment.");
        if (!string.IsNullOrEmpty(PushRelay)) CodexMobile.Core.Push.PushBridge.ValidateRelay(PushRelay);
        if (PublicOrigin is not null && AddressProofOrigin.Normalize(PublicOrigin, allowLoopbackHttp: !production) is null)
            throw new InvalidDataException("Set the public phone address to a valid HTTPS origin.");
        MobileListener?.Validate();
    }
    public string Url => $"http://{IPAddress.Loopback}:{Port}";
}
