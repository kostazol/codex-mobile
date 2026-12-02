using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Codex;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Fail-closed startup while native transports are being migrated.</summary>
public sealed class DisconnectedSource : ICodexSource
{
    public Capabilities Capabilities => new();
    public SourceHealth Health => new("not-configured", "migration_incomplete");
    public Task<string> IdentityAsync(CancellationToken cancellationToken) => Task.FromException<string>(
        new ApiFault(503, "migration_incomplete", "This isolated C# candidate has not passed native adapter parity. Continue using the existing server.", true));
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
