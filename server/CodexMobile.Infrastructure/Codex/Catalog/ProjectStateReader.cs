using System.Text.Json;

namespace CodexMobile.Infrastructure.Codex.Catalog;

public interface IProjectStateReader
{
    string ProfileHome { get; }
    Task<JsonElement> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>Read-only Desktop membership data. Never creates, secures or rewrites the profile.</summary>
public sealed class ProjectStateReader(string profileHome) : IProjectStateReader
{
    public string ProfileHome { get; } = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileHome));
    public Task<JsonElement> ReadAsync(CancellationToken cancellationToken) =>
        DesktopProfileState.ReadAsync(Path.Combine(ProfileHome, DesktopProfileState.LegacyFile), queue: false, 8 * 1024 * 1024, cancellationToken);
}
