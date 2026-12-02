using System.IO.Pipes;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Hosting;
using CodexMobile.Host;
using CodexMobile.Infrastructure.Codex.Queues;

namespace CodexMobile.Infrastructure.Hosting;

/// <summary>Only fixed desktop status/activation crosses the current-user host boundary.</summary>
public sealed class BridgeApplicationHost(bool enabled, string stateDirectory) : IDesktopApplicationHost, IDesktopQueueWake
{
    public bool Configured => enabled;
    public async Task<DesktopApplicationStatus> ReadAsync(CancellationToken ct)
    {
        if (!enabled) return new(1, false, null, null, false, "Start Codex from the PC Bridge.");
        try
        {
            var reply = await CallAsync(new("status", Guid.NewGuid().ToString()), () => { }, ct).ConfigureAwait(false);
            if (reply.Error is not null || reply.Status is null || !Guid.TryParseExact(reply.Status.HostInstance, "D", out _)) throw new InvalidDataException();
            return new(1, true, reply.Status.CodexRunning, reply.Status.HostInstance, !reply.Status.CodexRunning, null);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or OperationCanceledException)
        { return new(1, true, null, null, false, "Windows Bridge is unavailable. Try again after the PC reconnects."); }
    }
    public async Task<DesktopApplicationResult> StartAsync(DesktopApplicationStart request, string privateOperation, Action admit, CancellationToken ct)
    {
        if (!enabled) throw new ApiFault(501, "desktop_not_supported", "Start Codex from the PC Bridge.");
        var dispatched = false;
        try
        {
            var reply = await CallAsync(new("codex-start", privateOperation, request.ExpectedHost), () => { admit(); dispatched = true; }, ct).ConfigureAwait(false);
            if (reply.Error is "bridge_changed") throw new ApiFault(409, "desktop_host_changed", "Windows Bridge changed. Refresh its status before starting Codex.", true);
            if (reply.Error is "operation_conflict") throw new ApiFault(409, "operation_conflict", "This desktop action already has different input.");
            if (reply.Error is "bridge_closing" or "bridge_busy") throw new ApiFault(503, "desktop_unavailable", "Windows Bridge is unavailable. Refresh its status.", true);
            if (reply.Error is not null || reply.Status is null || reply.Status.HostInstance != request.ExpectedHost) return new(request.OperationId, "uncertain", null);
            return new(request.OperationId, "accepted", reply.Status.CodexRunning);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or OperationCanceledException)
        {
            if (dispatched) return new(request.OperationId, "uncertain", null);
            throw new ApiFault(503, "desktop_unavailable", "Windows Bridge is unavailable. Refresh its status.", true);
        }
    }
    public async Task<bool> AvailableAsync(string threadId, CancellationToken ct) =>
        await WakeHostAsync(threadId, ct).ConfigureAwait(false) is not null;

    public async Task<bool> RequestAsync(string threadId, Action verify, CancellationToken ct)
    {
        var host = await WakeHostAsync(threadId, ct).ConfigureAwait(false);
        if (host is null) return false;
        try
        {
            var reply = await CallAsync(new("codex-queue-wake", Guid.NewGuid().ToString(), host, threadId), verify, ct).ConfigureAwait(false);
            return reply.Error is null && reply.Status is { Backend.ProcessId: var pid } status
                && status.HostInstance == host && pid == Environment.ProcessId;
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or OperationCanceledException)
        { return false; }
    }

    private async Task<string?> WakeHostAsync(string threadId, CancellationToken ct)
    {
        if (!enabled || !Guid.TryParseExact(threadId, "D", out _)) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var reply = await CallAsync(new("codex-queue-wake-status", Guid.NewGuid().ToString(), ThreadId: threadId), () => { }, deadline.Token).ConfigureAwait(false);
            return reply.Error is null && reply.Status is { Schema: 1, CodexRunning: true, Backend.ProcessId: var pid } status
                && pid == Environment.ProcessId && Guid.TryParseExact(status.HostInstance, "D", out _) ? status.HostInstance : null;
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or OperationCanceledException)
        { return null; }
    }
    private async Task<BridgeControlReply> CallAsync(BridgeControlRequest request, Action admit, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(5));
        await using var pipe = new NamedPipeClientStream(".", BridgeControlWire.PipeName(stateDirectory), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false); admit();
        await BridgeControlWire.WriteAsync(pipe, request, deadline.Token).ConfigureAwait(false);
        var reply = await BridgeControlWire.ReadAsync<BridgeControlReply>(pipe, deadline.Token).ConfigureAwait(false);
        if (reply.OperationId != request.OperationId) throw new InvalidDataException(); return reply;
    }
}
