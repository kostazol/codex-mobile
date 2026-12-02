using CodexMobile.Core.Authorization;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Server.Hosting;
using Xunit;

namespace CodexMobile.Tests;

public sealed class ServerLifetimeTests
{
    [Fact]
    public async Task HostStopAwaitsPrivateCleanupBeforeReturningToItsOwner()
    {
        using var directory = new TestDirectory(); var ct = TestContext.Current.CancellationToken;
        var documents = new PrivateDocuments(directory.Root);
        var lifetime = new ServerLifetime(new ServerSettings { StateDirectory = directory.Root, Port = 17900 }, documents, new DeviceAuthorization(documents, new TestClock()), new DisconnectedSource());
        await lifetime.StartAsync(ct);
        await Task.WhenAll(lifetime.StopAsync(ct), lifetime.DisposeAsync().AsTask());
        Assert.False(File.Exists(Path.Combine(directory.Root, "admin.json")));
        Assert.False(File.Exists(Path.Combine(directory.Root, "instance.lock")));
        Assert.NotNull(await documents.ReadAsync("devices.json", 1024 * 1024, ct));
    }

    [Fact]
    public async Task ConcurrentHostDisposalSharesOneCleanupAndReleasesOnlyItsOwnFiles()
    {
        using var directory = new TestDirectory(); var ct = TestContext.Current.CancellationToken;
        var documents = new PrivateDocuments(directory.Root);
        var settings = new ServerSettings { StateDirectory = directory.Root, Port = 17900 };
        var authorization = new DeviceAuthorization(documents, new TestClock());
        var lifetime = new ServerLifetime(settings, documents, authorization, new DisconnectedSource());
        await lifetime.StartAsync(ct);
        var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopping = Enumerable.Range(0, 64).Select(_ => Task.Run(async () =>
        {
            await begin.Task.WaitAsync(ct); await lifetime.DisposeAsync();
        }, ct)).ToArray();
        begin.SetResult(); await Task.WhenAll(stopping);
        Assert.False(lifetime.Ready); Assert.False(File.Exists(Path.Combine(directory.Root, "admin.json")));
        Assert.False(File.Exists(Path.Combine(directory.Root, "instance.lock")));
        await lifetime.DisposeAsync();
        Assert.NotNull(await documents.ReadAsync("devices.json", 1024 * 1024, ct));
    }
}
