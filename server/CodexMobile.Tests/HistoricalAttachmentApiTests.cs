using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Codex;
using CodexMobile.Core.History;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

internal sealed class MediaPeer : IAsyncDisposable
{
    public NativeSourcePeer Native { get; } = new();
    public NativeCodexSource? Source { get; private set; }
    public NativeHistoricalMedia? Feature { get; private set; }
    public JsonElement Item { get; set; } = JsonSerializer.SerializeToElement(new { id = "native:item", type = "userMessage", content = new[] { new { type = "image", url = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=" } } });
    public bool Hold { get; set; }
    public Func<object>? ResponseFactory { get; set; }
    public Channel<JsonElement> Held { get; } = Channel.CreateUnbounded<JsonElement>();
    public NativeCodexSource Compose(IServiceProvider provider)
    {
        var settings = provider.GetRequiredService<ServerSettings>(); var roots = new MediaRoots(Path.Combine(settings.StateDirectory, "uploads"), Path.Combine(settings.StateDirectory, "synthetic-home"));
        Feature = new(Native.Context, roots, provider.GetRequiredService<AttachmentStore>(), provider.GetRequiredService<DeviceAuthorization>());
        Source = new(Native.Context, Native.Observations, Native.Clock, media: Feature, uploads: true);
        Native.Thread = JsonSerializer.SerializeToElement(new { id = "chat", cwd = settings.StateDirectory });
        Native.ExtraSend = (stream, request) =>
        {
            if (request.GetProperty("method").GetString() != "thread/items/read") throw new InvalidOperationException("Unexpected native media method.");
            if (Hold) Held.Writer.TryWrite(request); else stream.Reply(request, Response());
        };
        return Source;
    }
    public object Response() => ResponseFactory?.Invoke() ?? new { data = new[] { new { turnId = "turn", item = Item } } };
    public string AttachmentId => MessageMedia.SourceAttachments(Item)[0].Descriptor.Id;
    public string Url => "/v1/threads/chat/turns/turn/items/" + Uri.EscapeDataString(Item.GetProperty("id").GetString()!) + "/attachments/" + AttachmentId;
    public async ValueTask DisposeAsync() { if (Source is not null) await Source.DisposeAsync(); await Native.DisposeAsync(); }
}

public sealed class HistoricalAttachmentApiTests
{
    private sealed class FirstDownloadWrite(int expected = 1) : IStartupFilter
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly int expectedStreams = expected;
        private int streams;

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (http, continuation) =>
            {
                var path = http.Request.Path.Value;
                if (path?.EndsWith("/download", StringComparison.Ordinal) != true && path?.EndsWith("/system-download", StringComparison.Ordinal) != true)
                { await continuation(http); return; }
                var original = http.Response.Body;
                http.Response.Body = new HeldResponse(original, this);
                try { await continuation(http); } finally { http.Response.Body = original; }
            });
            next(app);
        };

        private sealed class HeldResponse(Stream inner, FirstDownloadWrite gate) : Stream
        {
            private bool entered;
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override void Flush() => throw new NotSupportedException();
            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
            {
                await inner.WriteAsync(buffer, ct);
                if (!entered)
                {
                    entered = true;
                    var count = Interlocked.Increment(ref gate.streams);
                    if (count == gate.expectedStreams) gate.Entered.TrySetResult();
                    if (count <= gate.expectedStreams) await gate.Release.Task.WaitAsync(ct);
                }
            }
        }
    }

    [Theory(Timeout = 30000)]
    [InlineData("empty", 404)] [InlineData("wrong-turn", 404)] [InlineData("wrong-item", 404)] [InlineData("many", 502)] [InlineData("wrong-thread", 502)] [InlineData("unknown-attachment", 404)]
    public async Task NativeHistoricalMediaRejectsMissingCrossScopeAndOverBudgetSourcesWithoutBytes(string scenario, int status)
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new MediaPeer(); await using var server = new ServerFixture { SourceFactory = peer.Compose }; var (phone, _) = await server.Phone(); using var client = phone;
        var entry = new { turnId = "turn", item = peer.Item };
        if (scenario == "empty") peer.ResponseFactory = () => new { data = Array.Empty<object>() };
        if (scenario == "wrong-turn") peer.ResponseFactory = () => new { data = new[] { new { turnId = "other", item = peer.Item } } };
        if (scenario == "wrong-item") peer.ResponseFactory = () => new { data = new[] { new { turnId = "turn", item = new { id = "other" } } } };
        if (scenario == "many") peer.ResponseFactory = () => new { data = new[] { entry, entry } };
        if (scenario == "wrong-thread") peer.Native.Thread = JsonSerializer.SerializeToElement(new { id = "other", cwd = "untrusted" });
        var url = scenario == "unknown-attachment" ? peer.Url[..^64] + new string('0', 64) : peer.Url;
        using var response = await client.GetAsync(url, ct); Assert.Equal(status, (int)response.StatusCode); Assert.DoesNotContain("image/png", response.Content.Headers.ContentType?.ToString() ?? ""); Assert.DoesNotContain("iVBOR", await response.Content.ReadAsStringAsync(ct));
    }
    [Fact(Timeout = 30000)]
    public async Task UploadedFileIsReadThroughRealNativeIdentityAndRetainedBeforeExpiry()
    {
        var ct = TestContext.Current.CancellationToken; var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(1000) }; await using var peer = new MediaPeer(); await using var server = new ServerFixture { SourceFactory = peer.Compose, ConfigureServices = services => services.AddSingleton<TimeProvider>(clock) };
        server.UseRealHttp(); using var anonymous = server.CreateClient(); Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(peer.Url, ct)).StatusCode); Assert.Empty(peer.Native.Factory.Connections);
        var (phone, session) = await server.Phone(); using var client = phone; Assert.True(session.Capabilities.Attachments); Assert.True(session.Capabilities.HistoricalAttachments);
        var bytes = Encoding.UTF8.GetBytes("Native HTTP retained attachment Ω");
        var file = await AttachmentHttpFixture.UploadAsync(client, "отчёт ' Ω.txt", "text/plain", bytes, ct);
        var uploads = server.Services.GetRequiredService<AttachmentStore>(); var scope = session.AccountEpoch + ":" + session.DeviceId; var resolved = Assert.Single(await uploads.ResolveAsync(scope, [file.Id]));
        peer.Item = JsonSerializer.SerializeToElement(new { id = "native:/%source", type = "userMessage", content = new object[] { new { type = "mention", path = resolved.Path, name = file.Name }, new { type = "text", text = "Attached file: " + file.Name + "\n" + resolved.Path } } });
        using var response = await client.GetAsync(peer.Url, ct); response.EnsureSuccessStatusCode(); Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync(ct)); Assert.Equal("text/plain; charset=utf-8", response.Content.Headers.ContentType!.ToString());
        Assert.Equal("attachment; filename*=UTF-8''%D0%BE%D1%82%D1%87%D1%91%D1%82%20%27%20%CE%A9.txt", response.Content.Headers.GetValues("Content-Disposition").Single()); Assert.DoesNotContain(resolved.Path, response.Headers.ToString()); Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
        var requests = peer.Native.Requests.Where(row => row.GetProperty("method").GetString() == "thread/items/read").ToArray(); var request = Assert.Single(requests); Assert.Equal("native:/%source", request.GetProperty("params").GetProperty("itemIds")[0].GetString());
        Assert.Equal("chat", request.GetProperty("params").GetProperty("threadId").GetString()); Assert.Equal("turn", request.GetProperty("params").GetProperty("turnId").GetString());
        Assert.All(peer.Native.Requests, row => Assert.Contains(row.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/items/read", "thread/read" }));
        clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(86402000); await uploads.ExpireAsync(); Assert.Equal(bytes, await File.ReadAllBytesAsync(Assert.Single(await uploads.ResolveAsync(scope, [file.Id])).Path, ct));
    }
    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WorkspaceMarkdownApkLinkReturnsEveryByteOverAuthenticatedHttp(bool slashPrefixedDrive)
    {
        if (slashPrefixedDrive && !OperatingSystem.IsWindows()) return;
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new MediaPeer();
        await using var server = new ServerFixture { SourceFactory = peer.Compose };
        server.UseRealHttp();
        var (phone, _) = await server.Phone();
        using var client = phone;

        var cwd = server.Services.GetRequiredService<ServerSettings>().StateDirectory;
        var file = Path.Combine(cwd, "artifacts", "update.apk");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var bytes = new byte[6 * 1024 * 1024];
        new Random(42).NextBytes(bytes);
        await File.WriteAllBytesAsync(file, bytes, ct);

        const string itemId = "native:/%update";
        var link = file.Replace('\\', '/');
        if (slashPrefixedDrive) link = "/" + link;
        peer.Item = JsonSerializer.SerializeToElement(new { id = itemId, type = "agentMessage", text = $"[Android update](<{link}>)" });
        var message = MessageProjection.Project(peer.Item, itemId, new AttachmentContext(Cwd: cwd));
        var attachment = Assert.Single(message.Attachments!);
        Assert.True(attachment.CanOpen);
        Assert.Equal("update.apk", attachment.Name);
        Assert.Equal("file", attachment.Kind);
        Assert.Equal(link, attachment.LinkTarget);

        var url = $"/v1/threads/chat/turns/turn/items/{Uri.EscapeDataString(attachment.ItemId)}/attachments/{attachment.Id}";
        using var response = await client.GetAsync(url, ct);
        response.EnsureSuccessStatusCode();
        Assert.Equal("application/octet-stream", response.Content.Headers.ContentType!.ToString());
        Assert.Equal("attachment; filename*=UTF-8''update.apk", response.Content.Headers.GetValues("Content-Disposition").Single());
        var downloaded = await response.Content.ReadAsByteArrayAsync(ct);
        Assert.Equal(bytes.Length, downloaded.Length);
        Assert.Equal(SHA256.HashData(bytes), SHA256.HashData(downloaded));

        using var metadata = await client.GetAsync(url + "/metadata", ct);
        metadata.EnsureSuccessStatusCode();
        Assert.Equal(new AttachmentDownloadMetadata("update.apk", bytes.LongLength), await metadata.Content.ReadFromJsonAsync<AttachmentDownloadMetadata>(ApiJson.Wire, ct));
        using var download = await client.GetAsync(url + "/download", HttpCompletionOption.ResponseHeadersRead, ct);
        download.EnsureSuccessStatusCode();
        await using var body = await download.Content.ReadAsStreamAsync(ct);
        Assert.Equal(SHA256.HashData(bytes), await SHA256.HashDataAsync(body, ct));
    }

    [Fact(Timeout = 30000)]
    public async Task ExtraAssistantWorkspaceLinksUseTheSameAuthenticatedItemAndDownloadBoundary()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new MediaPeer();
        await using var server = new ServerFixture { SourceFactory = peer.Compose };
        server.UseRealHttp();
        var (phone, _) = await server.Phone();
        using var client = phone;
        using var anonymous = server.CreateClient();
        using var outside = new TestDirectory();

        var cwd = server.Services.GetRequiredService<ServerSettings>().StateDirectory;
        var folder = Path.Combine(cwd, ".generated", "design-review");
        Directory.CreateDirectory(folder);
        var screenshots = Enumerable.Range(1, 8).Select(index => Path.Combine(folder, $"{index:D2}-preview.png"));
        var review = Path.Combine(folder, "review.md");
        var prototype = Path.Combine(folder, "prototype.html");
        var outsidePlan = Path.Combine(outside.Root, "plan.md");
        Directory.CreateDirectory(outside.Root);
        await File.WriteAllTextAsync(review, "# Full design review", ct);
        await File.WriteAllTextAsync(prototype, "<main>Design prototype</main>", ct);
        await File.WriteAllTextAsync(outsidePlan, "Outside content", ct);
        var files = screenshots.Prepend(outsidePlan).Append(review).Append(prototype);
        var source = string.Join("\n", files.Select(file => $"[{Path.GetFileName(file)}](<{file.Replace('\\', '/')}>)"));

        const string itemId = "native:/%many-links";
        peer.Item = JsonSerializer.SerializeToElement(new { id = itemId, type = "agentMessage", text = source });
        var message = MessageProjection.Project(peer.Item, itemId, new AttachmentContext(Cwd: cwd));
        Assert.Equal(8, message.Attachments!.Length);
        Assert.True(message.AttachmentsTruncated);
        Assert.False(message.AdditionalWorkspaceLinksTruncated);
        var extra = message.AdditionalWorkspaceLinks!;
        Assert.Equal(new[] { "08-preview.png", "review.md", "prototype.html" }, extra.Select(link => link.Name));
        Assert.All(extra, link => Assert.True(link.CanOpen));

        string Url(HistoryAttachment link, string turnId = "turn") =>
            $"/v1/threads/chat/turns/{turnId}/items/{Uri.EscapeDataString(itemId)}/attachments/{link.Id}";

        var reviewUrl = Url(extra[1]);
        using var anonymousMetadata = await anonymous.GetAsync(reviewUrl + "/metadata", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousMetadata.StatusCode);
        using var metadata = await client.GetAsync(reviewUrl + "/metadata", ct);
        metadata.EnsureSuccessStatusCode();
        Assert.Equal(new AttachmentDownloadMetadata("review.md", new FileInfo(review).Length),
            await metadata.Content.ReadFromJsonAsync<AttachmentDownloadMetadata>(ApiJson.Wire, ct));
        using var reviewDownload = await client.GetAsync(reviewUrl + "/download", ct);
        reviewDownload.EnsureSuccessStatusCode();
        Assert.Equal(await File.ReadAllBytesAsync(review, ct), await reviewDownload.Content.ReadAsByteArrayAsync(ct));
        using var prototypeDownload = await client.GetAsync(Url(extra[2]) + "/download", ct);
        prototypeDownload.EnsureSuccessStatusCode();
        Assert.Equal(await File.ReadAllBytesAsync(prototype, ct), await prototypeDownload.Content.ReadAsByteArrayAsync(ct));

        Assert.False(message.Attachments[0].CanOpen);
        using var outsideDownload = await client.GetAsync(Url(message.Attachments[0]) + "/download", ct);
        Assert.Equal(HttpStatusCode.NotFound, outsideDownload.StatusCode);
        using var wrongTurn = await client.GetAsync(Url(extra[1], "different-turn") + "/download", ct);
        Assert.Equal(HttpStatusCode.NotFound, wrongTurn.StatusCode);
    }

    [Fact]
    public void WindowsSlashPrefixedDriveLinkCannotOpenProtectedOrOutsideFiles()
    {
        if (!OperatingSystem.IsWindows()) return;
        var cwd = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "workspace"));
        var workspace = "/" + cwd.Replace('\\', '/');
        const string itemId = "native:blocked-links";
        var item = JsonSerializer.SerializeToElement(new
        {
            id = itemId,
            type = "agentMessage",
            text = $"[Protected](<{workspace}/.local/private.txt>)\n" +
                $"[Outside](<{workspace}/%2e%2e/outside.txt>)\n" +
                $"[Alternate stream](<{workspace}/artifact.apk:private>)\n" +
                $"[Network](</{workspace}/artifact.apk>)"
        });
        var links = MessageMedia.SourceAttachments(item, new AttachmentContext(Cwd: cwd));
        Assert.Equal(4, links.Length);
        Assert.All(links, link => Assert.False(link.Descriptor.CanOpen));
    }

    [Fact(Timeout = 30000)]
    public async Task LargeWorkspaceFileMetadataAndDownloadPreserveBytesWhilePreviewRemainsBounded()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new MediaPeer();
        await using var server = new ServerFixture { SourceFactory = peer.Compose };
        server.UseRealHttp();
        using var anonymous = server.CreateClient();
        var (phone, _) = await server.Phone();
        using var client = phone;

        var cwd = server.Services.GetRequiredService<ServerSettings>().StateDirectory;
        var file = Path.Combine(cwd, "artifacts", "update Ω.apk");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var bytes = new byte[11 * 1024 * 1024 + 19];
        new Random(42).NextBytes(bytes);
        await File.WriteAllBytesAsync(file, bytes, ct);
        const string itemId = "native:/%large-update";
        var link = file.Replace('\\', '/');
        peer.Item = JsonSerializer.SerializeToElement(new { id = itemId, type = "agentMessage", text = $"[Android update](<{link}>)" });
        var message = MessageProjection.Project(peer.Item, itemId, new AttachmentContext(Cwd: cwd));
        var attachment = Assert.Single(message.Attachments!);
        Assert.True(attachment.CanOpen);
        var url = $"/v1/threads/chat/turns/turn/items/{Uri.EscapeDataString(attachment.ItemId)}/attachments/{attachment.Id}";

        using var anonymousMetadata = await anonymous.GetAsync(url + "/metadata", ct);
        using var anonymousDownload = await anonymous.GetAsync(url + "/download", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousMetadata.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousDownload.StatusCode);
        using var preview = await client.GetAsync(url, ct);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, preview.StatusCode);

        using var metadata = await client.GetAsync(url + "/metadata", ct);
        metadata.EnsureSuccessStatusCode();
        Assert.Equal(new AttachmentDownloadMetadata("update Ω.apk", bytes.LongLength), await metadata.Content.ReadFromJsonAsync<AttachmentDownloadMetadata>(ApiJson.Wire, ct));
        Assert.DoesNotContain(cwd, await metadata.Content.ReadAsStringAsync(ct));

        using var download = await client.GetAsync(url + "/download", HttpCompletionOption.ResponseHeadersRead, ct);
        download.EnsureSuccessStatusCode();
        Assert.Equal("application/octet-stream", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal(bytes.LongLength, download.Content.Headers.ContentLength);
        Assert.Equal("attachment; filename*=UTF-8''update%20%CE%A9.apk", download.Content.Headers.GetValues("Content-Disposition").Single());
        Assert.Contains("no-store", download.Headers.CacheControl!.ToString());
        await using var body = await download.Content.ReadAsStreamAsync(ct);
        Assert.Equal(SHA256.HashData(bytes), await SHA256.HashDataAsync(body, ct));
    }
    [Fact(Timeout = 30000)]
    public async Task SystemDownloadTicketIsScopedToTheConfirmedFileAndSurvivesAccessRefresh()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new TestClock();
        await using var peer = new MediaPeer();
        await using var server = new ServerFixture { SourceFactory = peer.Compose, ConfigureServices = services => services.AddSingleton<TimeProvider>(clock) };
        server.UseRealHttp();
        var (phone, session) = await server.Phone();
        using var client = phone;
        using var system = server.CreateClient();
        var cwd = server.Services.GetRequiredService<ServerSettings>().StateDirectory;
        var file = Path.Combine(cwd, "download Ω.bin");
        byte[] bytes = [1, 2, 3, 4];
        await File.WriteAllBytesAsync(file, bytes, ct);
        peer.Item = JsonSerializer.SerializeToElement(new { id = "system-file", type = "agentMessage", text = $"[File](<{file.Replace('\\', '/')}>)" });
        var attachment = Assert.Single(MessageMedia.SourceAttachments(peer.Item, new AttachmentContext(Cwd: cwd)));
        var url = $"/v1/threads/chat/turns/turn/items/system-file/attachments/{attachment.Descriptor.Id}";

        Assert.Equal(HttpStatusCode.Unauthorized, (await system.GetAsync(url + "/download-ticket", ct)).StatusCode);
        using var issued = await client.GetAsync(url + "/download-ticket", ct);
        issued.EnsureSuccessStatusCode();
        Assert.Contains("no-store", issued.Headers.CacheControl!.ToString());
        using var document = JsonDocument.Parse(await issued.Content.ReadAsStringAsync(ct));
        var grant = document.RootElement;
        Assert.Equal("download Ω.bin", grant.GetProperty("name").GetString());
        Assert.Equal(bytes.LongLength, grant.GetProperty("sizeBytes").GetInt64());
        var ticket = grant.GetProperty("ticket").GetString()!;
        system.DefaultRequestHeaders.Authorization = new("Download", ticket);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(url + "/system-download", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await system.GetAsync("/v1/session", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await system.GetAsync(url + "/download", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await system.GetAsync(url.Replace("system-file", "other-file") + "/system-download", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await system.GetAsync(url + "/system-download?path=private", ct)).StatusCode);

        var auth = server.Services.GetRequiredService<DeviceAuthorization>();
        var identity = server.Services.GetRequiredService<SourceBoundary>().Identity;
        var refreshed = await auth.RefreshAsync(new(session.RefreshToken, Guid.NewGuid().ToString()), identity, ct);
        Assert.NotEqual(session.AccessToken, refreshed.AccessToken);
        using (var download = await system.GetAsync(url + "/system-download", ct))
        {
            download.EnsureSuccessStatusCode();
            Assert.Equal(bytes.LongLength, download.Content.Headers.ContentLength);
            Assert.Equal(bytes, await download.Content.ReadAsByteArrayAsync(ct));
        }

        await File.WriteAllBytesAsync(file, [1, 2, 3, 4, 5], ct);
        using (var changed = await system.GetAsync(url + "/system-download", ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
            Assert.Contains("attachment_download_changed", await changed.Content.ReadAsStringAsync(ct));
        }
        clock.Now += TimeSpan.FromMinutes(31);
        Assert.Equal(HttpStatusCode.Unauthorized, (await system.GetAsync(url + "/system-download", ct)).StatusCode);

        // A newly issued ticket is invalidated by explicit device revocation.
        refreshed = await auth.RefreshAsync(new(session.RefreshToken, Guid.NewGuid().ToString()), identity, ct);
        client.DefaultRequestHeaders.Authorization = new("Bearer", refreshed.AccessToken);
        using var replacement = await client.GetFromJsonAsync<JsonDocument>(url + "/download-ticket", ApiJson.Wire, ct);
        system.DefaultRequestHeaders.Authorization = new("Download", replacement!.RootElement.GetProperty("ticket").GetString());
        await auth.RevokeAsync(session.DeviceId, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, (await system.GetAsync(url + "/system-download", ct)).StatusCode);
    }
    [Fact(Timeout = 30000)]
    public async Task BusySystemDownloadCanRetryAndTicketInspectionRemainsAvailable()
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new FirstDownloadWrite(expected: 2);
        await using var peer = new MediaPeer();
        await using var server = new ServerFixture { SourceFactory = peer.Compose, ConfigureServices = services => services.AddSingleton<IStartupFilter>(gate) };
        server.UseRealHttp();
        var (phone, _) = await server.Phone();
        using var client = phone;
        using var system = server.CreateClient();
        var cwd = server.Services.GetRequiredService<ServerSettings>().StateDirectory;
        var file = Path.Combine(cwd, "parallel-download.bin");
        var bytes = new byte[1024 * 1024];
        new Random(87).NextBytes(bytes);
        await File.WriteAllBytesAsync(file, bytes, ct);
        peer.Item = JsonSerializer.SerializeToElement(new { id = "parallel-file", type = "agentMessage", text = $"[File](<{file.Replace('\\', '/')}>)" });
        var attachment = Assert.Single(MessageMedia.SourceAttachments(peer.Item, new AttachmentContext(Cwd: cwd)));
        var url = $"/v1/threads/chat/turns/turn/items/parallel-file/attachments/{attachment.Descriptor.Id}";

        var first = client.GetAsync(url + "/download", HttpCompletionOption.ResponseHeadersRead, ct);
        var second = client.GetAsync(url + "/download", HttpCompletionOption.ResponseHeadersRead, ct);
        try
        {
            await gate.Entered.Task.WaitAsync(ct);
            using var firstResponse = await first;
            using var secondResponse = await second;
            firstResponse.EnsureSuccessStatusCode();
            secondResponse.EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync(url + "/metadata", ct)).StatusCode);
            Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync(url + "/download", ct)).StatusCode);

            using var ticket = await client.GetFromJsonAsync<JsonDocument>(url + "/download-ticket", ApiJson.Wire, ct);
            system.DefaultRequestHeaders.Authorization = new("Download", ticket!.RootElement.GetProperty("ticket").GetString());
            using var busy = await system.GetAsync(url + "/system-download", ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, busy.StatusCode);
            var error = await busy.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct);
            Assert.Equal("attachment_busy", error?.Error);
            Assert.True(error?.Retryable);

            gate.Release.TrySetResult();
            Assert.Equal(bytes, await firstResponse.Content.ReadAsByteArrayAsync(ct));
            Assert.Equal(bytes, await secondResponse.Content.ReadAsByteArrayAsync(ct));
            Assert.Equal(bytes, await system.GetByteArrayAsync(url + "/system-download", ct));
        }
        finally { gate.Release.TrySetResult(); }
    }
    [Theory(Timeout = 30000)]
    [InlineData(false)] [InlineData(true)]
    public async Task ActiveDownloadSurvivesBearerRefreshButAbortsAfterDeviceRevocation(bool revoke)
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new FirstDownloadWrite();
        await using var peer = new MediaPeer();
        await using var server = new ServerFixture { SourceFactory = peer.Compose, ConfigureServices = services => services.AddSingleton<IStartupFilter>(gate) };
        server.UseRealHttp();
        var (phone, session) = await server.Phone();
        using var client = phone;
        var cwd = server.Services.GetRequiredService<ServerSettings>().StateDirectory;
        var file = Path.Combine(cwd, "live-download.bin");
        var bytes = new byte[1024 * 1024];
        new Random(57).NextBytes(bytes);
        await File.WriteAllBytesAsync(file, bytes, ct);
        const string itemId = "live-download";
        var link = file.Replace('\\', '/');
        peer.Item = JsonSerializer.SerializeToElement(new { id = itemId, type = "agentMessage", text = $"[File](<{link}>)" });
        var attachment = Assert.Single(MessageMedia.SourceAttachments(peer.Item, new AttachmentContext(Cwd: cwd)));
        var url = $"/v1/threads/chat/turns/turn/items/{itemId}/attachments/{attachment.Descriptor.Id}/download";

        var pending = client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        try
        {
            await gate.Entered.Task.WaitAsync(ct);
            using var download = await pending;
            download.EnsureSuccessStatusCode();
            var authorization = server.Services.GetRequiredService<DeviceAuthorization>();
            if (revoke) await authorization.RevokeAsync(session.DeviceId, ct);
            else
            {
                var identity = server.Services.GetRequiredService<SourceBoundary>().Identity;
                var refreshed = await authorization.RefreshAsync(new(session.RefreshToken, Guid.NewGuid().ToString()), identity, ct);
                Assert.Equal(session.DeviceId, refreshed.DeviceId);
                Assert.NotEqual(session.AccessToken, refreshed.AccessToken);
                Assert.Throws<ApiFault>(() => authorization.Authorize(session.AccessToken));
            }
            gate.Release.TrySetResult();
            await using var body = await download.Content.ReadAsStreamAsync(ct);
            if (revoke) await Assert.ThrowsAnyAsync<IOException>(async () => _ = await SHA256.HashDataAsync(body, ct));
            else Assert.Equal(SHA256.HashData(bytes), await SHA256.HashDataAsync(body, ct));
        }
        finally { gate.Release.TrySetResult(); }
    }
    [Theory(Timeout = 30000)]
    [InlineData("")] [InlineData("/metadata")] [InlineData("/download")]
    public async Task HistoricalHttpScopeValidationAndRevocationPreventPrivateBinaryDisclosure(string endpoint)
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new MediaPeer(); await using var server = new ServerFixture { SourceFactory = peer.Compose }; server.UseRealHttp(); var (phone, session) = await server.Phone(); using var client = phone;
        var url = peer.Url + endpoint;
        var before = peer.Native.Requests.Count;
        foreach (var suffix in new[] { "?path=private", "?url=https%3A%2F%2Fexample.invalid", "?" }) Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(url + suffix, ct)).StatusCode);
        Assert.Equal(before, peer.Native.Requests.Count);
        peer.Hold = true; var pending = client.GetAsync(url, ct); var held = await peer.Held.Reader.ReadAsync(ct); await server.Services.GetRequiredService<DeviceAuthorization>().RevokeAsync(session.DeviceId, ct); peer.Native.Stream.Reply(held, peer.Response());
        using var revoked = await pending; Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode); Assert.DoesNotContain("image/png", revoked.Content.Headers.ContentType?.ToString() ?? ""); Assert.DoesNotContain("iVBOR", await revoked.Content.ReadAsStringAsync(ct));
    }
    [Fact(Timeout = 30000)]
    public async Task HistoricalHttpLimitsTwoSourceReadsAndReleasesPermitsAfterCancellation()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new MediaPeer(); await using var server = new ServerFixture { SourceFactory = peer.Compose }; var (phone, _) = await server.Phone(); using var client = phone;
        peer.Hold = true; using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct); var first = client.GetAsync(peer.Url, cancel.Token); var heldFirst = await peer.Held.Reader.ReadAsync(ct); var second = client.GetAsync(peer.Url, ct); var heldSecond = await peer.Held.Reader.ReadAsync(ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync(peer.Url, ct)).StatusCode);
        cancel.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first); peer.Native.Stream.Reply(heldFirst, peer.Response()); peer.Native.Stream.Reply(heldSecond, peer.Response()); using var completed = await second; completed.EnsureSuccessStatusCode();
        peer.Hold = false; using var retry = await client.GetAsync(peer.Url, ct); retry.EnsureSuccessStatusCode();
    }
    [Fact(Timeout = 30000)]
    public async Task NativeAccountSwitchAfterLoadingBytesCannotReturnSuccessfulBinary()
    {
        var ct = TestContext.Current.CancellationToken; await using var peer = new MediaPeer(); await using var server = new ServerFixture { SourceFactory = peer.Compose }; var (phone, _) = await server.Phone(); using var client = phone;
        var reads = 0; peer.Native.BeforeAccountRead = () => { if (++reads == 5) peer.Native.AccountId = "different-workspace"; };
        using var response = await client.GetAsync(peer.Url, ct); Assert.Equal(HttpStatusCode.Conflict, response.StatusCode); Assert.DoesNotContain("image/png", response.Content.Headers.ContentType?.ToString() ?? ""); Assert.Contains("source_changed", await response.Content.ReadAsStringAsync(ct)); Assert.True(reads >= 5);
    }
}
