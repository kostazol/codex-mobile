using System.Security.Cryptography;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.History;
using CodexMobile.Core.Commands;
using CodexMobile.Core.Queues;
using CodexMobile.Core.Storage;
using CodexMobile.Infrastructure.Persistence;

namespace CodexMobile.Server.Hosting;

public sealed class ServerLifetime(ServerSettings settings, PrivateDocuments documents, DeviceAuthorization authorization, ICodexSource source, AttachmentStore? attachments = null, LazyHistoryIndex? history = null, CommandJournal? commands = null, ChatMessages? messages = null, ChatQueues? queues = null, SharedQueue? shared = null, LegacyMobileQueue? saved = null, QueueClaims? claims = null, BranchJournal? branches = null, CommandRuntime? commandRuntime = null, StorageMaintenance? maintenance = null, IStorageIndexesReader? storageReader = null, HistoryWorker? historyWorker = null, ReadinessProbe? readiness = null, CodexMobile.Core.Dictation.DictationCache? dictation = null, CodexMobile.Core.Push.PushBridge? push = null, PushWorker? pushWorker = null, CodexMobile.Core.Hosting.DesktopApplication? desktop = null, UsageLimitContinuationWorker? usageLimitWorker = null, CapacityRetryWorker? capacityRetryWorker = null) : IHostedService, IAsyncDisposable
{
    private StateLease? lease;
    private byte[]? adminRecord;
    private readonly SemaphoreSlim transition = new(1, 1);
    private readonly object cleanupLock = new();
    private Task? cleanup;
    private Task? dictationDrain;
    private Task? pushDrain;
    private Task? pushObserverDrain;
    private Task? desktopDrain;
    private Task? usageLimitDrain;
    private Task? capacityRetryDrain;
    private Task? maintenanceDrain, storageReaderDrain, readinessDrain;
    private volatile bool disposing;
    public string AdminToken { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    public bool Ready { get; private set; }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await transition.WaitAsync(cancellationToken);
        try
        {
            if (disposing) throw new ObjectDisposedException(nameof(ServerLifetime));
            lease = await StateLease.AcquireAsync(settings.StateDirectory, settings.Port, cancellationToken);
            try
            {
                await authorization.InitializeAsync(cancellationToken: cancellationToken);
                if (push is not null) await push.InitializeAsync(cancellationToken);
                adminRecord = JsonSerializer.SerializeToUtf8Bytes(new { pid = Environment.ProcessId, port = settings.Port, token = AdminToken }, ApiJson.Wire);
                await documents.WriteAsync("admin.json", adminRecord, cancellationToken);
                Ready = true;
            }
            catch
            {
                await lease.DisposeAsync(); lease = null;
                throw;
            }
        }
        finally { transition.Release(); }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        // Stop is an awaited host boundary. RunAsync and an embedding test host
        // may otherwise race DI disposal, whose second caller can return before
        // the first provider finishes its asynchronous cleanup.
        Ready = false;
        return DisposeAsync().AsTask().WaitAsync(cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        lock (cleanupLock)
        {
            disposing = true;
            commandRuntime?.Close();
            dictationDrain ??= dictation is null ? null : CloseAsync(dictation);
            pushObserverDrain ??= pushWorker?.CloseAsync();
            pushDrain ??= push is null ? null : CloseAsync(push);
            desktopDrain ??= desktop is null ? null : CloseAsync(desktop);
            usageLimitDrain ??= usageLimitWorker?.StopAsync(CancellationToken.None);
            capacityRetryDrain ??= capacityRetryWorker?.StopAsync(CancellationToken.None);
            // Close every admission synchronously. A newly held host action must
            // not leave storage/readiness open until its asynchronous drain ends.
            maintenanceDrain ??= maintenance is null ? null : CloseAsync(maintenance);
            storageReaderDrain ??= storageReader is null ? null : CloseAsync(storageReader);
            readinessDrain ??= readiness is null ? null : CloseAsync(readiness);
            return new ValueTask(cleanup ??= CleanupAsync());
        }
    }
    // Invoke admission closure inline, converting even a synchronous disposal
    // exception to a task so one failing resource cannot bypass other cleanup.
    private static async Task CloseAsync(IAsyncDisposable resource) => await resource.DisposeAsync();
    private async Task CleanupAsync()
    {
        await transition.WaitAsync();
        try
        {
            Ready = false;
            try
            {
                // Captured native writer authority is already closed. Let owned
                // read-only proof/cleanup finish before its stores or source close.
                Exception? firstFailure = null;
                try { await Task.WhenAll(new[] { pushObserverDrain, pushDrain, dictationDrain, maintenanceDrain, storageReaderDrain, readinessDrain, usageLimitDrain, capacityRetryDrain }.OfType<Task>()); }
                catch (Exception failure) { firstFailure = failure; }
                static async Task StopHistoryAsync(HistoryWorker worker) => await worker.StopAsync(CancellationToken.None);
                try { if (historyWorker is not null) await StopHistoryAsync(historyWorker); }
                catch (Exception failure) { firstFailure ??= failure; }
                // A failed diagnostic drain cannot skip source/store cleanup
                // and release the lease while those resources still own work.
                var resources = new IAsyncDisposable?[] { history, source, messages, queues, shared, saved, claims, attachments, commands, branches };
                try { await Task.WhenAll(resources.OfType<IAsyncDisposable>().Select(CloseAsync)); }
                catch (Exception failure) { firstFailure ??= failure; }
                // The desktop port uses only captured PC authorization and its
                // user pipe, never source/stores. It must not delay their close
                // admission, but its owned reply still precedes lease release.
                try { if (desktopDrain is not null) await desktopDrain; }
                catch (Exception failure) { firstFailure ??= failure; }
                if (firstFailure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstFailure).Throw();
            }
            finally
            {
                try
                {
                    var existing = await documents.ReadAsync("admin.json", 1024);
                    if (existing is not null && adminRecord is not null && existing.AsSpan().SequenceEqual(adminRecord)) File.Delete(Path.Combine(documents.Root, "admin.json"));
                }
                finally { if (lease is not null) { await lease.DisposeAsync(); lease = null; } }
            }
        }
        finally { transition.Release(); }
    }
}
