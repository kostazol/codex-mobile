using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeCodexSource : IChatLifecycleSource
{
    public Task<ThreadSummary> CreateThreadAsync(CreateThreadRequest request, CommandContext authority, CancellationToken ct) => chats?.CreateThreadAsync(request, authority, ct) ?? Task.FromException<ThreadSummary>(new ApiFault(501, "not_supported", "Update the PC backend to create project chats."));
    public Task RenameThreadAsync(string id, RenameThreadRequest request, CommandContext authority, CancellationToken ct) => chats?.RenameThreadAsync(id, request, authority, ct) ?? Task.FromException(new ApiFault(501, "not_supported", "Update the PC backend to rename chats."));
    public Task<string> ThreadNameAsync(string id, string epoch, CancellationToken ct) => chats?.ThreadNameAsync(id, epoch, ct) ?? Task.FromException<string>(new ApiFault(501, "not_supported", "Chat names are unavailable."));
    public Task<ThreadSummary> BranchThreadAsync(string id, BranchRequest request, BranchCheckpoints checkpoints, ThreadSummary? known, CommandContext authority, CancellationToken ct) => chats?.BranchThreadAsync(id, request, checkpoints, known, authority, ct) ?? Task.FromException<ThreadSummary>(new ApiFault(501, "not_supported", "Update the PC backend to branch from messages."));
    public void InvalidateChats(string epoch) => chats?.InvalidateChats(epoch);
}
