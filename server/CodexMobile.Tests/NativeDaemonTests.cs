using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using Xunit;
using System.Diagnostics;

namespace CodexMobile.Tests;

public sealed class NativeDaemonTests
{
    [Theory]
    [InlineData("0.166.0")]
    [InlineData("0.167.1")]
    [InlineData("0.168.0")]
    [InlineData("0.168.0-alpha.1+build.2")]
    public async Task ManagedDaemonAcceptsCodexCliUpdatesAndUsesOnlyIdempotentStartCommands(string version)
    {
        var calls = new List<string>(); var ct = TestContext.Current.CancellationToken;
        var starter = new ManagedDaemonStartup("synthetic-provider", "synthetic-profile", (args, token) =>
        { Assert.Equal(ct, token); calls.Add(string.Join(" ", args)); return Task.FromResult($"codex-cli {version}\n"); });
        await starter.EnsureAsync(ct); Assert.Equal(new[] { "--version", "app-server daemon start" }, calls);
    }
    [Theory]
    [InlineData("other-provider 0.167.1")]
    [InlineData("codex-cli 0.167")]
    [InlineData("codex-cli 0.167.1 untrusted")]
    [InlineData("codex-cli 0.167.1\nextra output")]
    public async Task ManagedDaemonCannotStartAnUnidentifiedProvider(string version)
    {
        var calls = new List<string>(); var starter = new ManagedDaemonStartup("synthetic", "synthetic", (args, _) => { calls.Add(string.Join(" ", args)); return Task.FromResult(version); });
        Assert.Equal("codex_provider_invalid", (await Assert.ThrowsAsync<ApiFault>(() => starter.EnsureAsync(TestContext.Current.CancellationToken))).Code);
        Assert.Equal(new[] { "--version" }, calls);
    }
    [Fact]
    public async Task CancelledVersionCheckNeverAdmitsALaterDaemonStartOrProxy()
    {
        using var stop = new CancellationTokenSource(); var calls = new List<string>(); var proxy = new Proxy();
        var starter = new ManagedDaemonStartup("synthetic", "synthetic", (args, _) => { calls.Add(string.Join(" ", args)); stop.Cancel(); return Task.FromResult("codex-cli 0.166.0"); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new PreparedProxyTransportFactory(proxy, starter.EnsureAsync).ConnectAsync(stop.Token));
        Assert.Equal(new[] { "--version" }, calls); Assert.Equal(0, proxy.Starts);
    }
    [Fact]
    public async Task RefusedDaemonStartRetainsTheProxyPathButNeverBypassesProviderIdentity()
    {
        var proxy = new Proxy(); var ct = TestContext.Current.CancellationToken;
        await using var result = await new PreparedProxyTransportFactory(proxy, _ => Task.FromException(new ApiFault(503, "codex_unavailable", "Synthetic refusal"))).ConnectAsync(ct);
        Assert.Equal(1, proxy.Starts);
        Assert.Equal("codex_provider_invalid", (await Assert.ThrowsAsync<ApiFault>(() => new PreparedProxyTransportFactory(proxy, _ => Task.FromException(new ApiFault(503, "codex_provider_invalid", "Synthetic invalid provider"))).ConnectAsync(ct))).Code);
        Assert.Equal(1, proxy.Starts);
    }
    [Theory]
    [InlineData("stdout-limit")]
    [InlineData("stderr-limit")]
    [InlineData("version-cancel")]
    [InlineData("start-cancel")]
    [InlineData("start-timeout")]
    public async Task RealSyntheticDaemonCommandsEnforcePrivatePipeBoundsDeadlinesAndOwnedCancellation(string mode)
    {
        using var home = new TestDirectory(); var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(home.Root);
        await File.WriteAllTextAsync(Path.Combine(home.Root, "synthetic-mode.txt"), mode, ct);
        var provider = Path.Combine(AppContext.BaseDirectory, "synthetic-native-provider", OperatingSystem.IsWindows() ? "CodexMobile.TestProvider.exe" : "CodexMobile.TestProvider");
        Assert.True(File.Exists(provider)); using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var timer = Stopwatch.StartNew(); var work = new ManagedDaemonStartup(provider, home.Root).EnsureAsync(stop.Token);
        var callsFile = Path.Combine(home.Root, "synthetic-calls.txt");
        if (mode.EndsWith("-cancel", StringComparison.Ordinal))
        {
            var expected = mode == "start-cancel" ? ":app-server daemon start" : ":--version";
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct); waiting.CancelAfter(TimeSpan.FromSeconds(5));
            while (!File.Exists(callsFile) || !(await ReadCallsDuringStartAsync(callsFile, waiting.Token)).Contains(expected, StringComparison.Ordinal)) await Task.Delay(10, waiting.Token);
            stop.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work);
        }
        else Assert.Equal("codex_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => work)).Code);
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(15)); if (mode == "start-timeout") Assert.True(timer.Elapsed >= TimeSpan.FromSeconds(9));
        var calls = (await File.ReadAllLinesAsync(callsFile, ct)).Where(line => line.Length > 0).ToArray();
        Assert.Equal(mode.StartsWith("start-", StringComparison.Ordinal) ? 2 : 1, calls.Length);
        var identities = (await File.ReadAllLinesAsync(Path.Combine(home.Root, "synthetic-processes.jsonl"), ct))
            .Select(line => System.Text.Json.JsonSerializer.Deserialize<ProcessIdentity>(line)!).ToArray();
        Assert.Equal(calls.Length, identities.Length);
        for (var index = 0; index < calls.Length; index++)
        {
            var line = calls[index]; var identity = identities[index];
            var id = int.Parse(line[..line.IndexOf(':')], System.Globalization.CultureInfo.InvariantCulture);
            Assert.Equal(id, identity.pid); Assert.Matches("^(windows|linux):[0-9]+$", identity.startIdentity); Assert.Equal(line[(line.IndexOf(':') + 1)..], identity.command);
            Process child;
            try { child = Process.GetProcessById(id); }
            catch (ArgumentException) { continue; }
            using (child)
            {
                try
                {
                    Assert.True(child.HasExited || ProcessIdentityOf(child) != identity.startIdentity,
                        "Owned synthetic native command leaked after failure/cancellation.");
                }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
                { Assert.True(child.HasExited, "The captured native process lost its readable OS identity before confirmed exit."); }
            }
        }
    }
    private sealed record ProcessIdentity(int pid, string startIdentity, string command);
    private static async Task<string> ReadCallsDuringStartAsync(string file, CancellationToken ct)
    {
        // The synthetic child may still be appending its startup notification.
        // Permit that owned writer; a partial notification is polled again.
        await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(input); return await reader.ReadToEndAsync(ct);
    }
    private static string ProcessIdentityOf(Process child)
    {
        if (OperatingSystem.IsWindows()) return "windows:" + child.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var stat = File.ReadAllText("/proc/" + child.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/stat");
        // Skip the parenthesized command (which can contain spaces); the next
        // token is field3, so kernel starttime/field22 has relative index19.
        return "linux:" + stat[(stat.LastIndexOf(')') + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries)[19];
    }
    [Fact(Timeout = 30000)]
    public async Task OwnedNativeProcessCleanupJoinsExitBeforeReleasingTheProcessHandle()
    {
        var ct = TestContext.Current.CancellationToken;
        var provider = Path.Combine(AppContext.BaseDirectory, "synthetic-native-provider", OperatingSystem.IsWindows() ? "CodexMobile.TestProvider.exe" : "CodexMobile.TestProvider");
        for (var attempt = 0; attempt < 8; attempt++)
        {
            using var home = new TestDirectory(); Directory.CreateDirectory(home.Root);
            await File.WriteAllTextAsync(Path.Combine(home.Root, "synthetic-mode.txt"), "cleanup-wait", ct);
            var start = new ProcessStartInfo(provider) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.Environment["CODEX_HOME"] = home.Root; start.ArgumentList.Add("--version");
            using var owned = Process.Start(start) ?? throw new IOException();
            using var witness = Process.GetProcessById(owned.Id);
            // Retain this exact process incarnation, rather than resolving a PID
            // after it has exited and could have been reused by another test.
            _ = witness.Handle;
            try
            {
                using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct); waiting.CancelAfter(TimeSpan.FromSeconds(5));
                Assert.Equal("READY", await owned.StandardOutput.ReadLineAsync(waiting.Token));
                var identity = System.Text.Json.JsonSerializer.Deserialize<ProcessIdentity>((await File.ReadAllLinesAsync(Path.Combine(home.Root, "synthetic-processes.jsonl"), ct)).Single())!;
                Assert.Equal(witness.Id, identity.pid); Assert.Equal(ProcessIdentityOf(witness), identity.startIdentity);
                Assert.False(witness.HasExited || ProcessIdentityOf(witness) != identity.startIdentity);
                Assert.False(witness.HasExited);
                ProxyTransportFactory.StopOwnedProxy(owned);
                Assert.True(witness.HasExited, "Owned process cleanup returned before the captured child exited.");
            }
            finally
            {
                if (!witness.HasExited) witness.Kill();
                await witness.WaitForExitAsync(ct);
            }
        }
    }

    private sealed class Proxy : IRpcTransportFactory
    {
        public int Starts;
        public Task<IRpcTransport> ConnectAsync(CancellationToken cancellationToken) { Starts++; return Task.FromResult<IRpcTransport>(new Transport()); }
    }
    private sealed class Transport : IRpcTransport
    {
        public Task SendAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<byte[]> ReceiveAsync(CancellationToken cancellationToken) => Task.FromResult("{}"u8.ToArray());
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
