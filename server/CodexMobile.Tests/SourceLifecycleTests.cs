using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Server.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class BlockedSourceResource : IAsyncDisposable
{
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Disposals;
    public async ValueTask DisposeAsync() { Interlocked.Increment(ref Disposals); Started.TrySetResult(); await Release.Task; }
}

public sealed class SourceLifecycleTests
{
    [Fact(Timeout = 30000)]
    public async Task NativeSnapshotChangesOnSameAccountReconnectAndNeverSerializesAuthority()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new NativeSourcePeer(); var epoch = await peer.Source.IdentityAsync(ct); var old = peer.Source.CaptureSnapshot(epoch); old.RequireCurrent();
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); peer.Rpc.Disconnected += () => disconnected.TrySetResult(); peer.Stream.Disconnect(); await disconnected.Task.WaitAsync(ct);
        Assert.Equal("source_changed", Assert.Throws<CodexMobile.Core.ApiFault>(old.RequireCurrent).Code); peer.Clock.Now += TimeSpan.FromSeconds(31);
        Assert.Equal(epoch, await peer.Source.IdentityAsync(ct)); var fresh = peer.Source.CaptureSnapshot(epoch); fresh.RequireCurrent(); Assert.True(fresh.Version > old.Version); Assert.Equal(2, peer.Factory.Connections.Count);
        Assert.Equal("{}", JsonSerializer.Serialize(fresh)); Assert.DoesNotContain(epoch, fresh.ToString(), StringComparison.Ordinal); Assert.Equal("source_changed", Assert.Throws<CodexMobile.Core.ApiFault>(old.RequireCurrent).Code);
    }
    [Fact(Timeout = 30000)]
    public async Task SourceDisposalSharesCompletionCancelsReadsAndDrainsEveryOwnedResource()
    {
        var ct = TestContext.Current.CancellationToken; var resource = new BlockedSourceResource(); await using var peer = new NativeSourcePeer(null, resource);
        try
        {
            var epoch = await peer.Source.IdentityAsync(ct); peer.HoldThreads = true;
            var read = peer.Source.SessionStatusAsync("fixture", epoch, ct); await peer.HeldThreads.Reader.ReadAsync(ct);
            var first = peer.Source.DisposeAsync().AsTask(); var second = peer.Source.DisposeAsync().AsTask();
            await resource.Started.Task.WaitAsync(ct); Assert.False(first.IsCompleted); Assert.False(second.IsCompleted);
            Assert.NotNull(await Record.ExceptionAsync(() => read)); Assert.True(peer.Stream.Closed);
            resource.Release.TrySetResult(); await Task.WhenAll(first, second); Assert.Equal(1, resource.Disposals);
        }
        finally { resource.Release.TrySetResult(); }
    }

    private sealed class BlockingSource(BlockedSourceResource resource) : ICodexSource
    {
        public Capabilities Capabilities => new();
        public SourceHealth Health => new("ready", null);
        public Task<string> IdentityAsync(CancellationToken ct) => Task.FromResult("synthetic");
        public ValueTask DisposeAsync() => resource.DisposeAsync();
    }
    [Fact(Timeout = 30000)]
    public async Task HostRetainsTheStateLeaseUntilNativeSourceCleanupFinishes()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); var resource = new BlockedSourceResource();
        var documents = new PrivateDocuments(directory.Root); var source = new BlockingSource(resource);
        var lifetime = new ServerLifetime(new ServerSettings { StateDirectory = directory.Root, Port = 17900 }, documents, new DeviceAuthorization(documents, new TestClock()), source);
        await lifetime.StartAsync(ct);
        try
        {
            var stopping = lifetime.StopAsync(ct); await resource.Started.Task.WaitAsync(ct);
            Assert.False(stopping.IsCompleted); await Assert.ThrowsAsync<IOException>(() => StateLease.AcquireAsync(directory.Root, 17901, ct));
            resource.Release.TrySetResult(); await stopping;
            await using var next = await StateLease.AcquireAsync(directory.Root, 17901, ct);
            Assert.NotNull(await documents.ReadAsync("devices.json", 1048576, ct)); Assert.Equal(1, resource.Disposals);
        }
        finally { resource.Release.TrySetResult(); await lifetime.DisposeAsync(); }
    }

    [Fact(Timeout = 30000)]
    public async Task NativeCompositionRequiresExplicitOptInAndDoesNotOpenAProfileDuringConstruction()
    {
        using var directory = new TestDirectory(); var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(directory.Root);
        var executable = Path.Combine(directory.Root, "synthetic-not-executed.exe"); await File.WriteAllBytesAsync(executable, [1], ct);
        var marker = Path.Combine(directory.Root, "auth.json"); byte[] bytes = [12, 34, 56]; await File.WriteAllBytesAsync(marker, bytes, ct);
        foreach (var enabled in new[] { false, true })
        {
            var services = new ServiceCollection(); services.AddSingleton<TimeProvider>(TimeProvider.System);
            services.AddSingleton<IPrivateDocuments>(new MemoryDocuments());
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Bff:Native:Enabled"] = enabled.ToString(), ["Bff:Native:CodexHome"] = directory.Root,
                ["Bff:Native:CodexExecutable"] = executable, ["Bff:Native:ObservationMode"] = "session"
            }).Build()); services.AddCodexSource();
            await using var provider = services.BuildServiceProvider(); var source = provider.GetRequiredService<ICodexSource>();
            Assert.Equal(enabled, source is NativeCodexSource); Assert.Equal(enabled ? "waiting" : "not-configured", source.Health.Phase);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(marker, ct));
        }
        Assert.Throws<InvalidDataException>(() => new NativeSourceSettings { Enabled = true, CodexHome = directory.Root, CodexExecutable = executable, ObservationMode = "take-over" }.Validate());
        Assert.Throws<InvalidDataException>(() => new NativeSourceSettings { Enabled = true, CodexHome = directory.Root, CodexExecutable = executable, ObservationMode = "shared" }.Validate());
        new NativeSourceSettings { Enabled = true, CodexHome = directory.Root, CodexExecutable = executable, ObservationMode = "shared", StartDaemon = true }.Validate();
    }

    [Fact]
    public void NativeAccountAndReadScopesNeverSerializePrivateAuthority()
    {
        object[] values = [new NativeAccountObservation("private-epoch", "private-workspace", 1, () => true), new NativeReadScope("private-epoch", "private-workspace", 1, 1)];
        foreach (var value in values) { Assert.Equal("{}", JsonSerializer.Serialize(value)); Assert.DoesNotContain("private", value.ToString()!, StringComparison.OrdinalIgnoreCase); }
    }
    private sealed class ThrowingResource : IAsyncDisposable
    { public ValueTask DisposeAsync() => throw new IOException("Synthetic synchronous cleanup failure."); }
    [Fact(Timeout = 30000)]
    public async Task SourceCleanupFailureStillAttemptsAllOtherOwnedResources()
    {
        var resource = new BlockedSourceResource(); var peer = new NativeSourcePeer(null, new ThrowingResource(), resource); var ct = TestContext.Current.CancellationToken;
        await peer.Source.IdentityAsync(ct); var dispose = peer.DisposeAsync().AsTask();
        try { await resource.Started.Task.WaitAsync(ct); Assert.True(peer.Stream.Closed); resource.Release.TrySetResult(); await Assert.ThrowsAsync<IOException>(() => dispose); Assert.Equal(1, resource.Disposals); }
        finally { resource.Release.TrySetResult(); }
    }
    private sealed class FailingSource : ICodexSource
    {
        public Capabilities Capabilities => new(); public SourceHealth Health => new("closed", null);
        public Task<string> IdentityAsync(CancellationToken ct) => Task.FromResult("synthetic");
        public ValueTask DisposeAsync() => throw new IOException("Synthetic source cleanup failure.");
    }
    [Fact(Timeout = 30000)]
    public async Task HostCleanupFailureStillReleasesItsOwnAuthorityAndStateLease()
    {
        using var directory = new TestDirectory(); var ct = TestContext.Current.CancellationToken; var documents = new PrivateDocuments(directory.Root);
        var lifetime = new ServerLifetime(new ServerSettings { StateDirectory = directory.Root, Port = 17900 }, documents, new DeviceAuthorization(documents, new TestClock()), new FailingSource());
        await lifetime.StartAsync(ct); await Assert.ThrowsAsync<IOException>(() => lifetime.StopAsync(ct));
        Assert.False(File.Exists(Path.Combine(directory.Root, "admin.json"))); Assert.False(File.Exists(Path.Combine(directory.Root, "instance.lock")));
        await using var next = await StateLease.AcquireAsync(directory.Root, 17901, ct); Assert.NotNull(await documents.ReadAsync("devices.json", 1048576, ct));
    }
}
