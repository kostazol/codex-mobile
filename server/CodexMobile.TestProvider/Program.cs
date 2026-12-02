// Synthetic CLI peer for process bounds/cancellation tests. Never shipped in the server package.
var home = Environment.GetEnvironmentVariable("CODEX_HOME") ?? throw new InvalidOperationException();
var mode = await File.ReadAllTextAsync(Path.Combine(home, "synthetic-mode.txt"));
var command = string.Join(" ", args);
using (var process = System.Diagnostics.Process.GetCurrentProcess())
{
    string identity;
    if (OperatingSystem.IsWindows()) identity = "windows:" + process.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
    else if (OperatingSystem.IsLinux())
    {
        var stat = await File.ReadAllTextAsync("/proc/self/stat");
        identity = "linux:" + stat[(stat.LastIndexOf(')') + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries)[19];
    }
    else throw new PlatformNotSupportedException();
    await File.AppendAllTextAsync(Path.Combine(home, "synthetic-processes.jsonl"), System.Text.Json.JsonSerializer.Serialize(new
    { pid = process.Id, startIdentity = identity, command }) + "\n");
}
await File.AppendAllTextAsync(Path.Combine(home, "synthetic-calls.txt"), Environment.ProcessId + ":" + command + "\n");
if (command == "--version")
{
    if (mode == "cleanup-wait") { Console.WriteLine("READY"); await Task.Delay(Timeout.Infinite); }
    else if (mode == "version-cancel") await Task.Delay(Timeout.Infinite);
    else if (mode == "stdout-limit") Console.Write(new string('x', 32769));
    else if (mode == "stderr-limit") Console.Error.Write(new string('x', 32769));
    else Console.WriteLine("codex-cli 0.166.0");
}
else if (command == "app-server daemon start" && mode is "start-cancel" or "start-timeout") await Task.Delay(Timeout.Infinite);
else Environment.ExitCode = 9;
