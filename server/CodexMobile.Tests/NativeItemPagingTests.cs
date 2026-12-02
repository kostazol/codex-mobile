using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeItemPagingTests
{
    [Fact(Timeout = 60000)]
    public async Task MediaHeavyPagesRetryTheSameBoundaryWithoutDisconnectingOrLosingWholeItems()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer();
        var epoch = await peer.Context.IdentityAsync(ct);
        var scope = peer.Context.Capture(epoch);
        var image = new string('a', 2 * 1024 * 1024);
        var rows = Enumerable.Range(0, 9).Select(index => new { turnId = "turn", item = new { id = "image-" + index, type = "imageGeneration", result = image } }).ToArray();
        var calls = new List<(int Offset, int Limit)>();
        peer.ExtraSend = (stream, request) =>
        {
            var input = request.GetProperty("params");
            var offset = input.TryGetProperty("cursor", out var cursor) ? int.Parse(cursor.GetString()!) : 0;
            var limit = input.GetProperty("limit").GetInt32(); calls.Add((offset, limit));
            var selected = rows.Skip(offset).Take(limit).ToArray(); var end = offset + selected.Length;
            stream.Reply(request, new { data = selected, nextCursor = end < rows.Length ? end.ToString() : null });
        };
        var ids = new List<string>(); string? next = null;
        do
        {
            var input = new Dictionary<string, object?> { ["threadId"] = "chat", ["turnId"] = "turn", ["limit"] = 30, ["sortDirection"] = "desc" };
            if (next is not null) input["cursor"] = next;
            var page = await peer.Context.ReadAsync(scope, "thread/items/list", input, ct);
            Assert.Equal(30, input["limit"]);
            Assert.True(JsonSerializer.SerializeToUtf8Bytes(page).Length <= 4 * 1024 * 1024);
            foreach (var row in page.GetProperty("data").EnumerateArray())
            { ids.Add(row.GetProperty("item").GetProperty("id").GetString()!); Assert.Equal(image, row.GetProperty("item").GetProperty("result").GetString()); }
            next = page.GetProperty("nextCursor").GetString();
        } while (next is not null);
        Assert.Equal(rows.Select(row => row.item.id), ids);
        Assert.Contains(calls, call => call.Offset == 0 && call.Limit == 30);
        Assert.Contains(calls, call => call.Offset == 0 && call.Limit < 30);
        Assert.Equal("ready", peer.Rpc.Phase);
        Assert.Single(peer.Factory.Connections);
        Assert.All(peer.Requests, request => Assert.Contains(request.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/items/list" }));
    }

    [Fact(Timeout = 30000)]
    public async Task ReducedPageCannotCrossTheCapturedSourceGeneration()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer(); var epoch = await peer.Context.IdentityAsync(ct); var scope = peer.Context.Capture(epoch); var calls = 0;
        var held = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.ExtraSend = (stream, request) =>
        {
            calls++;
            if (calls == 1) stream.Reply(request, new { data = new[] { new { id = "one", text = new string('x', 3 * 1024 * 1024) }, new { id = "two", text = new string('y', 3 * 1024 * 1024) } } });
            else held.TrySetResult(request);
        };
        var read = peer.Context.ReadAsync(scope, "thread/items/list", new { threadId = "chat", turnId = "turn", limit = 30, sortDirection = "desc" }, ct);
        var retry = await held.Task.WaitAsync(ct); peer.AccountId = "another-workspace";
        Assert.NotEqual(epoch, await peer.Context.IdentityAsync(ct));
        peer.Stream.Reply(retry, new { data = Array.Empty<object>() });
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => read)).Code);
        Assert.Equal(2, calls);
    }

    [Fact(Timeout = 30000)]
    public async Task OneOversizedEventKeepsTheExistingAdmissionErrorWithoutRetryOrDisconnect()
    {
        var ct = TestContext.Current.CancellationToken; using var directory = new TestDirectory();
        await using var peer = new TimelinePeer(Path.Combine(directory.Root, "uploads"), directory.Root);
        var epoch = await peer.Start(ct);
        peer.Response = JsonSerializer.SerializeToElement(new { data = new[] { new { turnId = "turn", item = new { id = "large", type = "agentMessage", text = new string('x', 5 * 1024 * 1024) } } } });
        Assert.Equal("source_budget_exceeded", (await Assert.ThrowsAsync<ApiFault>(() => peer.Source.EventsAsync("chat", "turn", epoch, null, ct))).Code);
        Assert.Equal(1, peer.Calls); Assert.Equal("ready", peer.Native.Rpc.Phase);
    }

    [Theory(Timeout = 30000)]
    [InlineData("thread/list")]
    [InlineData("thread/queue/list")]
    public async Task OtherNativeResponsesKeepTheOriginalFrameLimit(string method)
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new NativeSourcePeer();
        await peer.Context.IdentityAsync(ct);
        peer.ExtraSend = (stream, request) => stream.Reply(request, new { data = new string('x', NativeRpc.MaximumFrameBytes + 1) });
        Assert.Equal("codex_disconnected", (await Assert.ThrowsAsync<ApiFault>(() => peer.Rpc.ReadAsync(method, new { limit = 1 }, ct))).Code);
        Assert.Equal("waiting", peer.Rpc.Phase); Assert.True(peer.Stream.Closed);
    }

    [Fact(Timeout = 30000)]
    public async Task CancellationDuringReductionStopsWithoutReplayingAnotherRead()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new NativeSourcePeer();
        var epoch = await peer.Context.IdentityAsync(ct); var scope = peer.Context.Capture(epoch);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0;
        peer.ExtraSend = (stream, request) =>
        {
            if (++calls == 1) stream.Reply(request, new { data = new[] { new { id = "one", text = new string('x', 3 * 1024 * 1024) }, new { id = "two", text = new string('y', 3 * 1024 * 1024) } } });
            else held.TrySetResult();
        };
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var read = peer.Context.ReadAsync(scope, "thread/items/list", new { threadId = "chat", turnId = "turn", limit = 30, sortDirection = "desc" }, canceled.Token);
        await held.Task.WaitAsync(ct); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read); Assert.Equal(2, calls); peer.Context.Check(scope);
    }
}
