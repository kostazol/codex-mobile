using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.Catalog;
using Xunit;

namespace CodexMobile.Tests;

public sealed class ThreadCatalogTests
{
    private static JsonElement Thread(string id, string? project = "p1", int time = 100, string? name = null) =>
        JsonSerializer.SerializeToElement(new { id, source = "appServer", name = name ?? id, projectId = project, updatedAt = time, createdAt = 1 });

    private static CatalogPeer Create(string root, Action? changed = null) =>
        new(new CatalogState(root), cache: new(new(root), () => new(1, "server", "epoch"), "shared",
            changed ?? (() => { }), () => { }) { EnableCatalog = true })
        { Threads = [Thread("target", time: 200), Thread("second", null)] };

    [Fact(Timeout = 15000)]
    public async Task FolderReadsOnlyActiveAccountMetadata()
    {
        using var root = new TestDirectory();
        await using var peer = Create(root.Root);
        var ct = TestContext.Current.CancellationToken;
        var epoch = await peer.Source.IdentityAsync(ct);
        var folder = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        Assert.Equal("target", Assert.Single(folder.Recent).Id);
        Assert.All(peer.Native.Requests.Where(r => r.GetProperty("method").GetString() == "thread/list"), r =>
        {
            var input = r.GetProperty("params");
            Assert.True(input.TryGetProperty("currentAccountOnly", out var account) && account.GetBoolean());
            Assert.False(input.GetProperty("archived").GetBoolean());
        });
    }

