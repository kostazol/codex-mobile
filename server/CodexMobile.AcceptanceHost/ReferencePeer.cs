using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;

namespace CodexMobile.AcceptanceHost;

/// <summary>Test-only external source substitute. No HTTP API or production runtime dependency.</summary>
internal sealed class ReferencePeer : IAsyncDisposable
{
    private readonly Process child;
    private readonly Task errors;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly object disposalGate = new();
    private readonly object metricsGate = new();
    private long rpcBytes, reads;
    private double rpcMs;
    public SourceMetrics Metrics { get { lock (metricsGate) return new(rpcBytes, 0, reads, rpcMs); } }
    private volatile bool closed;
    private Task? disposal;
    private int sequence;
    public bool Active => !closed && !child.HasExited;
    public ReferencePeer(string workspace, string state)
    {
        var node = Environment.GetEnvironmentVariable("CODEX_MOBILE_FIXTURE_NODE") ?? throw new InvalidDataException("Explicit fixture Node is required.");
        if (!Path.IsPathFullyQualified(node) || Path.GetFileName(node) is not ("node.exe" or "node")) throw new InvalidDataException("Use the tooling Node executable.");
        var start = new ProcessStartInfo(node) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workspace,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(workspace, "scripts", "android-source-peer.mjs"));
        start.Environment["CODEX_MOBILE_STATE"] = state;
        child = Process.Start(start) ?? throw new IOException("Cannot start the synthetic source.");
        errors = DrainErrors();
    }
    private async Task DrainErrors()
    { var buffer = new char[1024]; while (await child.StandardError.ReadAsync(buffer) != 0) { /* Synthetic provider diagnostics are not public HTTP data. */ } }
    private async Task WriteFrame(object frame, CancellationToken ct)
    {
        var line = JsonSerializer.Serialize(frame, ApiJson.Wire);
        await child.StandardInput.WriteLineAsync(line.AsMemory(), ct);
        await child.StandardInput.FlushAsync(ct);
        lock (metricsGate) rpcBytes += Encoding.UTF8.GetByteCount(line) + Encoding.UTF8.GetByteCount(child.StandardInput.NewLine);
    }
    public async Task<JsonElement> Call(string method, object arguments, CancellationToken ct, Func<string, JsonElement, Task>? checkpoint = null, TimeSpan? budget = null)
    {
        ct.ThrowIfCancellationRequested(); await gate.WaitAsync(ct);
        var sent = false;
        var started = 0L;
        try
        {
            if (closed) throw new ObjectDisposedException(nameof(ReferencePeer));
            // A detached HTTP reader cannot abandon an admitted frame and poison
            // the next caller's stream. The provider operation owns a bounded wait.
            using var timeout = new CancellationTokenSource(budget ?? TimeSpan.FromSeconds(15)); var owned = timeout.Token;
            var id = ++sequence;
            started = Stopwatch.GetTimestamp();
            if (checkpoint is null) { lock (metricsGate) reads++; }
            sent = true;
            await WriteFrame(new { id, method, arguments }, owned);
            while (true)
            {
                var line = await child.StandardOutput.ReadLineAsync(owned) ?? throw new IOException("Synthetic source closed its output.");
                lock (metricsGate) rpcBytes += Encoding.UTF8.GetByteCount(line) + 1;
                if (line.Length > 8 * 1024 * 1024) throw new InvalidDataException("Synthetic source response exceeds its budget.");
                using var document = JsonDocument.Parse(line); var frame = document.RootElement;
                if (frame.TryGetProperty("callbackId", out var callback))
                {
                    if (frame.GetProperty("requestId").GetInt32() != id) throw new InvalidDataException("Synthetic checkpoint ownership changed.");
                    object? error = null;
                    try
                    {
                        if (checkpoint is null) throw new InvalidDataException("Unexpected source checkpoint.");
                        await checkpoint(frame.GetProperty("name").GetString()!, frame.GetProperty("value"));
                    }
                    catch (Exception failure)
                    { error = failure is ApiFault fault ? new { status = fault.Status, code = fault.Code, retryable = fault.Retryable } : new { status = 503, code = "fixture_checkpoint_refused", retryable = true }; }
                    await WriteFrame(new { callbackId = callback.GetInt32(), error }, owned); continue;
                }
                if (frame.GetProperty("id").GetInt32() != id) throw new InvalidDataException("Synthetic source response ownership changed.");
                if (frame.TryGetProperty("error", out var faultBody))
                {
                    // Only the synthetic provider's public HttpError message is
                    // forwarded; unexpected filesystem/provider exceptions stay private.
                    var message = faultBody.GetProperty("message").GetString();
                    if (message is null || message.Length > 4096) throw new InvalidDataException("Invalid synthetic public error.");
                    throw new ApiFault(faultBody.GetProperty("status").GetInt32(), faultBody.GetProperty("code").GetString()!, message, faultBody.GetProperty("retryable").GetBoolean());
                }
                return frame.GetProperty("result").Clone();
            }
        }
        catch (Exception failure) when (sent && failure is IOException or InvalidDataException or JsonException or OperationCanceledException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            // A failed frame can still have a late result/callback in the pipe.
            // Retire this owned peer before another caller can acquire the gate.
            closed = true;
            try { child.StandardInput.Close(); } catch (IOException) { }
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync(CancellationToken.None); await errors;
            throw;
        }
        finally
        {
            if (started != 0) { lock (metricsGate) rpcMs += Stopwatch.GetElapsedTime(started).TotalMilliseconds; }
            gate.Release();
        }
    }
    public async Task<T> Read<T>(string method, object arguments, CancellationToken ct, Func<string, JsonElement, Task>? checkpoint = null)
        => (await Call(method, arguments, ct, checkpoint)).Deserialize<T>(ApiJson.Wire) ?? throw new InvalidDataException("Synthetic source omitted its result.");
    public ValueTask DisposeAsync()
    { lock (disposalGate) { closed = true; return new(disposal ??= Close()); } }
    private async Task Close()
    {
        await gate.WaitAsync();
        try
        {
            child.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await child.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { if (!child.HasExited) child.Kill(); await child.WaitForExitAsync(CancellationToken.None); }
            await errors; child.Dispose();
        }
        finally { gate.Release(); }
    }
}
