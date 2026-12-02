using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class FixtureDesktopStream : Stream
{
    private readonly Channel<byte[]> incoming = Channel.CreateUnbounded<byte[]>();
    private readonly MemoryStream outgoing = new();
    private byte[]? pending; private int offset;
    private long lastBodyBlocked, lastBodyReleased, lastFrameCompleted, lastReplyQueued, lastBytesRead;
    private int completedFrames, queuedReplies;
    // Bounded test-only diagnostics: never include frame contents or identifiers.
    public string Diagnostics() => JsonSerializer.Serialize(new { headers = HeaderWrites, frames = completedFrames, replies = queuedReplies, Closed,
        lastBodyBlocked, lastBodyReleased, lastFrameCompleted, lastReplyQueued, lastBytesRead });
    public Channel<JsonObject> Sent { get; } = Channel.CreateUnbounded<JsonObject>();
    public bool AutoInitialize { get; set; } = true;
    public bool Closed { get; private set; }
    public TaskCompletionSource? DelayClose { get; set; }
    public TaskCompletionSource Closing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ConcurrentQueue<string> Methods { get; } = new();
    public bool BlockBodyWrites { get; set; }
    public TaskCompletionSource? BodyWriteRelease { get; set; }
    public TaskCompletionSource BodyWriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int HeaderWrites;
    public void Feed(string json) => incoming.Writer.TryWrite(DesktopFrameTests.Frame(json));
    public void Reply(JsonObject request, object result, string? method = null)
    {
        Interlocked.Increment(ref queuedReplies); Interlocked.Exchange(ref lastReplyQueued, System.Diagnostics.Stopwatch.GetTimestamp());
        Feed(JsonSerializer.Serialize(new { type = "response", requestId = request["requestId"]!.GetValue<string>(), method = method ?? request["method"]!.GetValue<string>(), resultType = "success", result }, ApiJson.Wire));
    }
    public void Disconnect() => incoming.Writer.TryComplete();
    public async Task<JsonObject> Next(string method, CancellationToken cancellationToken)
    {
        while (true) { var value = await Sent.Reader.ReadAsync(cancellationToken); if (value["method"]?.GetValue<string>() == method) return value; }
    }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (pending is null || offset == pending.Length)
        {
            if (!await incoming.Reader.WaitToReadAsync(cancellationToken)) return 0;
            pending = await incoming.Reader.ReadAsync(cancellationToken); offset = 0;
        }
        var count = Math.Min(buffer.Length, pending.Length - offset); pending.AsSpan(offset, count).CopyTo(buffer.Span); offset += count; Interlocked.Exchange(ref lastBytesRead, System.Diagnostics.Stopwatch.GetTimestamp()); return count;
    }
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.Length == 4) Interlocked.Increment(ref HeaderWrites);
        if (BlockBodyWrites && outgoing.Length == 4)
        {
            Interlocked.Exchange(ref lastBodyBlocked, System.Diagnostics.Stopwatch.GetTimestamp()); BodyWriteStarted.TrySetResult();
            if (BodyWriteRelease is { } release) await release.Task.WaitAsync(cancellationToken); else await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            Interlocked.Exchange(ref lastBodyReleased, System.Diagnostics.Stopwatch.GetTimestamp());
        }
        cancellationToken.ThrowIfCancellationRequested(); if (Closed) throw new IOException(); outgoing.Write(buffer.Span);
        var bytes = outgoing.GetBuffer();
        if (outgoing.Length >= 4 && outgoing.Length == BinaryPrimitives.ReadUInt32LittleEndian(bytes) + 4)
        {
            var message = JsonNode.Parse(bytes.AsSpan(4, (int)outgoing.Length - 4))!.AsObject(); outgoing.SetLength(0); Interlocked.Increment(ref completedFrames); Interlocked.Exchange(ref lastFrameCompleted, System.Diagnostics.Stopwatch.GetTimestamp());
            var method = message["method"]?.GetValue<string>(); if (method is not null) Methods.Enqueue(method);
            if (method == "initialize" && AutoInitialize) Reply(message, new { clientId = "fixture-observer" });
            Sent.Writer.TryWrite(message);
        }
    }
    public override async ValueTask DisposeAsync()
    {
        Closing.TrySetResult(); if (DelayClose is not null) await DelayClose.Task; Closed = true; incoming.Writer.TryComplete(); GC.SuppressFinalize(this);
    }
    public override void Flush() { }
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public override bool CanRead => !Closed; public override bool CanWrite => !Closed; public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException(); public override void SetLength(long value) => throw new NotSupportedException();
}
internal sealed class FixtureDesktopFactory : IDesktopIpcTransportFactory
{
    public ConcurrentQueue<FixtureDesktopStream> Connections { get; } = new();
    public Func<FixtureDesktopStream> Create { get; set; } = () => new();
    public Task<Stream> ConnectAsync(CancellationToken cancellationToken)
    { cancellationToken.ThrowIfCancellationRequested(); var value = Create(); Connections.Enqueue(value); return Task.FromResult<Stream>(value); }
}

