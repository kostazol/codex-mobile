using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace CodexMobile.Host;

public sealed class ServerBackendFactory : IBackendFactory
{
    public Task<IBackendProcess> StartAsync(HostSettings settings, CancellationToken cancellationToken)
    {
        settings.Validate(); cancellationToken.ThrowIfCancellationRequested();
        EnsurePortAvailable(settings);
        return StartOwned(settings);
    }

    internal static void EnsurePortAvailable(HostSettings settings)
    {
        var addresses = new[] { IPAddress.Loopback }.Concat(settings.MobileListener is { } mobileListener
            ? [CodexMobile.Contracts.MobileListenerOptions.Normalize(IPAddress.Parse(mobileListener.Address))] : Array.Empty<IPAddress>());
        foreach (var address in addresses)
        {
            var probe = new TcpListener(address, settings.Port);
            try { probe.Start(); } catch (SocketException error) { throw new BridgeConflictException(error); } finally { probe.Stop(); }
        }
    }

    private static Task<IBackendProcess> StartOwned(HostSettings settings)
    {
        var entry = Path.Combine(settings.RuntimeDirectory, OperatingSystem.IsWindows() ? "CodexMobile.Server.exe" : "CodexMobile.Server");
        if (!File.Exists(entry)) throw new FileNotFoundException("Bridge runtime is incomplete.");
        Directory.CreateDirectory(settings.LogDirectory);
        var start = new ProcessStartInfo(entry) { WorkingDirectory = settings.RuntimeDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("--hosted");
        void Setting(string key, string value) => start.ArgumentList.Add("--Bff:" + key + "=" + value);
        Setting("StateDirectory", settings.StateDirectory); Setting("Port", settings.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Setting("DeploymentMode", settings.Preview ? "Preview" : "Production");
        if (!settings.Preview)
        {
            Setting("ProductionTarget:StateDirectory", settings.ProtectedStateDirectory);
            Setting("ProductionTarget:Port", settings.ProtectedPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        Setting("HostControlEnabled", "true");
        if (settings.MobileListener is { } mobile)
        {
            Setting("MobileListener:Address", mobile.Address);
            for (var index = 0; index < mobile.AllowedPeers.Length; index++) Setting("MobileListener:AllowedPeers:" + index, mobile.AllowedPeers[index]);
        }
        Setting("ProtectedStateDirectories:0", settings.ProtectedStateDirectory);
        for (var index = 0; index < settings.ProtectedStateDirectories.Length; index++) Setting("ProtectedStateDirectories:" + (index + 1), settings.ProtectedStateDirectories[index]);
        Setting("Native:Enabled", settings.NativeEnabled ? "true" : "false"); Setting("Native:CodexExecutable", settings.CodexExecutable);
        Setting("Native:CodexHome", settings.CodexHome); Setting("Native:ObservationMode", settings.NativeObservationMode);
        Setting("Native:StartDaemon", settings.StartDaemon ? "true" : "false"); Setting("PushRelay", settings.PushRelay ?? "");
        start.Environment["CODEX_HOME"] = settings.CodexHome;
        var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start owned BFF.");
        return Task.FromResult<IBackendProcess>(new ServerBackend(process, settings.LogDirectory));
    }
}

internal sealed class ServerBackend : IBackendProcess
{
    private readonly Process process;
    private readonly Task output;
    private readonly Task error;
    private readonly object logGate = new();
    private readonly string log;
    public int Id => process.Id;
    public bool HasExited => process.HasExited;
    public ServerBackend(Process process, string directory)
    {
        this.process = process; log = Path.Combine(directory, "bridge.log");
        output = PumpAsync(process.StandardOutput); error = PumpAsync(process.StandardError);
    }
    private async Task PumpAsync(StreamReader reader)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is string line)
        {
            // Native transport stderr and credential payloads never enter BFF logs.
            if (line.Length > 1024) line = "Bridge diagnostic exceeded its display budget.";
            lock (logGate)
            {
                try
                {
                    if (File.Exists(log) && new FileInfo(log).Length > 1024 * 1024)
                    { if (File.Exists(log + ".1")) File.Move(log + ".1", log + ".2", true); File.Move(log, log + ".1", true); }
                    File.AppendAllText(log, DateTimeOffset.UtcNow.ToString("O") + " " + line + Environment.NewLine);
                }
                catch (IOException) { /* Keep draining the pipe when storage is unavailable. */ }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (process.HasExited) return;
        process.StandardInput.Close(); // --hosted EOF uses the common BFF drain.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(70));
        try { await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (!process.HasExited) process.Kill(); // Never kill a shared daemon/tree.
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
    public async ValueTask DisposeAsync() { if (!process.HasExited) await StopAsync(CancellationToken.None).ConfigureAwait(false); await Task.WhenAll(output, error).ConfigureAwait(false); process.Dispose(); }
}

public sealed class LocalBridgeProbe : IBridgeProbe, IDisposable
{
    private readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(3) };
    public async Task<BridgeHealth> ReadAsync(HostSettings settings, int processId, CancellationToken cancellationToken)
    {
        var file = Path.Combine(settings.StateDirectory, "admin.json");
        if (!File.Exists(file) || new FileInfo(file).Length > 4096) return new(false, false, false);
        using var admin = JsonDocument.Parse(await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false));
        if (admin.RootElement.GetProperty("pid").GetInt32() != processId || admin.RootElement.GetProperty("port").GetInt32() != settings.Port) return new(false, false, false);
        var token = admin.RootElement.GetProperty("token").GetString();
        if (token is null || token.Length != 64 || token.Any(value => value is not (>= 'a' and <= 'f') and not (>= '0' and <= '9'))) return new(false, false, false);
        using var request = new HttpRequestMessage(HttpMethod.Get, settings.Address + "/internal/readiness"); request.Headers.Add("x-pc-admin", token);
        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK && response.StatusCode != HttpStatusCode.ServiceUnavailable) return new(false, false, false);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        return new(true, body.RootElement.GetProperty("source").GetString() == "ready", body.RootElement.GetProperty("storage").GetString() == "ready");
    }
    public void Dispose() => client.Dispose();
}
