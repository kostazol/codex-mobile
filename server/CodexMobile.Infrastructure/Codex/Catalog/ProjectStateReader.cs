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
    public async Task<JsonElement> ReadAsync(CancellationToken cancellationToken)
    {
        const int maximum = 8 * 1024 * 1024;
        await using var input = new FileStream(Path.Combine(ProfileHome, ".codex-global-state.json"), new FileStreamOptions
        { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.ReadWrite | FileShare.Delete, Options = FileOptions.Asynchronous | FileOptions.SequentialScan });
        if (input.Length > maximum) throw new InvalidDataException("Desktop project state exceeds its audited bound.");
        using var bytes = new MemoryStream(); var buffer = new byte[65536];
        while (true)
        {
            var count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false); if (count == 0) break;
            if (bytes.Length + count > maximum) throw new InvalidDataException("Desktop project state exceeds its audited bound.");
            bytes.Write(buffer, 0, count);
        }
        using var document = JsonDocument.Parse(bytes.GetBuffer().AsMemory(0, (int)bytes.Length), new JsonDocumentOptions { MaxDepth = 128 });
        return document.RootElement.Clone();
    }
}
