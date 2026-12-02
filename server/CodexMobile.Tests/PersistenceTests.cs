using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Server.Hosting;
using Xunit;

namespace CodexMobile.Tests;

public sealed class PersistenceTests
{
    [Fact]
    public async Task PrivateDocumentsAreAtomicBoundedAndCannotEscapeRoot()
    {
        using var temporary = new TestDirectory(); var store = new PrivateDocuments(temporary.Root);
        await store.WriteAsync("nested/item.json", new byte[] { 1, 2, 3 }, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 1, 2, 3 }, await store.ReadAsync("nested/item.json", 3, cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadAsync("nested/item.json", 2, cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.WriteAsync("../outside", new byte[] { 4 }, cancellationToken: TestContext.Current.CancellationToken));
        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.WriteAsync("nested/item.json", new byte[] { 5 }, canceled.Token));
        Assert.Equal(new byte[] { 1, 2, 3 }, await store.ReadAsync("nested/item.json", 3, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Empty(Directory.EnumerateFiles(temporary.Root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task StateLeaseRefusesLiveOwnerAndReleasesOnlyItsOwnRecord()
    {
        using var temporary = new TestDirectory();
        await using var lease = await StateLease.AcquireAsync(temporary.Root, 17900, TestContext.Current.CancellationToken);
        var before = await File.ReadAllBytesAsync(Path.Combine(temporary.Root, "instance.lock"), cancellationToken: TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<IOException>(() => StateLease.AcquireAsync(temporary.Root, 17901, TestContext.Current.CancellationToken));
        Assert.Equal(before, await File.ReadAllBytesAsync(Path.Combine(temporary.Root, "instance.lock"), cancellationToken: TestContext.Current.CancellationToken));
        var replacement = System.Text.Encoding.UTF8.GetBytes("retained foreign record");
        await File.WriteAllBytesAsync(Path.Combine(temporary.Root, "instance.lock"), replacement, cancellationToken: TestContext.Current.CancellationToken);
        await lease.DisposeAsync(); Assert.Equal(replacement, await File.ReadAllBytesAsync(Path.Combine(temporary.Root, "instance.lock"), cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact(Timeout = 15000)]
    public async Task ConcurrentStartupRecoversOnlyADeadServerLeaseAndNeverStealsSnapshotsOrRecoveryGuards()
    {
        var ct = TestContext.Current.CancellationToken; using var home = new TestDirectory();
        Directory.CreateDirectory(home.Root);
        await File.WriteAllTextAsync(Path.Combine(home.Root, "synthetic-mode.txt"), "lease-exit", ct);
        var provider = Path.Combine(AppContext.BaseDirectory, "synthetic-native-provider", OperatingSystem.IsWindows() ? "CodexMobile.TestProvider.exe" : "CodexMobile.TestProvider");
        var start = new System.Diagnostics.ProcessStartInfo(provider) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["CODEX_HOME"] = home.Root; start.ArgumentList.Add("--version");
        using var dead = System.Diagnostics.Process.Start(start) ?? throw new IOException();
        await dead.WaitForExitAsync(ct); Assert.Equal(0, dead.ExitCode);
        var file = Path.Combine(home.Root, "instance.lock"); var guard = Path.Combine(home.Root, ".instance-recovery");
        await File.WriteAllTextAsync(file, System.Text.Json.JsonSerializer.Serialize(new { pid = dead.Id, port = 17900 }), ct);
        var old = await File.ReadAllBytesAsync(file, ct);
        await Assert.ThrowsAsync<CodexMobile.Core.Storage.SnapshotInUseException>(() => StateLease.AcquireSnapshotAsync(home.Root, "owned-snapshot", ct));
        Assert.Equal(old, await File.ReadAllBytesAsync(file, ct));
        async Task<StateLease?> Attempt(int port)
        { try { return await StateLease.AcquireAsync(home.Root, port, ct); } catch (IOException) { return null; } }
        var attempts = await Task.WhenAll(Task.Run(() => Attempt(17900), ct), Task.Run(() => Attempt(17901), ct));
        var owner = Assert.Single(attempts.OfType<StateLease>());
        try
        {
            using var record = System.Text.Json.JsonDocument.Parse(await File.ReadAllBytesAsync(file, ct));
            Assert.Equal(Environment.ProcessId, record.RootElement.GetProperty("pid").GetInt32());
            Assert.True(await owner.OwnsAsync(ct));
            await Assert.ThrowsAsync<CodexMobile.Core.Storage.SnapshotInUseException>(() => StateLease.AcquireSnapshotAsync(home.Root, "another-snapshot", ct));
        }
        finally { await owner.DisposeAsync(); }
        Assert.False(File.Exists(file));
        await using (var snapshot = await StateLease.AcquireSnapshotAsync(home.Root, "snapshot", ct))
        {
            var snapshotBytes = await File.ReadAllBytesAsync(file, ct);
            await Assert.ThrowsAsync<IOException>(() => StateLease.AcquireAsync(home.Root, 17900, ct));
            Assert.Equal(snapshotBytes, await File.ReadAllBytesAsync(file, ct));
        }
        var abandoned = System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new { pid = dead.Id, kind = "snapshot", snapshotId = "abandoned" }));
        await File.WriteAllBytesAsync(file, abandoned, ct);
        await Assert.ThrowsAsync<IOException>(() => StateLease.AcquireAsync(home.Root, 17900, ct));
        Assert.Equal(abandoned, await File.ReadAllBytesAsync(file, ct)); File.Delete(file);
        Directory.CreateDirectory(guard);
        await Assert.ThrowsAsync<IOException>(() => StateLease.AcquireAsync(home.Root, 17900, ct));
        Assert.True(Directory.Exists(guard)); Assert.False(File.Exists(file));
        Directory.Delete(guard);
        await using var recovered = await StateLease.AcquireAsync(home.Root, 17900, ct); Assert.True(await recovered.OwnsAsync(ct));
    }

    [Fact]
    public void ProductionRequiresTheExactExplicitTargetAndKeepsOtherStateGuards()
    {
        using var home = new TestDirectory();
        var state = Path.Combine(home.Root, "production"); var tray = Path.Combine(home.Root, "tray");
        ServerSettings Settings(ServerDeploymentMode mode, ServerDeploymentTarget? target, string? actual = null) => new()
        { DeploymentMode = mode, ProductionTarget = target, Port = 8787, StateDirectory = actual ?? state, ProtectedStateDirectories = [state, tray] };
        var exact = new ServerDeploymentTarget(state, 8787);
        Settings(ServerDeploymentMode.Production, exact).Validate();
        Assert.Throws<InvalidDataException>(() => Settings(ServerDeploymentMode.Preview, exact).Validate());
        Assert.Throws<InvalidDataException>(() => Settings((ServerDeploymentMode)99, exact).Validate());
        Assert.Throws<InvalidDataException>(() => Settings(ServerDeploymentMode.Production, null).Validate());
        Assert.Throws<InvalidDataException>(() => Settings(ServerDeploymentMode.Production, exact with { Port = 8789 }).Validate());
        Assert.Throws<InvalidDataException>(() => Settings(ServerDeploymentMode.Production, exact with { StateDirectory = tray }).Validate());
        // The exception is exact, never a parent/child exclusion bypass.
        var nested = Path.Combine(state, "nested");
        Assert.Throws<InvalidDataException>(() => Settings(ServerDeploymentMode.Production, new(nested, 8787), nested).Validate());
        Assert.Throws<InvalidDataException>(() => Settings(ServerDeploymentMode.Production, new(home.Root, 8787), home.Root).Validate());
        Assert.False(Directory.Exists(home.Root));
    }

    [Fact]
    public void PreviewRejectsProductionPortAndOverlappingStateBeforeWriting()
    {
        using var temporary = new TestDirectory();
        var exclusions = new[] { Path.Combine(temporary.Root, "production"), Path.Combine(temporary.Root, "tray") };
        Assert.True(PrivateDirectory.Overlaps(Path.GetPathRoot(temporary.Root)!, temporary.Root));
        new ServerSettings { StateDirectory = Path.Combine(temporary.Root, "candidate"), ProtectedStateDirectories = exclusions }.Validate();
        Assert.Throws<InvalidDataException>(() => new ServerSettings { StateDirectory = temporary.Root, ProtectedStateDirectories = exclusions }.Validate());
        Assert.Throws<InvalidDataException>(() => new ServerSettings { StateDirectory = Path.Combine(temporary.Root, "production", "child"), ProtectedStateDirectories = exclusions }.Validate());
        Assert.Throws<InvalidDataException>(() => new ServerSettings { Port = 8787, StateDirectory = Path.Combine(temporary.Root, "candidate"), ProtectedStateDirectories = exclusions }.Validate());
        Assert.False(Directory.Exists(temporary.Root));
    }
}
