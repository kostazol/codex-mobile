using CodexMobile.Core;
using CodexMobile.Core.Commands;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeCodexSource : IChatArchiveSource
{
    public Task EnsureArchiveReadyAsync(string id, CommandContext authority, CancellationToken ct) => archive?.EnsureArchiveReadyAsync(id, authority, ct)
        ?? Task.FromException(new ApiFault(501, "not_supported", "Update the PC server to archive chats."));
    public Task ArchiveThreadAsync(string id, CommandContext authority, CancellationToken ct) => archive?.ArchiveThreadAsync(id, authority, ct)
        ?? Task.FromException(new ApiFault(501, "not_supported", "Update the PC server to archive chats."));
    public Task<bool?> IsArchivedAsync(string id, string epoch, CancellationToken ct) => archive?.IsArchivedAsync(id, epoch, ct)
        ?? Task.FromResult<bool?>(null);
}
