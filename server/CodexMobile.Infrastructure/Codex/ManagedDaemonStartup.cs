using System.Diagnostics;
using System.Text;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>Explicit opt-in to the idempotent Codex daemon start command.</summary>
public sealed class ManagedDaemonStartup(string executable, string codexHome, Func<string[], CancellationToken, Task<string>>? invoke = null)
{
    public async Task EnsureAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); var command = invoke ?? RunAsync;
        var version = await command(["--version"], ct).ConfigureAwait(false);
        CodexProviderIdentity.RequireCliVersion(version);
        ct.ThrowIfCancellationRequested();
        await command(["app-server", "daemon", "start"], ct).ConfigureAwait(false);
    }

    private async Task<string> RunAsync(string[] arguments, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable) || executable.Any(char.IsControl) ||
            !Path.IsPathFullyQualified(codexHome) || !Directory.Exists(codexHome) || codexHome.Any(char.IsControl))
            throw new InvalidDataException("Managed daemon startup requires an explicit native provider and profile.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["CODEX_HOME"] = codexHome; foreach (var argument in arguments) start.ArgumentList.Add(argument);
        Process? process = null; Task<byte[]>? output = null, error = null;
        try
        {
            ct.ThrowIfCancellationRequested(); process = Process.Start(start) ?? throw new IOException(); process.StandardInput.Close();
            output = ReadAsync(process.StandardOutput.BaseStream, timeout.Token); error = ReadAsync(process.StandardError.BaseStream, timeout.Token);
            await Task.WhenAll(output, error, process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException();
            return Encoding.UTF8.GetString(await output.ConfigureAwait(false));
        }
        catch (Exception failure) when (failure is IOException or System.ComponentModel.Win32Exception || failure is OperationCanceledException && !ct.IsCancellationRequested)
        { throw new ApiFault(503, "codex_unavailable", "The local Codex daemon could not be started. Reconnection will retry.", true); }
        finally
        {
            await timeout.CancelAsync().ConfigureAwait(false);
            try { if (process is not null) ProxyTransportFactory.StopOwnedProxy(process); }
            finally
            {
                // Join both private pipes even if process termination fails.
                try { await Task.WhenAll(new[] { output, error }.OfType<Task<byte[]>>()).ConfigureAwait(false); } catch { }
            }
        }
    }
    private static async Task<byte[]> ReadAsync(Stream stream, CancellationToken ct)
    {
        var bytes = new byte[32769]; var length = 0;
        while (length < bytes.Length) { var read = await stream.ReadAsync(bytes.AsMemory(length), ct).ConfigureAwait(false); if (read == 0) return bytes[..length]; length += read; }
        throw new IOException("Native command exceeded its private output budget.");
    }
}

/// <summary>Try the existing proxy after a refused start, once the configured provider is identified.</summary>
public sealed class PreparedProxyTransportFactory(IRpcTransportFactory proxy, Func<CancellationToken, Task> prepare) : IRpcTransportFactory
{
    public async Task<IRpcTransport> ConnectAsync(CancellationToken cancellationToken)
    {
        try { await prepare(cancellationToken).ConfigureAwait(false); }
        catch (ApiFault failure) when (failure.Code == "codex_unavailable" && !cancellationToken.IsCancellationRequested) { }
        cancellationToken.ThrowIfCancellationRequested();
        return await proxy.ConnectAsync(cancellationToken).ConfigureAwait(false);
    }
}
