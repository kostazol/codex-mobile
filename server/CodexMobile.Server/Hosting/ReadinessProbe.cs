using CodexMobile.Contracts;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Storage;
using CodexMobile.Core;
using System.Text.Json.Serialization;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex;

namespace CodexMobile.Server.Hosting;

public sealed record ReadinessReport(int ApiVersion, bool Ready, string Source, string Storage,
    string StorageScope, Dictionary<string, long> BackgroundFailures, SourceHealth Connection,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Migration = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] NativeLoadSnapshot? NativeLoad = null);

/// <summary>Coalesced read-only PC probe; individual caller cancellation cannot cancel another probe waiter.</summary>
public sealed class ReadinessProbe(ICodexSource source, DeviceAuthorization authorization,
    IStorageIndexesReader reader, BackgroundFailures failures, CommandRuntime commands, ServerSettings? settings = null) : IAsyncDisposable
{
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private Task<ReadinessReport>? pending;
    private Task? disposal;
    private bool closed;
    public Task<ReadinessReport> ReadAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested(); Task<ReadinessReport> work;
        lock (gate)
        {
            if (closed || !commands.IsOpen) throw new ApiFault(503, "server_closing", "The PC backend is stopping. Try again after it starts.", true);
            work = pending is { IsCompleted: false } current ? current : pending = Task.Run(Observe);
        }
        return work.WaitAsync(ct);
    }
    private async Task<ReadinessReport> Observe()
    {
        async Task<string?> Identity() { try { return await source.IdentityAsync(lifetime.Token).ConfigureAwait(false); } catch { return null; } }
        async Task<StorageIndexes?> Indexes() { try { return await reader.ReadAsync(lifetime.Token).ConfigureAwait(false); } catch { return null; } }
        var identity = Identity(); var indexes = Indexes(); await Task.WhenAll(identity, indexes).ConfigureAwait(false);
        var epoch = await identity.ConfigureAwait(false); var storage = await indexes.ConfigureAwait(false);
        var sourceStatus = epoch is null ? "unavailable" : epoch == authorization.SourceEpoch ? "ready" : "changed";
        var storageReady = storage is not null && storage.Journals.Operations.Available && storage.Journals.Branches.Available && storage.Uploads.Available && storage.QueueClaims.Available;
        var production = settings?.DeploymentMode == ServerDeploymentMode.Production;
        bool ready; lock (gate) ready = production && !closed && commands.IsOpen && sourceStatus == "ready" && storageReady;
        // Production reports operational health, not proof of migration acceptance.
        // Preview retains its explicit incomplete gate. Handoff acceptance is separate.
        return new(1, ready, sourceStatus, storageReady ? "ready" : "unavailable", "metadata-indexes", failures.Snapshot(),
            source.Health, production ? null : "incomplete", (source as NativeCodexSource)?.NativeLoad);
    }
    public ValueTask DisposeAsync()
    { lock (gate) { closed = true; return new(disposal ??= Drain()); } }
    private async Task Drain()
    {
        Exception? failure = null;
        try { await lifetime.CancelAsync().ConfigureAwait(false); } catch (Exception error) { failure = error; }
        Task? active; lock (gate) active = pending;
        try { if (active is not null) await active.ConfigureAwait(false); }
        catch (Exception error) { failure ??= error; }
        finally { lifetime.Dispose(); }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
