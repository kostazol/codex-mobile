using System.Text.Json;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeUsageLimitDiscoveryTests
{
    [Fact(Timeout = 30000)]
    public async Task DiscoveryReadsBoundedAccountPagesAndFindsLatestQuotaFailuresInUnopenedChats()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer();
        await using var source = new NativeCodexSource(peer.Context, peer.Observations, peer.Clock,
            retry: new NativeTurnRetry(peer.Context, null));
        peer.ThreadForId = id => Thread(id, id == "became-active" ? "active" : "notLoaded");
        peer.ExtraSend = (stream, request) =>
        {
            var parameters = request.GetProperty("params");
            switch (request.GetProperty("method").GetString())
            {
                case "thread/list":
                    Assert.False(parameters.GetProperty("archived").GetBoolean());
                    Assert.True(parameters.GetProperty("currentAccountOnly").GetBoolean());
                    Assert.True(parameters.GetProperty("useStateDbOnly").GetBoolean());
                    Assert.Equal("openai", Assert.Single(parameters.GetProperty("modelProviders").EnumerateArray()).GetString());
                    Assert.Equal("updated_at", parameters.GetProperty("sortKey").GetString());
                    Assert.Equal("desc", parameters.GetProperty("sortDirection").GetString());
                    var cursor = parameters.GetProperty("cursor").GetString();
                    if (cursor is null)
                        stream.Reply(request, new { data = new[]
                        {
                            Thread("unopened", "notLoaded"), Thread("became-active", "systemError"), Thread("active", "active"),
                            Thread("archived", "idle", archived: true), Thread("child", "idle", parentId: "unopened"),
                            Thread("wrong-provider", "idle", provider: "codex-lb"), Thread("capacity", "idle")
                        }, nextCursor = "older" });
                    else
                    {
                        Assert.Equal("older", cursor);
                        stream.Reply(request, new { data = new[] { Thread("earlier", "notLoaded") }, nextCursor = (string?)null });
                    }
                    break;
                case "thread/turns/list":
                    Assert.Equal(1, parameters.GetProperty("limit").GetInt32());
                    Assert.Equal("summary", parameters.GetProperty("itemsView").GetString());
                    Assert.Equal("desc", parameters.GetProperty("sortDirection").GetString());
                    var id = parameters.GetProperty("threadId").GetString();
                    var failure = id == "capacity" ? "serverOverloaded" : "usageLimitExceeded";
                    stream.Reply(request, new { data = new[] { new { id = id + "-turn", status = "failed", error = new { codexErrorInfo = failure } } } });
                    break;
                default:
                    throw new InvalidOperationException("Quota-failure discovery attempted an unexpected native operation.");
            }
        };

        var epoch = await source.IdentityAsync(ct);
        var head = await source.DiscoverUsageLimitFailuresAsync(epoch, null, ct);
        Assert.Equal(new UsageLimitCandidate("unopened", "unopened-turn"), Assert.Single(head.Candidates));
        Assert.Equal("older", head.NextCursor);
        var older = await source.DiscoverUsageLimitFailuresAsync(epoch, head.NextCursor, ct);
        Assert.Equal(new UsageLimitCandidate("earlier", "earlier-turn"), Assert.Single(older.Candidates));
        Assert.Null(older.NextCursor);

        var methods = Assert.Single(peer.Factory.Connections).Methods;
        Assert.All(methods, method => Assert.Contains(method, new[] { "initialize", "initialized", "account/read", "thread/list", "thread/read", "thread/turns/list" }));
        var polled = peer.Requests.Where(request => request.GetProperty("method").GetString() == "thread/turns/list")
            .Select(request => request.GetProperty("params").GetProperty("threadId").GetString());
        Assert.Equal(new[] { "unopened", "became-active", "capacity", "earlier" }, polled);
    }

    private static JsonElement Thread(string id, string phase, bool archived = false, string? parentId = null, string provider = "openai") =>
        JsonSerializer.SerializeToElement(new
        {
            id, modelProvider = provider, source = "appServer", ephemeral = false, archived, parentThreadId = parentId,
            status = new { type = phase }
        });
}
