using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Queues;

namespace CodexMobile.Core.Storage;

public interface ITransientStorage { void Prune(); }

/// <summary>Timer and explicit PC callers share one owned, source-fenced pass.</summary>
public sealed class StorageMaintenance(AttachmentStore attachments, CommandJournal journal, QueueClaims claims, DeviceAuthorization authorization,
    SourceBoundary boundary, ICodexSource source, BackgroundFailures failures, IEnumerable<ITransientStorage> transient) : IAsyncDisposable
{
    private readonly object gate = new();
    private Task<StorageMaintenanceResult>? active;
    private bool closed;
    public Task<StorageMaintenanceResult> RunAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested(); Task<StorageMaintenanceResult> task;
        lock (gate)
        {
            if (closed) throw new ApiFault(503, "server_closing", "The PC backend is stopping. Try again after it starts.", true);
            if (active is not null) task = active;
            else
            {
                task = active = Task.Run(Pass);
                _ = task.ContinueWith(done => { _ = done.Exception; lock (gate) if (ReferenceEquals(active, done)) active = null; }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
        return task.WaitAsync(ct);
    }
    private async Task<StorageMaintenanceResult> Pass()
    {
        try
        {
            foreach (var cache in transient) cache.Prune();
            var refused = await attachments.ReconcileRefusedPinsAsync((scope, origin) => journal.IsRefusedAsync(scope, origin.OperationId, origin.PayloadHash)).ConfigureAwait(false);
            var confirmed = source.Capabilities.MessageQueue && source is IChatQueueSource native
                ? await attachments.ReconcileConfirmedPinsAsync((scope, id, client) => Inspect(native, scope, id, client)).ConfigureAwait(false)
                : new ConfirmedPinResult(0, 0, 0);
            await attachments.ExpireAsync().ConfigureAwait(false);
            return new(refused.Examined + confirmed.Examined, refused.Released + confirmed.Released, confirmed.Retained);
        }
        catch { failures.Record("storage"); throw; }
    }
    private async Task<AttachmentDeliveryEvidence> Inspect(IChatQueueSource native, string scope, string id, string client)
    {
        var epoch = await boundary.EnsureAsync(CancellationToken.None).ConfigureAwait(false); var snapshot = boundary.CaptureSnapshot(epoch);
        var accountEpoch = authorization.Identity.AccountEpoch;
        if (!scope.StartsWith(accountEpoch + ":", StringComparison.Ordinal)) return AttachmentDeliveryEvidence.Unknown;
        async Task Current() { snapshot?.RequireCurrent(); await boundary.RequireCommandAsync(epoch, CancellationToken.None).ConfigureAwait(false); snapshot?.RequireCurrent(); }
        var queue = await native.ReadQueueAsync(id, epoch, CancellationToken.None).ConfigureAwait(false);
        if (queue.Items.Any(item => item.Message.OperationId == client) || await claims.ContainsSubmissionAsync(accountEpoch, id, client).ConfigureAwait(false)) return AttachmentDeliveryEvidence.Queued;
        if (queue.Truncated || source is not IChatMessageSource messages || !await messages.QueueReadyAsync(id, epoch, CancellationToken.None).ConfigureAwait(false)) return AttachmentDeliveryEvidence.Unknown;
        var original = JsonSerializer.SerializeToElement(new { id = client, clientUserMessageId = client, input = Array.Empty<object>() }, ApiJson.Wire);
        var evidence = await native.InspectQueueAsync(id, [original], epoch, Current, CancellationToken.None).ConfigureAwait(false);
        if (await boundary.EnsureAsync(CancellationToken.None).ConfigureAwait(false) != epoch || !await messages.QueueReadyAsync(id, epoch, CancellationToken.None).ConfigureAwait(false)) return AttachmentDeliveryEvidence.Unknown;
        await Current().ConfigureAwait(false);
        return evidence switch { QueueEvidence.Delivered => AttachmentDeliveryEvidence.Delivered, QueueEvidence.Absent => AttachmentDeliveryEvidence.Absent, QueueEvidence.Queued => AttachmentDeliveryEvidence.Queued, _ => AttachmentDeliveryEvidence.Unknown };
    }
    public ValueTask DisposeAsync()
    {
        lock (gate) { closed = true; return new(Drain(active)); }
    }
    private static async Task Drain(Task? work) { try { if (work is not null) await work.ConfigureAwait(false); } catch { } }
}
