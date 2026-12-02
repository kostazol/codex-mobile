using System.Diagnostics;
using System.Text.Json;
using CodexMobile.Host;

if (args.Length == 0 || args.Contains("--help", StringComparer.Ordinal))
{
    Console.WriteLine("CodexMobileBridge.Cli --settings <file> [--operation <uuid>] [--expected-host <uuid>] status|bootstrap|start|stop|restart|quit|codex status|codex start|startup status|startup enable|startup disable");
    return 0;
}
using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(90));
var operationId = Guid.NewGuid().ToString();
Console.CancelKeyPress += (_, signal) => { signal.Cancel = true; lifetime.Cancel(); };
try
{
    string? file = null, operation = null, expectedHost = null; var words = new List<string>();
    for (var index = 0; index < args.Length; index++)
    {
        if (args[index] is "--settings" or "--operation" or "--expected-host")
        {
            var option = args[index]; if (++index >= args.Length) throw new ArgumentException();
            if (option == "--settings") { if (file is not null) throw new ArgumentException(); file = args[index]; }
            else if (option == "--operation") { if (operation is not null) throw new ArgumentException(); operation = args[index]; }
            else { if (expectedHost is not null) throw new ArgumentException(); expectedHost = args[index]; }
        }
        else words.Add(args[index]);
    }
    var command = words.Count == 2 && words[0] is "codex" or "startup" ? words[0] + "-" + words[1] : words.Count == 1 ? words[0] : "";
    if (command is not ("status" or "bootstrap" or "start" or "stop" or "restart" or "quit" or "codex-status" or "codex-start" or "startup-status" or "startup-enable" or "startup-disable") || file is null
        || operation is not null && !Guid.TryParseExact(operation, "D", out _)
        || expectedHost is not null && !Guid.TryParseExact(expectedHost, "D", out _)) throw new ArgumentException();
    operationId = operation ?? operationId;
    var settings = HostSettings.Load(file);
    if (command.StartsWith("startup-", StringComparison.Ordinal))
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (operation is not null || expectedHost is not null) throw new ArgumentException();
        if (settings.Preview && command != "startup-status") { Print(new(operationId, "startup_refused", null)); return 4; }
        var startup = new WindowsBridgeStartup(Path.Combine(AppContext.BaseDirectory, "CodexMobileBridge.exe"), file, settings);
        if (command != "startup-status") startup.SetEnabled(command == "startup-enable");
        var registration = startup.Read();
        var supervision = await new BridgeSupervisionClient(settings, Path.Combine(AppContext.BaseDirectory, "CodexMobileBridge.exe")).ReadAsync(lifetime.Token);
        Console.WriteLine(JsonSerializer.Serialize(new { operationId, error = (string?)null, startup = registration, supervision }, BridgeControlWire.Json));
        return 0;
    }
    var client = new BridgeControlClient(settings.StateDirectory);
    var status = await TryStatusAsync(client, lifetime.Token);
    if (status is null && expectedHost is null && command is "start" or "restart" or "bootstrap")
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        WindowsBridgeLauncher.Start(file, settings);
        using var ready = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); ready.CancelAfter(TimeSpan.FromSeconds(30));
        do
        {
            status = await TryStatusAsync(client, ready.Token);
            if (status is null) await Task.Delay(100, ready.Token);
        } while (status is null);
        // Controlled bootstrap binds the local channel first. The original UUID
        // and action then start the child once, without an extra automatic start.
    }
    if (status is null) { Print(new BridgeControlReply(operationId, "bridge_unavailable", null)); return 3; }
    if (status.Error is not null || status.Status is null) { Print(status); return 4; }
    if (expectedHost is not null && status.Status.HostInstance != expectedHost) { Print(new(operationId, "bridge_changed", null)); return 4; }
    if (command == "bootstrap")
    {
        using var host = Process.GetProcessById(status.Status.HostPid);
        if (!string.Equals(host.MainModule?.FileName, Path.Combine(AppContext.BaseDirectory, "CodexMobileBridge.exe"), StringComparison.OrdinalIgnoreCase))
        { Print(new(operationId, "bridge_changed", null)); return 4; }
    }
    if (command is "status" or "codex-status" or "bootstrap") { Print(status); return 0; }
    var request = new BridgeControlRequest(command, operationId, expectedHost ?? status.Status.HostInstance);
    var reply = await client.SendAsync(request, lifetime.Token); Print(reply); return reply.Error is null ? 0 : 4;
}
catch (ArgumentException) { Print(new(operationId, "invalid_arguments", null)); return 2; }
catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or JsonException or OperationCanceledException or PlatformNotSupportedException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
{ Print(new(operationId, lifetime.IsCancellationRequested ? "control_timeout_or_cancelled" : "bridge_unavailable", null)); return 3; }

static void Print(BridgeControlReply value) => Console.WriteLine(JsonSerializer.Serialize(value, BridgeControlWire.Json));
static async Task<BridgeControlReply?> TryStatusAsync(BridgeControlClient client, CancellationToken ct)
{
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromMilliseconds(500));
    try { return await client.SendAsync(new("status", Guid.NewGuid().ToString()), timeout.Token); }
    catch (Exception error) when (!ct.IsCancellationRequested && error is IOException or OperationCanceledException) { return null; }
}
