using CodexMobile.Contracts;

namespace CodexMobile.Core.Codex;

public sealed record SourceHealth(string Phase, string? Error);
public interface ICodexSource : IAsyncDisposable
{
    Capabilities Capabilities { get; }
    SourceHealth Health { get; }
    Task<string> IdentityAsync(CancellationToken cancellationToken);
}
