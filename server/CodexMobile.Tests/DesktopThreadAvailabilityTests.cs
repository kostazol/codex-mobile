using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Composer;
using Xunit;

namespace CodexMobile.Tests;

public sealed class DesktopThreadAvailabilityTests
{
    private sealed class Archive(params bool?[] states) : IChatArchiveSource
    {
        internal int Reads;
        internal Action? BeforeRead;
        public Task<bool?> IsArchivedAsync(string id, string epoch, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); BeforeRead?.Invoke();
            return Task.FromResult(states[Math.Min(Reads++, states.Length - 1)]);
        }
        public Task EnsureArchiveReadyAsync(string id, CommandContext authority, CancellationToken ct) => throw new InvalidOperationException("Unexpected archive admission.");
        public Task ArchiveThreadAsync(string id, CommandContext authority, CancellationToken ct) => throw new InvalidOperationException("Unexpected native archive write.");
    }

    [Fact]
    public async Task ActiveCatalogProofPublishesAvailabilityWithArchiveExclusionAndNoNativeWrite()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer(); var epoch = await native.Context.IdentityAsync(ct); var scope = native.Context.Capture(epoch);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        var factory = new FixtureDesktopFactory(); await using var desktop = new DesktopIpcClient(factory, native.Clock);
        var archive = new Archive(false, false); var admitted = false;
        archive.BeforeRead = () => Assert.Equal("archive_busy", Assert.Throws<ApiFault>(() => sessions.HoldArchive("created", scope)).Code);
        var available = await new DesktopThreadAvailability(native.Context, sessions, archive, desktop).AnnounceAsync(scope, "created", () => { admitted = true; return Task.CompletedTask; }, ct);
        Assert.True(available); Assert.True(admitted); Assert.Equal(2, archive.Reads);
        var notification = await factory.Connections.Last().Next("thread-unarchived", ct);
        Assert.Equal(1, notification["version"]!.GetValue<int>());
        Assert.Equal("created", notification["params"]!["conversationId"]!.GetValue<string>());
        Assert.Equal("local", notification["params"]!["hostId"]!.GetValue<string>());
        using var released = sessions.HoldArchive("created", scope);
        Assert.DoesNotContain(native.Requests, request => request.GetProperty("method").GetString() is "thread/resume" or "turn/start" or "thread/archive" or "thread/unarchive");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public async Task ArchivedOrUnknownCatalogCannotPublishAvailability(bool? state)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer(); var epoch = await native.Context.IdentityAsync(ct); var scope = native.Context.Capture(epoch);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        var factory = new FixtureDesktopFactory(); await using var desktop = new DesktopIpcClient(factory, native.Clock);
        var availability = new DesktopThreadAvailability(native.Context, sessions, new Archive(state), desktop);
        Task Admit() => throw new InvalidOperationException("Unexpected availability admission.");
        if (state is null)
        {
            var failure = await Assert.ThrowsAsync<DesktopAvailabilityNotDispatched>(() => availability.AnnounceAsync(scope, "created", Admit, ct));
            Assert.Equal("desktop_projects_unavailable", Assert.IsType<ApiFault>(failure.InnerException).Code);
        }
        else Assert.False(await availability.AnnounceAsync(scope, "created", Admit, ct));
        Assert.Empty(factory.Connections);
    }

    [Fact]
    public async Task DesktopGenerationChangeBeforeTheFirstByteIsKnownNonDispatch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        var epoch = await native.Context.IdentityAsync(ct);
        var scope = native.Context.Capture(epoch);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        var factory = new FixtureDesktopFactory();
        await using var desktop = new DesktopIpcClient(factory, native.Clock);
        var availability = new DesktopThreadAvailability(native.Context, sessions, new Archive(false), desktop);
        var admitted = false;
        async Task Admit()
        {
            admitted = true;
            await desktop.RetireAsync(desktop.Generation);
        }

        var failure = await Assert.ThrowsAsync<DesktopAvailabilityNotDispatched>(() => availability.AnnounceAsync(scope, "created", Admit, ct));

        Assert.True(admitted);
        Assert.Equal("desktop_unavailable", Assert.IsType<ApiFault>(failure.InnerException).Code);
        var stream = Assert.Single(factory.Connections);
        Assert.Equal(new[] { "initialize" }, stream.Methods.ToArray());
        Assert.Equal(1, stream.HeaderWrites);
    }

    [Fact]
    public async Task SourceChangeAtThePublicationWriterIsKnownNonDispatch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        var epoch = await native.Context.IdentityAsync(ct);
        var scope = native.Context.Capture(epoch);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        var factory = new FixtureDesktopFactory();
        await using var desktop = new DesktopIpcClient(factory, native.Clock);
        var availability = new DesktopThreadAvailability(native.Context, sessions, new Archive(false), desktop);
        async Task Admit()
        {
            native.AccountId = "another-account";
            await native.Context.IdentityAsync(ct);
        }

        var failure = await Assert.ThrowsAsync<DesktopAvailabilityNotDispatched>(() => availability.AnnounceAsync(scope, "created", Admit, ct));

        Assert.Equal("source_changed", Assert.IsType<ApiFault>(failure.InnerException).Code);
        var stream = Assert.Single(factory.Connections);
        Assert.Equal(new[] { "initialize" }, stream.Methods.ToArray());
        Assert.Equal(1, stream.HeaderWrites);
        Assert.True(desktop.Available);
    }

    [Fact]
    public async Task AdmissionFailurePreservesTheOriginalExceptionBeforePublication()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        var epoch = await native.Context.IdentityAsync(ct);
        var scope = native.Context.Capture(epoch);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        var factory = new FixtureDesktopFactory();
        await using var desktop = new DesktopIpcClient(factory, native.Clock);
        var availability = new DesktopThreadAvailability(native.Context, sessions, new Archive(false), desktop);
        var original = new InvalidOperationException("Synthetic admission failure.");

        var failure = await Assert.ThrowsAsync<DesktopAvailabilityNotDispatched>(() => availability.AnnounceAsync(scope, "created", () => throw original, ct));

        Assert.Same(original, failure.InnerException);
        Assert.Equal(new[] { "initialize" }, Assert.Single(factory.Connections).Methods.ToArray());
        using var released = sessions.HoldArchive("created", scope);
    }

    [Fact]
    public async Task ActiveReconciliationReturnsAvailabilityWithoutOpeningDesktop()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        var epoch = await native.Context.IdentityAsync(ct);
        var scope = native.Context.Capture(epoch);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        var factory = new FixtureDesktopFactory();
        await using var desktop = new DesktopIpcClient(factory, native.Clock);
        var archive = new Archive(false);
        archive.BeforeRead = () => Assert.Equal("archive_busy", Assert.Throws<ApiFault>(() => sessions.HoldArchive("created", scope)).Code);
        var availability = new DesktopThreadAvailability(native.Context, sessions, archive, desktop);

        Assert.True(await availability.ReconcileAsync(scope, "created", ct));

        Assert.Equal(1, archive.Reads);
        Assert.Empty(factory.Connections);
        using var released = sessions.HoldArchive("created", scope);
    }

    [Fact]
    public async Task ExternalArchiveAfterTheFirstProofPublishesTheReconciledArchivedStateInOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer(); var epoch = await native.Context.IdentityAsync(ct); var scope = native.Context.Capture(epoch);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        var factory = new FixtureDesktopFactory(); await using var desktop = new DesktopIpcClient(factory, native.Clock);
        var available = await new DesktopThreadAvailability(native.Context, sessions, new Archive(false, true), desktop).AnnounceAsync(scope, "created", () => Task.CompletedTask, ct);
        Assert.False(available);
        var stream = factory.Connections.Last();
        await stream.Next("thread-unarchived", ct);
        var archived = await stream.Next("thread-archived", ct);
        Assert.Equal(2, archived["version"]!.GetValue<int>());
    }

    [Fact]
    public async Task UnknownReadbackKeepsTheNotificationOutcomeUnconfirmed()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer(); var epoch = await native.Context.IdentityAsync(ct); var scope = native.Context.Capture(epoch);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        var factory = new FixtureDesktopFactory(); await using var desktop = new DesktopIpcClient(factory, native.Clock);
        var archive = new Archive(false, null, true);
        var availability = new DesktopThreadAvailability(native.Context, sessions, archive, desktop);
        Assert.Equal("desktop_projects_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => availability.AnnounceAsync(scope, "created", () => Task.CompletedTask, ct))).Code);
        await factory.Connections.Last().Next("thread-unarchived", ct);
        Assert.DoesNotContain("thread-archived", factory.Connections.Last().Methods);

        Assert.False(await availability.ReconcileAsync(scope, "created", ct));

        var stream = Assert.Single(factory.Connections);
        var reconciled = await stream.Next("thread-archived", ct);
        Assert.Equal(2, reconciled["version"]!.GetValue<int>());
        Assert.Equal(3, archive.Reads);
        Assert.Equal(1, stream.Methods.Count(method => method == "thread-unarchived"));
        Assert.Equal(1, stream.Methods.Count(method => method == "thread-archived"));
    }

    [Fact]
    public async Task FailureAfterWireAdmissionPreservesTheOriginalException()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var native = new NativeSourcePeer();
        var epoch = await native.Context.IdentityAsync(ct);
        var scope = native.Context.Capture(epoch);
        await using var sessions = new NativeSessionConnection(native.Context, native.Rpc, native.Observations);
        var factory = new FixtureDesktopFactory();
        await using var desktop = new DesktopIpcClient(factory, native.Clock);
        var archive = new Archive(false);
        var original = new InvalidOperationException("Synthetic post-notification read failure.");
        archive.BeforeRead = () => { if (archive.Reads == 1) throw original; };
        var availability = new DesktopThreadAvailability(native.Context, sessions, archive, desktop);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => availability.AnnounceAsync(scope, "created", () => Task.CompletedTask, ct));

        Assert.Same(original, failure);
        await Assert.Single(factory.Connections).Next("thread-unarchived", ct);
        using var released = sessions.HoldArchive("created", scope);
    }
}