    [Fact(Timeout = 15000)]
    public async Task FullGenerationPinsOlderRowsAndDoesNotReadTheCatalogPerFolder()
    {
        using var root = new TestDirectory();
        await using var peer = Create(root.Root);
        peer.Threads = Enumerable.Range(0, 1101).Select(i => Thread($"chat-{i}", time: 2000 - i)).ToArray();
        var ct = TestContext.Current.CancellationToken;
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        var count = peer.Calls("thread/list");
        Assert.Equal(12, count);
        var page = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        Assert.Equal("current", page.CatalogState);
        Assert.Equal(10, page.Recent.Length);
        Assert.NotNull(page.NextCursor);
        var general = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        peer.Native.Clock.Now += TimeSpan.FromSeconds(75);
        var again = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        Assert.Equal(page.Revision, again.Revision);
        var older = await peer.Source.ThreadsAsync(epoch, page.NextCursor, new("p1"), ct);
        Assert.Equal("chat-10", older.Recent[0].Id);
        Assert.Equal(count, peer.Calls("thread/list"));
        peer.Threads[^1] = Thread("chat-1100", time: 900, name: "Changed behind the first page");
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        Assert.NotEqual(general.Revision, (await peer.Source.ThreadsAsync(epoch, null, new(), ct)).Revision);
        var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Source.ThreadsAsync(epoch, page.NextCursor, new("p1"), ct));
        Assert.Equal("project_snapshot_expired", error.Code);
        Assert.Equal(409, error.Status);
    }

    [Fact(Timeout = 20000)]
    public async Task TargetedEventsHandleCreationRenameMoveArchiveRestoreAndDeletion()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var signals = Channel.CreateUnbounded<bool>();
        await using var peer = Create(root.Root, () => signals.Writer.TryWrite(true));
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        async Task Changed(string method, object args, string? title, string? membership)
        {
            while (signals.Reader.TryRead(out _)) { }
            peer.Native.Stream.Feed(JsonSerializer.Serialize(new { method, @params = args }));
            while (await signals.Reader.ReadAsync(ct))
            {
                try
                {
                    var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
                    if (page.CatalogState != "current") continue;
                    var item = page.Recent.SingleOrDefault(r => r.Id == "created");
                    if (item?.Title == title && item?.ProjectId == membership) return;
                }
                catch (ApiFault e) when (e.Status == 409) { }
            }
        }
        var id = new { threadId = "created" };
        peer.Threads = [Thread("created"), .. peer.Threads];
        await Changed("thread/started", new { thread = new { id = "created" } }, "created", "p1");
        peer.Threads[0] = Thread("created", name: "Renamed");
        await Changed("thread/name/updated", id, "Renamed", "p1");
        Assert.Equal(1, peer.Native.Requests.Count(r => r.GetProperty("method").GetString() == "thread/list" &&
            !r.GetProperty("params").TryGetProperty("includedThreadIds", out _)));
        peer.Threads[0] = Thread("created", null);
        await Changed("thread/project/updated", id, "created", null);
        Assert.Contains((await peer.Source.ThreadsAsync(epoch, null, new(null, true), ct)).Recent, t => t.Id == "created");
        peer.Threads = peer.Threads[1..];
        await Changed("thread/archived", id, null, null);
        peer.Threads = [Thread("created"), .. peer.Threads];
        await Changed("thread/unarchived", id, "created", "p1");
        peer.Threads = peer.Threads[1..];
        await Changed("thread/deleted", id, null, null);
    }

    [Fact(Timeout = 15000)]
    public async Task FailedScanKeepsTheLastCompleteGenerationAndDoesNotDeleteRows()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        await using var peer = Create(root.Root);
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        var current = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        peer.MetadataLoop = true;
        await Assert.ThrowsAsync<ApiFault>(() => peer.Catalog.SynchronizeCatalogAsync(epoch, ct));
        var prior = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        Assert.Equal("refreshing", prior.CatalogState);
        Assert.NotEqual(prior.Revision, current.Revision);
        Assert.Equal("target", Assert.Single(prior.Recent).Id);
        peer.MetadataLoop = false;
        peer.Threads = [Thread("second", null)];
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        var corrected = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        Assert.Equal("current", corrected.CatalogState);
        Assert.Empty(corrected.Recent);
    }

    [Fact(Timeout = 15000)]
    public async Task RestartChecksTheSavedHeadAgainstTheCurrentAccountBeforeServingIt()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        await using (var first = Create(root.Root))
        {
            var initial = await first.Source.IdentityAsync(ct);
            await first.Catalog.SynchronizeCatalogAsync(initial, ct);
        }
        await using var peer = Create(root.Root);
        peer.Threads = [Thread("second", null, name: "Renamed offline"), Thread("new")];
        var epoch = await peer.Source.IdentityAsync(ct);
        var send = peer.Native.ExtraSend!;
        peer.Native.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() == "thread/list" &&
                !request.GetProperty("params").TryGetProperty("includedThreadIds", out _))
                peer.Held.Writer.TryWrite(request);
            else send(stream, request);
        };
        var loading = peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        var pending = await peer.Held.Reader.ReadAsync(ct);
        try
        {
            var page = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
            Assert.Equal("refreshing", page.CatalogState);
            Assert.Equal("Renamed offline", Assert.Single(page.Recent).Title);
        }
        finally { peer.Native.Stream.Reply(pending, new { data = peer.Threads, nextCursor = (string?)null }); }
        await loading;
        var complete = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
        Assert.Equal("current", complete.CatalogState);
        Assert.Equal(new[] { "new", "second" }, complete.Recent.Select(row => row.Id));
    }

    [Fact(Timeout = 15000)]
    public async Task ExactLookupCorrectsASilentMoveWithoutWaitingForTheNextScan()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var signals = Channel.CreateUnbounded<bool>();
        await using var peer = Create(root.Root, () => signals.Writer.TryWrite(true));
        peer.Projects = [.. peer.Projects, JsonSerializer.SerializeToElement(new { id = "p2", name = "Two" })];
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        await signals.Reader.ReadAsync(ct);
        peer.Threads[0] = Thread("target", "p2", time: 200);
        Assert.Equal("p2", Assert.Single((await peer.Source.LookupAsync(epoch, ["target"], ct)).Recent).ProjectId);
        await signals.Reader.ReadAsync(ct);
        Assert.Empty((await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct)).Recent);
        Assert.Equal("target", Assert.Single((await peer.Source.ThreadsAsync(epoch, null, new("p2"), ct)).Recent).Id);
    }

    [Fact(Timeout = 15000)]
    public async Task BadCursorsCannotSwitchFoldersOrLoopPastExhaustion()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        await using var peer = Create(root.Root);
        peer.Threads = Enumerable.Range(0, 30).Select(i => Thread($"chat-{i}", i < 12 ? "p1" : null)).ToArray();
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        var invalid = await Assert.ThrowsAsync<ApiFault>(() => peer.Source.ThreadsAsync(epoch, "!", new("p1"), ct));
        Assert.Equal("invalid_cursor", invalid.Code);
        var first = await peer.Source.ThreadsAsync(epoch, null, new("p1"), ct);
        var wrong = await Assert.ThrowsAsync<ApiFault>(() => peer.Source.ThreadsAsync(epoch, first.NextCursor, new(null, true), ct));
        Assert.Equal("project_snapshot_expired", wrong.Code);
        peer.Native.Clock.Now += TimeSpan.FromMinutes(6);
        var old = await Assert.ThrowsAsync<ApiFault>(() => peer.Source.ThreadsAsync(epoch, first.NextCursor, new("p1"), ct));
        Assert.Equal("project_snapshot_expired", old.Code);
    }

    [Fact(Timeout = 15000)]
    public async Task OverlappingArchivesCannotRepublishAnInvalidatedChat()
    {
        using var root = new TestDirectory();
        var ct = TestContext.Current.CancellationToken;
        var signals = Channel.CreateUnbounded<bool>();
        await using var peer = Create(root.Root, () => signals.Writer.TryWrite(true));
        var epoch = await peer.Source.IdentityAsync(ct);
        await peer.Catalog.SynchronizeCatalogAsync(epoch, ct);
        peer.HoldMetadata = true;
        peer.Threads = [Thread("second", null)];
        peer.Native.Stream.Feed("""{"method":"thread/archived","params":{"threadId":"target"}}""");
        var pending = await peer.Held.Reader.ReadAsync(ct);
        peer.Threads = [];
        peer.HoldMetadata = false;
        peer.Native.Stream.Feed("""{"method":"thread/deleted","params":{"threadId":"second"}}""");
        peer.Native.Stream.Reply(pending, new { data = Array.Empty<object>(), nextCursor = (string?)null });
        while (await signals.Reader.ReadAsync(ct))
        {
            try
            {
                var response = await peer.Source.ThreadsAsync(epoch, null, new(), ct);
                if (response.CatalogState != "current") continue;
                Assert.Empty(response.Recent);
                return;
            }
            catch (ApiFault e) when (e.Status == 409) { }
        }
    }
}
