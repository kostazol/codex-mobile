using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Queues;

namespace CodexMobile.Infrastructure.Codex;

public sealed partial class NativeCodexSource : IChatMessageSource, IChatQueueSource, IChatStopSource
{
    private static ApiFault ChatUnavailable() => new(501, "not_supported", "Update the PC backend to use message and queue commands.");
    public Task<CommandAction> SendAsync(string id, MessageRequest message, ResolvedUpload[] files, CommandContext authority, bool idleOnly, CancellationToken ct) => messages?.SendAsync(id, message, files, authority, idleOnly, ct) ?? Task.FromException<CommandAction>(ChatUnavailable());
    public Task<bool> QueueReadyAsync(string id, string epoch, CancellationToken ct) => messages?.QueueReadyAsync(id, epoch, ct) ?? Task.FromException<bool>(ChatUnavailable());
    public async Task StopAsync(string id, CommandContext authority, CancellationToken ct) { if (messages is null) throw ChatUnavailable(); _ = await messages.StopAsync(id, authority, ct).ConfigureAwait(false); }
    public Task<QueuePage> ReadQueueAsync(string id, string epoch, CancellationToken ct) => queues?.ReadAsync(id, epoch, ct) ?? Task.FromException<QueuePage>(ChatUnavailable());
    public async Task<QueuePage> ReadDisplayQueueAsync(string id, string epoch, CancellationToken ct)
    {
        if (queues is null) throw ChatUnavailable();
        var scope = context.Capture(epoch);
        try { return await queues.ReadAsync(id, epoch, ct, allowRecoveryPreview: true).ConfigureAwait(false); }
        catch (ApiFault fault) when (archive is not null && fault.Code == "codex_read_failed")
        {
            if (await archive.ReadArchiveStateAsync(id, scope, ct).ConfigureAwait(false) != true) throw;
            context.Check(scope);
            return new(1, id, "codex", [], false, "archived", clock.GetUtcNow().ToUnixTimeMilliseconds()) { IsRecoveryPreview = true };
        }
    }
    public Task<CommandAction> EnqueueAsync(string id, MessageRequest message, ResolvedUpload[] files, CommandContext authority, CancellationToken ct) => queues?.EnqueueAsync(id, message, files, authority, ct) ?? Task.FromException<CommandAction>(ChatUnavailable());
    public async Task MutateQueueAsync(string id, QueueMutationRequest request, CommandContext authority, IQueueClaimCheckpoints? hooks, CancellationToken ct) { if (queues is null) throw ChatUnavailable(); _ = await queues.MutateAsync(id, request, authority, hooks, ct).ConfigureAwait(false); }
    public async Task ClaimQueueAsync(string id, string itemId, string expectedRevision, CommandContext authority, IQueueClaimCheckpoints hooks, CancellationToken ct) { if (queues is null) throw ChatUnavailable(); _ = await queues.SendNowAsync(id, itemId, expectedRevision, authority, hooks, ct).ConfigureAwait(false); }
    public async Task RecoverQueueAsync(string id, JsonElement original, bool immediate, CommandContext authority, CancellationToken ct) { if (queues is null) throw ChatUnavailable(); _ = await queues.RecoverAsync(id, original, immediate, authority, ct).ConfigureAwait(false); }
    public Task<QueueEvidence> InspectQueueAsync(string id, JsonElement[] originals, string epoch, Func<Task> authorize, CancellationToken ct) => queues?.InspectAsync(id, originals, epoch, authorize, ct) ?? Task.FromException<QueueEvidence>(ChatUnavailable());
}