public sealed class DesktopIpcTests
{
    [Fact]
    public async Task CanceledPartialDesktopFrameFencesAlreadyQueuedWritersBeforeReleasingTheirSlot()
    {
        var ct = TestContext.Current.CancellationToken;
        for (var iteration = 0; iteration < 16; iteration++)
        {
            var factory = new FixtureDesktopFactory(); await using var client = new DesktopIpcClient(factory, new AccountClock()); await client.StartAsync(ct); var stream = factory.Connections.Single(); stream.BlockBodyWrites = true;
            using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var first = client.RequestAsync(DesktopOperation.DiscoverOwner, new { }, null, canceled.Token); await stream.BodyWriteStarted.Task.WaitAsync(ct);
            var queued = Enumerable.Range(0, 8).Select(_ => client.RequestAsync(DesktopOperation.DiscoverOwner, new { }, null, ct)).ToArray();
            canceled.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            foreach (var read in queued) await Assert.ThrowsAsync<ApiFault>(() => read);
            Assert.Equal(2, stream.HeaderWrites); Assert.True(stream.Closed);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanceledPartialDesktopFrameRetiresTheConnectionBeforeAnyFurtherRequest(bool mutation)
    {
        var ct = TestContext.Current.CancellationToken; var clock = new AccountClock(); var factory = new FixtureDesktopFactory();
        await using var client = new DesktopIpcClient(factory, clock); await client.StartAsync(ct); var stream = factory.Connections.Single(); stream.BlockBodyWrites = true;
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var request = client.RequestAsync(mutation ? DesktopOperation.StartTurn : DesktopOperation.DiscoverOwner, new { conversationId = "fixture" }, mutation ? "owner" : null, canceled.Token);
        await stream.BodyWriteStarted.Task.WaitAsync(ct); canceled.Cancel();
        if (mutation) Assert.Equal("command_outcome_unknown", (await Assert.ThrowsAsync<ApiFault>(() => request)).Code);
        else await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        Assert.True(stream.Closed); Assert.False(client.Available);
        Assert.Equal("desktop_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => client.StartAsync(ct))).Code); Assert.Single(factory.Connections);
        clock.Now += TimeSpan.FromSeconds(31); await client.StartAsync(ct); Assert.Equal(2, factory.Connections.Count);
        Assert.DoesNotContain("thread-follower-start-turn", factory.Connections.Last().Methods);
    }

    [Fact]
    public async Task DesktopHandshakeIsSharedAndOwnedCommandsCarryAuditedVersionsAndTargets()
    {
        var ct = TestContext.Current.CancellationToken; var stream = new FixtureDesktopStream { AutoInitialize = false }; var factory = new FixtureDesktopFactory { Create = () => stream };
        await using var client = new DesktopIpcClient(factory, new AccountClock());
        var start = client.StartAsync(ct); var initialize = await stream.Next("initialize", ct);
        Assert.Equal(0, initialize["version"]!.GetValue<int>()); Assert.Equal("codex-mobile-observer", initialize["params"]!["clientType"]!.GetValue<string>());
        var second = client.StartAsync(ct); Assert.False(second.IsCompleted); stream.Reply(initialize, new { clientId = "observer" }); await Task.WhenAll(start, second);
        var command = client.RequestAsync(DesktopOperation.InterruptTurn, new { conversationId = "fixture", expectedTurnId = "active" }, "owner", ct);
        var request = await stream.Next("thread-follower-interrupt-turn", ct); Assert.Equal(4, request["version"]!.GetValue<int>()); Assert.Equal("owner", request["targetClientId"]!.GetValue<string>());
        Assert.Equal("observer", request["sourceClientId"]!.GetValue<string>()); Assert.Equal(10000, request["timeoutMs"]!.GetValue<int>());
        stream.Reply(request, new { ok = true, interruptedTurnId = "active", goalPauseError = (object?)null }); await command;
        Assert.Single(factory.Connections); Assert.True(client.Available);
    }

    [Fact]
    public async Task DesktopLostAcknowledgementNeverReplaysAndReadAdmissionIsBounded()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new AccountClock(); var factory = new FixtureDesktopFactory();
        await using var client = new DesktopIpcClient(factory, clock); await client.StartAsync(ct); var old = factory.Connections.Single();
        var command = client.RequestAsync(DesktopOperation.StartTurn, new { conversationId = "fixture" }, "owner", ct); await old.Next("thread-follower-start-turn", ct); old.Disconnect();
        Assert.Equal("command_outcome_unknown", (await Assert.ThrowsAsync<ApiFault>(() => command)).Code); Assert.True(old.Closed);
        Assert.Equal("desktop_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => client.StartAsync(ct))).Code);
        clock.Now += TimeSpan.FromSeconds(31); await client.StartAsync(ct); var current = factory.Connections.Last();
        Assert.Equal(1, factory.Connections.Sum(value => value.Methods.Count(method => method == "thread-follower-start-turn")));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var reads = Enumerable.Range(0, 16).Select(_ => client.RequestAsync(DesktopOperation.DiscoverOwner, new { conversationId = "fixture" }, null, cancel.Token)).ToArray();
        for (var index = 0; index < 16; index++) await current.Next("thread-owner-discovery", ct);
        Assert.Equal("source_busy", (await Assert.ThrowsAsync<ApiFault>(() => client.RequestAsync(DesktopOperation.DiscoverOwner, new { }, null, ct))).Code);
        cancel.Cancel(); foreach (var read in reads) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
    }

    [Fact]
    public async Task DesktopClaimProjectionOnlyRetainsContextForItsPendingOperation()
    {
        var ct = TestContext.Current.CancellationToken; var factory = new FixtureDesktopFactory(); await using var client = new DesktopIpcClient(factory, new AccountClock()); await client.StartAsync(ct); var stream = factory.Connections.Single();
        var read = client.RequestAsync(DesktopOperation.DiscoverOwner, new { }, null, ct); var request = await stream.Next("thread-owner-discovery", ct);
        stream.Reply(request, new { removed = new { privateContext = "must-discard" } }, "thread-follower-remove-queued-message");
        Assert.False((await read)["result"]!.AsObject().ContainsKey("removed"));
        var claim = client.RequestAsync(DesktopOperation.RemoveQueuedMessage, new { conversationId = "fixture", messageId = "queued" }, "owner", ct);
        request = await stream.Next("thread-follower-remove-queued-message", ct); stream.Reply(request, new { removed = new { serverSubmission = new { id = "queued", input = new[] { new { type = "text", text = "context" } } } } });
        Assert.Equal("context", (await claim)["result"]!["removed"]!["serverSubmission"]!["input"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task DesktopMismatchedCommandRepliesStayUncertainAndDiscoveryNeverClaimsOwnership()
    {
        var ct = TestContext.Current.CancellationToken; var factory = new FixtureDesktopFactory(); await using var client = new DesktopIpcClient(factory, new AccountClock()); await client.StartAsync(ct); var stream = factory.Connections.Single();
        stream.Feed("{\"type\":\"client-discovery-request\",\"requestId\":\"discovery\"}");
        var response = await stream.Sent.Reader.ReadAsync(ct);
        while (response["type"]?.GetValue<string>() != "client-discovery-response") response = await stream.Sent.Reader.ReadAsync(ct);
        Assert.False(response["response"]!["canHandle"]!.GetValue<bool>());
        var command = client.RequestAsync(DesktopOperation.StartTurn, new { }, "owner", ct); var request = await stream.Next("thread-follower-start-turn", ct);
        stream.Reply(request, new { result = new { turn = new { id = "turn" } } }, "other-method");
        Assert.Equal("command_outcome_unknown", (await Assert.ThrowsAsync<ApiFault>(() => command)).Code);
    }

    [Fact]
    public async Task DesktopObserversAndDisposalAreGenerationFencedAndShareTheirCompletion()
    {
        var ct = TestContext.Current.CancellationToken; var factory = new FixtureDesktopFactory(); var client = new DesktopIpcClient(factory, new AccountClock());
        await client.StartAsync(ct); var stream = factory.Connections.Single(); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); stream.DelayClose = release;
        var first = client.DisposeAsync().AsTask(); await stream.Closing.Task.WaitAsync(ct); var second = client.DisposeAsync().AsTask(); Assert.False(second.IsCompleted);
        release.SetResult(); await Task.WhenAll(first, second); Assert.True(stream.Closed); Assert.False(client.Available); Assert.Equal("closed", client.Phase);
        Assert.Equal("desktop_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => client.StartAsync(ct))).Code); Assert.Single(factory.Connections);
    }

    [Fact]
    public async Task DesktopFollowingAndObservationUseOnlyTheirCurrentGeneration()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new AccountClock(); var factory = new FixtureDesktopFactory();
        await using var client = new DesktopIpcClient(factory, clock); await client.StartAsync(ct); var stream = factory.Connections.Single(); var generation = client.Generation;
        await client.SetFollowingAsync("fixture", "owner", true, generation, ct);
        var following = await stream.Next("thread-stream-following-changed", ct); Assert.Equal("broadcast", following["type"]!.GetValue<string>());
        Assert.True(following["params"]!["following"]!.GetValue<bool>()); Assert.Equal("owner", following["targetClientIds"]![0]!.GetValue<string>());
        var observed = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Broadcast += value => observed.TrySetResult(value);
        stream.Feed("{\"type\":\"broadcast\",\"method\":\"thread-stream-state-changed\",\"params\":{\"change\":{\"conversationState\":{\"resumeState\":\"resumed\",\"turns\":[{\"turnId\":\"turn\",\"items\":[{\"text\":\"private\"}]}]}}}}");
        Assert.DoesNotContain("private", (await observed.Task.WaitAsync(ct)).ToJsonString());
        var read = client.RequestAsync(DesktopOperation.DiscoverOwner, new { }, null, ct); await stream.Next("thread-owner-discovery", ct); stream.Disconnect(); await Assert.ThrowsAsync<ApiFault>(() => read);
        clock.Now += TimeSpan.FromSeconds(31);
        Assert.Equal("desktop_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => client.RequestAsync(DesktopOperation.StartTurn, new { }, "owner", ct))).Code); Assert.Single(factory.Connections);
        await client.StartAsync(ct); Assert.True(client.Generation > generation);
        Assert.Equal("desktop_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => client.SetFollowingAsync("fixture", "owner", true, generation, ct))).Code);
        Assert.DoesNotContain("thread-stream-following-changed", factory.Connections.Last().Methods);
    }

    [Theory]
    [InlineData(false, "thread-unarchived", 1)]
    [InlineData(true, "thread-archived", 2)]
    public async Task ArchiveStatePublicationUsesTheAuditedEnvelopeAndActualClientIdentity(bool archived, string method, int version)
    {
        var ct = TestContext.Current.CancellationToken;
        var stream = new FixtureDesktopStream { AutoInitialize = false };
        var factory = new FixtureDesktopFactory { Create = () => stream };
        await using var client = new DesktopIpcClient(factory, new AccountClock());
        var starting = client.StartAsync(ct);
        var initialize = await stream.Next("initialize", ct);
        stream.Reply(initialize, new { clientId = "archive-observer" });
        await starting;
        var admissions = 0;

        await client.PublishArchiveStateAsync("fixture-thread_1", archived, client.Generation, ct, () =>
        {
            admissions++;
            Assert.Equal(1, stream.HeaderWrites);
        });

        var publication = await stream.Next(method, ct);
        Assert.Equal(new[] { "method", "params", "sourceClientId", "type", "version" }, publication.Select(pair => pair.Key).Order().ToArray());
        Assert.Equal("broadcast", publication["type"]!.GetValue<string>());
        Assert.Equal("archive-observer", publication["sourceClientId"]!.GetValue<string>());
        Assert.Equal(version, publication["version"]!.GetValue<int>());
        var parameters = publication["params"]!.AsObject();
        Assert.Equal(new[] { "conversationId", "hostId" }, parameters.Select(pair => pair.Key).Order().ToArray());
        Assert.Equal("local", parameters["hostId"]!.GetValue<string>());
        Assert.Equal("fixture-thread_1", parameters["conversationId"]!.GetValue<string>());
        Assert.Equal(1, admissions);
        Assert.Equal(new[] { "initialize", method }, stream.Methods.ToArray());
        Assert.True(client.Available);
        Assert.Single(factory.Connections);
    }

    [Fact]
    public async Task ArchiveStatePublicationRejectsInvalidThreadIdsBeforeConnectingOrAdmitting()
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureDesktopFactory();
        await using var client = new DesktopIpcClient(factory, new AccountClock());
        var admitted = false;
        string?[] invalidIds = [null, "", "invalid thread", "../thread", "thread\n", "\u0447\u0430\u0442", new string('a', 129)];

        foreach (var id in invalidIds)
        {
            var error = await Assert.ThrowsAsync<ApiFault>(() => client.PublishArchiveStateAsync(id!, false, client.Generation, ct, () => admitted = true));
            Assert.Equal("invalid_request", error.Code);
        }

        Assert.False(admitted);
        Assert.Empty(factory.Connections);
    }

    [Fact]
    public async Task ArchiveStatePublicationRequiresTheCurrentReadyGenerationWithoutReconnecting()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new AccountClock();
        var factory = new FixtureDesktopFactory();
        await using var client = new DesktopIpcClient(factory, clock);
        var admitted = false;
        Assert.Equal("desktop_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => client.PublishArchiveStateAsync("fixture", false, client.Generation, ct, () => admitted = true))).Code);
        Assert.Empty(factory.Connections);
        await client.StartAsync(ct);
        var generation = client.Generation;
        var stream = Assert.Single(factory.Connections);
        Assert.Equal("desktop_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => client.PublishArchiveStateAsync("fixture", false, generation + 1, ct, () => admitted = true))).Code);
        Assert.Equal(1, stream.HeaderWrites);

        var reading = client.RequestAsync(DesktopOperation.DiscoverOwner, new { }, null, ct);
        await stream.Next("thread-owner-discovery", ct);
        stream.Disconnect();
        await Assert.ThrowsAsync<ApiFault>(() => reading);
        clock.Now += TimeSpan.FromSeconds(31);
        Assert.Equal("desktop_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => client.PublishArchiveStateAsync("fixture", false, generation, ct, () => admitted = true))).Code);
        Assert.Single(factory.Connections);
        await client.StartAsync(ct);
        Assert.True(client.Generation > generation);
        Assert.Equal("desktop_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => client.PublishArchiveStateAsync("fixture", false, generation, ct, () => admitted = true))).Code);
        Assert.Equal(new[] { "initialize" }, factory.Connections.Last().Methods.ToArray());
        Assert.False(admitted);
    }

    [Fact(Timeout = 10000)]
    public async Task ArchiveStatePublicationRechecksAdmissionAtTheWriterBeforeItsFirstByte()
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = new FixtureDesktopFactory();
        await using var client = new DesktopIpcClient(factory, new AccountClock());
        await client.StartAsync(ct);
        var stream = Assert.Single(factory.Connections);
        stream.BlockBodyWrites = true;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stream.BodyWriteRelease = release;
        var blocking = client.SetFollowingAsync("fixture", "owner", true, client.Generation, ct);
        await stream.BodyWriteStarted.Task.WaitAsync(ct);
        var failure = ApiFault.SourceChanged();
        var admissions = 0;
        var publishing = client.PublishArchiveStateAsync("fixture", false, client.Generation, ct, () =>
        {
            admissions++;
            Assert.Equal(2, stream.HeaderWrites);
            throw failure;
        });
        try
        {
            Assert.False(publishing.IsCompleted);
            Assert.Equal(0, admissions);
        }
        finally { release.TrySetResult(); }
        await blocking;

        Assert.Same(failure, await Assert.ThrowsAsync<ApiFault>(() => publishing));
        Assert.Equal(1, admissions);
        Assert.Equal(2, stream.HeaderWrites);
        Assert.DoesNotContain("thread-unarchived", stream.Methods);
        Assert.True(client.Available);
        Assert.False(stream.Closed);
    }

    [Fact(Timeout = 10000)]
    public async Task CanceledPartialArchiveStatePublicationFencesQueuedWritersAndNeverReplays()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new AccountClock();
        var factory = new FixtureDesktopFactory();
        await using var client = new DesktopIpcClient(factory, clock);
        await client.StartAsync(ct);
        var stream = Assert.Single(factory.Connections);
        stream.BlockBodyWrites = true;
        var generation = client.Generation;
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var admissions = 0;
        var publishing = client.PublishArchiveStateAsync("fixture", false, generation, canceled.Token, () => admissions++);
        await stream.BodyWriteStarted.Task.WaitAsync(ct);
        var queued = client.PublishArchiveStateAsync("fixture", true, generation, ct, () => admissions++);

        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publishing);
        Assert.Equal("desktop_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => queued)).Code);
        Assert.Equal(1, admissions);
        Assert.Equal(2, stream.HeaderWrites);
        Assert.True(stream.Closed);
        Assert.False(client.Available);
        clock.Now += TimeSpan.FromSeconds(31);
        await client.StartAsync(ct);
        Assert.Equal(2, factory.Connections.Count);
        Assert.Equal(new[] { "initialize" }, factory.Connections.Last().Methods.ToArray());
    }

    [Fact]
    public async Task DesktopOperationAdmissionRejectsUnconfirmedOwnersBeforeOpeningAConnection()
    {
        var ct = TestContext.Current.CancellationToken; var factory = new FixtureDesktopFactory(); await using var client = new DesktopIpcClient(factory, new AccountClock());
        Assert.Equal("ipc_forbidden", (await Assert.ThrowsAsync<ApiFault>(() => client.RequestAsync((DesktopOperation)999, new { }, null, ct))).Code);
        Assert.Equal("desktop_owner_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => client.RequestAsync(DesktopOperation.StartTurn, new { }, null, ct))).Code);
        Assert.Empty(factory.Connections);
    }

    [Fact]
    public async Task PortableDesktopTransportUsesAnOwnedSyntheticPipeOrUnixSocket()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory(); Directory.CreateDirectory(Path.Combine(directory.Root, "ipc"));
        var name = "codex-mobile-fixture-" + Guid.NewGuid().ToString("N");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(8));
        NamedPipeServerStream? pipe = null; Socket? listener = null;
        try
        {
            Task<Stream> accepted;
            if (OperatingSystem.IsWindows())
            {
                pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                async Task<Stream> Accept() { await pipe.WaitForConnectionAsync(timeout.Token); return pipe; }
                accepted = Accept();
            }
            else
            {
                listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified); listener.Bind(new UnixDomainSocketEndPoint(Path.Combine(directory.Root, "ipc", "ipc.sock"))); listener.Listen(1);
                async Task<Stream> Accept() => new NetworkStream(await listener.AcceptAsync(timeout.Token), true);
                accepted = Accept();
            }
            await using var client = await new DesktopIpcTransportFactory(directory.Root, name).ConnectAsync(timeout.Token);
            await using var server = await accepted;
            var bytes = DesktopFrameTests.Frame("{\"type\":\"response\",\"requestId\":\"fixture\",\"result\":{\"ok\":true}}");
            var received = new byte[bytes.Length];
            await Task.WhenAll(server.WriteAsync(bytes, timeout.Token).AsTask(), client.ReadExactlyAsync(received, timeout.Token).AsTask()); Assert.Equal(bytes, received);
            await Task.WhenAll(client.WriteAsync(bytes, timeout.Token).AsTask(), server.ReadExactlyAsync(received, timeout.Token).AsTask()); Assert.Equal(bytes, received);
        }
        finally { pipe?.Dispose(); listener?.Dispose(); }
    }
}
