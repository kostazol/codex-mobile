using System.Diagnostics;
using System.Text;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Owned managed-auth reader; never a shared-daemon supervisor.</summary>
public sealed class StdioTransportFactory(string executable, string? codexHome = null) : IRpcTransportFactory
{
    public async Task<IRpcTransport> ConnectAsync(CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable) || executable.Any(char.IsControl))
            throw new InvalidDataException("An existing absolute Codex executable is required.");
        if (codexHome is not null && (!Path.IsPathFullyQualified(codexHome) || !Directory.Exists(codexHome) || codexHome.Any(char.IsControl))) throw new InvalidDataException("An existing absolute Codex profile is required.");
        await CheckProviderAsync(cancellationToken).ConfigureAwait(false);
        var info = StartInfo();
        foreach (var argument in new[] { "app-server", "--listen", "stdio://", "-c", "analytics.enabled=false" }) info.ArgumentList.Add(argument);
        Process? process = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            process = Process.Start(info) ?? throw new IOException();
            var owner = process;
            var errorDrain = DrainAsync(owner.StandardError.BaseStream);
            return new JsonLineTransport(owner.StandardOutput.BaseStream, owner.StandardInput.BaseStream, async () =>
            {
                try { ProxyTransportFactory.StopOwnedProxy(owner); }
                finally { await errorDrain.ConfigureAwait(false); }
            });
        }
        catch (Exception failure) when (failure is IOException or System.ComponentModel.Win32Exception)
        {
            if (process is not null) ProxyTransportFactory.StopOwnedProxy(process);
            throw new ApiFault(503, "codex_unavailable", "Cannot start the managed native sign-in reader.", true);
        }
    }

    private ProcessStartInfo StartInfo()
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (codexHome is not null) info.Environment["CODEX_HOME"] = codexHome;
        return info;
    }

    private async Task CheckProviderAsync(CancellationToken cancellationToken)
    {
        var info = StartInfo(); info.ArgumentList.Add("--version");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        Process? process = null; Task? stderr = null;
        try
        {
            process = Process.Start(info) ?? throw new IOException();
            stderr = DrainAsync(process.StandardError.BaseStream);
            var bytes = new byte[32769]; var size = 0;
            while (size < bytes.Length)
            {
                var read = await process.StandardOutput.BaseStream.ReadAsync(bytes.AsMemory(size), timeout.Token).ConfigureAwait(false);
                if (read == 0) break; size += read;
            }
            if (size == bytes.Length) throw new IOException();
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            await stderr.WaitAsync(timeout.Token).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException();
            CodexProviderIdentity.RequireCliVersion(Encoding.UTF8.GetString(bytes, 0, size));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new ApiFault(503, "codex_unavailable", "The managed native version check timed out.", true); }
        catch (Exception failure) when (failure is IOException or System.ComponentModel.Win32Exception)
        { throw new ApiFault(503, "codex_unavailable", "The managed native version could not be checked.", true); }
        finally
        {
            try { if (process is not null) ProxyTransportFactory.StopOwnedProxy(process); }
            finally { if (stderr is not null) await stderr.ConfigureAwait(false); }
        }
    }
    private static async Task DrainAsync(Stream error)
    { try { await error.CopyToAsync(Stream.Null).ConfigureAwait(false); } catch (Exception failure) when (failure is IOException or ObjectDisposedException) { } }
}

/// <summary>Bounded UTF-8 JSONL framing, including split and adjacent frames.</summary>
public sealed class JsonLineTransport(Stream output, Stream input, Func<ValueTask> closeOwner) : IRpcTransport
{
    private readonly byte[] buffer = new byte[65536];
    private int offset, length, disposed;
    public async Task SendAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken)
    {
        if (message.Length > NativeRpc.MaximumFrameBytes || message.Span.Contains((byte)'\n') || message.Span.Contains((byte)'\r')) throw new IOException("Invalid native JSON line.");
        await input.WriteAsync(message, cancellationToken).ConfigureAwait(false);
        await input.WriteAsync("\n"u8.ToArray(), cancellationToken).ConfigureAwait(false);
        await input.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
    public async Task<byte[]> ReceiveAsync(CancellationToken cancellationToken)
    {
        using var frame = new MemoryStream();
        while (true)
        {
            if (offset == length)
            {
                length = await output.ReadAsync(buffer, cancellationToken).ConfigureAwait(false); offset = 0;
                if (length == 0) throw new IOException("The managed native reader closed.");
            }
            var newline = Array.IndexOf(buffer, (byte)'\n', offset, length - offset);
            var count = (newline < 0 ? length : newline) - offset;
            if (frame.Length + count > NativeRpc.MaximumFrameBytes) throw new ApiFault(502, "source_budget_exceeded", "Codex response exceeded the local frame budget.");
            frame.Write(buffer, offset, count); offset += count;
            if (newline < 0) continue;
            offset++;
            if (frame.Length == 0) continue;
            var bytes = frame.ToArray();
            if (bytes.All(value => value is (byte)' ' or (byte)'\t' or (byte)'\r')) { frame.SetLength(0); continue; }
            return bytes[^1] == (byte)'\r' ? bytes[..^1] : bytes;
        }
    }
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try { await input.DisposeAsync().ConfigureAwait(false); await output.DisposeAsync().ConfigureAwait(false); }
        finally { await closeOwner().ConfigureAwait(false); }
    }
}

public sealed class ManagedAuthReader(NativeRpc rpc) : IManagedAuthReader
{
    public Task<NativeAuthSnapshot> ReadAsync(bool refresh, CancellationToken cancellationToken) => rpc.ManagedAuthAsync(refresh, cancellationToken);
    public ValueTask DisposeAsync() => rpc.DisposeAsync();
}
