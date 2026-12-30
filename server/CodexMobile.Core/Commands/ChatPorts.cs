using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Queues;

namespace CodexMobile.Core.Commands;

public interface IChatMessageSource
{
    Task<CommandAction> SendAsync(string id, MessageRequest message, ResolvedUpload[] files, CommandContext authority, bool idleOnly, CancellationToken ct);
    Task<bool> QueueReadyAsync(string id, string epoch, CancellationToken ct);
}
public interface IChatStopSource { Task StopAsync(string id, CommandContext authority, CancellationToken ct); }
public interface IChatQueueSource
{
    Task<QueuePage> ReadQueueAsync(string id, string epoch, CancellationToken ct);
    Task<QueuePage> ReadDisplayQueueAsync(string id, string epoch, CancellationToken ct) => ReadQueueAsync(id, epoch, ct);
    Task<CommandAction> EnqueueAsync(string id, MessageRequest message, ResolvedUpload[] files, CommandContext authority, CancellationToken ct);
    Task MutateQueueAsync(string id, QueueMutationRequest request, CommandContext authority, IQueueClaimCheckpoints? hooks, CancellationToken ct);
    Task ClaimQueueAsync(string id, string itemId, string expectedRevision, CommandContext authority, IQueueClaimCheckpoints hooks, CancellationToken ct);
    Task RecoverQueueAsync(string id, JsonElement original, bool immediate, CommandContext authority, CancellationToken ct);
    Task<QueueEvidence> InspectQueueAsync(string id, JsonElement[] originals, string epoch, Func<Task> authorize, CancellationToken ct);
}
