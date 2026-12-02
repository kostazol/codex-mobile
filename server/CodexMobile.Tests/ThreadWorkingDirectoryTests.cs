using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodexMobile.Contracts;
using Xunit;

namespace CodexMobile.Tests;

public sealed class ThreadWorkingDirectoryTests
{
    private static string Route(string id) => $"/v1/threads/{id}/working-directory";

    [Fact(Timeout = 30000)]
    public async Task CopyReadsOnlyTheExactAuthenticatedSessionMetadata()
    {
        const string parentPath = @"C:\Fixture Worktrees\Root\";
        const string childPath = "/tmp/fixture/Ревью  ";
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer
        {
            ThreadForId = id => id switch
            {
                "parent" => JsonSerializer.SerializeToElement(new { id, cwd = parentPath, privateNative = "do-not-project" }),
                "child" => JsonSerializer.SerializeToElement(new { id, cwd = childPath, parentThreadId = "parent" }),
                "invalid-path" => JsonSerializer.SerializeToElement(new { id, cwd = "/tmp/fixture\ninvalid" }),
                "oversized" => JsonSerializer.SerializeToElement(new { id, cwd = "/" + new string('a', 32767) }),
                "mismatched" => JsonSerializer.SerializeToElement(new { id = "parent", cwd = parentPath }),
                _ => JsonSerializer.SerializeToElement(new { id, parentThreadId = "parent", projectPath = parentPath })
            }
        };
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        using var anonymous = fixture.CreateClient();
        using var rejected = await anonymous.GetAsync(Route("parent"), ct);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
        Assert.Empty(peer.Factory.Connections);

        var (phone, _) = await fixture.Phone();
        using var client = phone;
        var before = peer.Requests.Count;
        using var invalidQuery = await client.GetAsync(Route("parent") + "?extra=1", ct);
        using var invalidId = await client.GetAsync(Route("invalid.id"), ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalidQuery.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, invalidId.StatusCode);
        Assert.Equal(before, peer.Requests.Count);

        foreach (var (id, expected) in new (string, string?)[]
            { ("parent", parentPath), ("child", childPath), ("missing", null), ("invalid-path", null), ("oversized", null) })
        {
            using var response = await client.GetAsync(Route(id), ct);
            response.EnsureSuccessStatusCode();
            using var payload = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            Assert.Equal(3, payload.RootElement.EnumerateObject().Count());
            Assert.Equal(1, payload.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(id, payload.RootElement.GetProperty("threadId").GetString());
            Assert.Equal(expected, payload.RootElement.GetProperty("workingDirectory").GetString());
        }
        using var mismatch = await client.GetAsync(Route("mismatched"), ct);
        Assert.Equal(HttpStatusCode.BadGateway, mismatch.StatusCode);
        var reads = peer.Requests.Where(request => request.GetProperty("method").GetString() == "thread/read")
            .Select(request => request.GetProperty("params")).ToArray();
        Assert.Equal(new[] { "parent", "child", "missing", "invalid-path", "oversized", "mismatched" },
            reads.Select(read => read.GetProperty("threadId").GetString()));
        Assert.All(reads, read => Assert.False(read.GetProperty("includeTurns").GetBoolean()));
        Assert.All(peer.Factory.Connections.SelectMany(stream => stream.Methods), method =>
            Assert.Contains(method, new[] { "initialize", "initialized", "account/read", "thread/read" }));
    }

    [Fact(Timeout = 30000)]
    public async Task CopyRejectsMetadataFromThePreviousNativeAccount()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new NativeSourcePeer();
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone();
        using var client = phone;
        peer.HoldThreads = true;
        var pending = client.GetAsync(Route("child"), ct);
        var held = await peer.HeldThreads.Reader.ReadAsync(ct);
        try
        {
            peer.AccountId = "workspace-two";
            await peer.Source.IdentityAsync(ct);
        }
        finally { peer.Stream.Reply(held, new { thread = new { id = "child", cwd = "/tmp/old-account" } }); }
        using var response = await pending;
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ApiError>(cancellationToken: ct);
        Assert.Equal("source_changed", error?.Error);
    }

    [Fact]
    public async Task AdapterWithoutWorkingDirectoryReadsReturnsAnUnsupportedResponse()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = new ServerFixture { OverrideSource = new ChatFixtureSource() };
        var (phone, _) = await fixture.Phone();
        using var client = phone;
        using var response = await client.GetAsync(Route("parent"), ct);
        Assert.Equal(HttpStatusCode.NotImplemented, response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ApiError>(cancellationToken: ct);
        Assert.Equal("not_supported", error?.Error);
    }
}
