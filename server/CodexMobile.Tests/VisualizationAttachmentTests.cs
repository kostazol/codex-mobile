using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.History;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

public sealed class VisualizationAttachmentTests
{
    private const string ThreadId = "01a21d7b-1000-7000-8000-000000000001";
    private const string OtherThreadId = "01a21d7b-1000-7000-8000-000000000002";
    private const string TurnId = "visualization-turn";
    private const string ItemId = "visualization-answer";
    private const string Name = "bridge-designs.html";
    private const string Before = "Device layouts are ready.";
    private const string After = "Choose the layout with a list and a detail card.";

    private static string Marker(string path, bool titled = false) => "\uE200visualize\uE202" +
        (titled
            ? JsonSerializer.Serialize(new { path = path.Replace('\\', '/'), mode = "wide", title = "Interactive design · Overview" })
            : JsonSerializer.Serialize(new { path = path.Replace('\\', '/'), mode = "wide" })) + "\uE201";

    private static JsonElement Item(string text) => JsonSerializer.SerializeToElement(new
    { id = ItemId, type = "agentMessage", phase = "final_answer", text });

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StandaloneVisualizationUsesOpaqueHistoryLinkAndAuthenticatedDownload(bool titled)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var home = Path.Combine(directory.Root, "synthetic-home");
        var workspace = Path.Combine(directory.Root, "workspace");
        var file = Path.Combine(home, "visualizations", "2026", "11", "27", ThreadId, Name);
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var bytes = Encoding.UTF8.GetBytes("<!doctype html><meta charset=\"utf-8\"><p>Тест визуализации Ω</p>");
        await File.WriteAllBytesAsync(file, bytes, ct);

        await using var native = new NativeSourcePeer();
        await using var server = Serve(native, workspace, home, Item(Before + "\n\n" + Marker(file, titled) + "\n\n" + After), out var downloaded);
        using var anonymous = server.CreateClient();
        var (phone, _) = await server.Phone();
        using var client = phone;

        var threadRoute = $"/v1/threads/{ThreadId}/turns";
        using var history = await client.GetAsync(threadRoute + "?view=desktop", ct);
        history.EnsureSuccessStatusCode();
        var rawHistory = await history.Content.ReadAsStringAsync(ct);
        var page = JsonSerializer.Deserialize<HistoryPage>(rawHistory, ApiJson.Wire)!;
        var message = Assert.Single(Assert.Single(page.Turns).Outline!.Events, value => value.Kind == "message").Message!;
        var attachment = Assert.Single(message.Attachments ?? []);
        Assert.True(attachment.CanOpen);
        Assert.Equal(Name, attachment.Name);
        Assert.Equal(ItemId, attachment.ItemId);
        Assert.Equal("file", attachment.Kind);
        Assert.Matches("^[0-9a-f]{64}$", attachment.Id);
        Assert.Matches("^codex-visualization:[0-9a-f]{64}$", attachment.LinkTarget!);
        Assert.Equal(Before + "\n\n[" + Name + "](<" + attachment.LinkTarget + ">)\n\n" + After, message.Text);
        Assert.DoesNotContain("synthetic-home", rawHistory, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("2026/11/27", rawHistory);
        Assert.DoesNotContain("\uE200", message.Text);

        var attachmentRoute = $"{threadRoute}/{TurnId}/items/{ItemId}/attachments/{attachment.Id}";
        await CheckHtml(anonymous, client, attachmentRoute, bytes, file, home, downloaded, ct);
    }

    // The test client can read the final byte before the endpoint releases its file
    // handle. Wait for the successful transfer to return before replacing the file.
    private sealed class DownloadCompletion(TaskCompletionSource completed) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, continuation) =>
            {
                await continuation(context);
                if (context.Response.StatusCode == 200 &&
                    context.Request.Path.Value?.EndsWith("/download", StringComparison.Ordinal) == true)
                    completed.TrySetResult();
            });
            next(app);
        };
    }

    private static ServerFixture Serve(NativeSourcePeer native, string workspace, string home, JsonElement item, out Task downloaded)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        downloaded = completed.Task;
        native.ThreadForId = id => JsonSerializer.SerializeToElement(new { id, cwd = workspace });
        native.ExtraSend = (stream, request) =>
        {
            switch (request.GetProperty("method").GetString())
            {
                case "thread/turns/list":
                    stream.Reply(request, new { data = new[] { new { id = TurnId, status = "completed", items = new[] { item } } } });
                    break;
                case "thread/items/list":
                case "thread/items/read":
                    stream.Reply(request, new { data = new[] { new { turnId = TurnId, item } } });
                    break;
                default:
                    throw new InvalidOperationException("Unexpected native visualization operation.");
            }
        };
        var server = new ServerFixture
        {
            ConfigureServices = services => services.AddSingleton<IStartupFilter>(new DownloadCompletion(completed)),
            SourceFactory = provider =>
            {
                var settings = provider.GetRequiredService<ServerSettings>();
                var roots = new MediaRoots(Path.Combine(settings.StateDirectory, "uploads"), home);
                var store = provider.GetRequiredService<AttachmentStore>();
                var authorization = provider.GetRequiredService<DeviceAuthorization>();
                var attachments = new NativeHistoryAttachments(native.Context, roots, store, authorization, native.Clock);
                return new NativeCodexSource(native.Context, native.Observations, native.Clock,
                    media: new NativeHistoricalMedia(native.Context, roots, store, authorization, attachments), uploads: true,
                    timeline: new NativeTimeline(native.Context, native.Observations, native.Clock, attachments),
                    history: new NativeHistory(native.Context, native.Clock, attachments));
            }
        };
        server.UseRealHttp();
        return server;
    }

    private static async Task CheckHtml(HttpClient anonymous, HttpClient client, string attachmentRoute, byte[] bytes,
        string file, string home, Task downloaded, CancellationToken ct)
    {
        using var denied = await anonymous.GetAsync(attachmentRoute + "/download", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        var crossThreadRoute = attachmentRoute.Replace(ThreadId, OtherThreadId, StringComparison.Ordinal);
        using var wrongThread = await client.GetAsync(crossThreadRoute + "/download", ct);
        Assert.Equal(HttpStatusCode.NotFound, wrongThread.StatusCode);
        using var preview = await client.GetAsync(attachmentRoute, ct);
        preview.EnsureSuccessStatusCode();
        Assert.Equal("text/html", preview.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("attachment;", preview.Content.Headers.GetValues("Content-Disposition").Single());
        Assert.Equal("nosniff", preview.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(bytes, await preview.Content.ReadAsByteArrayAsync(ct));
        using var metadata = await client.GetAsync(attachmentRoute + "/metadata", ct);
        metadata.EnsureSuccessStatusCode();
        Assert.Equal(new AttachmentDownloadMetadata(Name, bytes.LongLength),
            await metadata.Content.ReadFromJsonAsync<AttachmentDownloadMetadata>(ApiJson.Wire, ct));
        using var download = await client.GetAsync(attachmentRoute + "/download", HttpCompletionOption.ResponseHeadersRead, ct);
        download.EnsureSuccessStatusCode();
        Assert.Equal("application/octet-stream", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal(bytes.LongLength, download.Content.Headers.ContentLength);
        Assert.Equal("attachment; filename*=UTF-8''" + Name, download.Content.Headers.GetValues("Content-Disposition").Single());
        Assert.True(download.Headers.CacheControl?.NoStore);
        await using (var body = await download.Content.ReadAsStreamAsync(ct))
            Assert.Equal(SHA256.HashData(bytes), await SHA256.HashDataAsync(body, ct));
        await downloaded.WaitAsync(ct);

        var protectedFile = Path.Combine(home, "private.html");
        await File.WriteAllTextAsync(protectedFile, "Private file outside the visualization root", ct);
        File.Delete(file);
        await CreateHardLink(file, protectedFile, ct);
        using var linked = await client.GetAsync(attachmentRoute + "/download", ct);
        Assert.Equal(HttpStatusCode.NotFound, linked.StatusCode);
        Assert.DoesNotContain("Private file", await linked.Content.ReadAsStringAsync(ct));
    }

    [Fact(Timeout = 30000)]
    public async Task PublishedScreenshotsSupportAuthenticatedPreviewAndDownloadInTheirOwnThread()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var home = Path.Combine(directory.Root, "synthetic-home");
        var workspace = Directory.CreateDirectory(Path.Combine(directory.Root, "workspace")).FullName;
        var root = Directory.CreateDirectory(Path.Combine(home, "visualizations", "2026", "11", "27", ThreadId)).FullName;
        var file = Path.Combine(root, "overview.png");
        var target = file.Replace('\\', '/');
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        await File.WriteAllBytesAsync(file, bytes, ct);
        var text = Marker(Path.Combine(root, Name)) + "\n\n1. [Overview](" + target + ")";
        await using var native = new NativeSourcePeer();
        await using var server = Serve(native, workspace, home, Item(text), out var downloaded);
        using var anonymous = server.CreateClient();
        var (phone, _) = await server.Phone();
        using var client = phone;
        var threadRoute = $"/v1/threads/{ThreadId}/turns";
        var page = await client.GetFromJsonAsync<HistoryPage>(threadRoute + "?view=desktop", ApiJson.Wire, ct);
        var message = Assert.Single(Assert.Single(page!.Turns).Outline!.Events, row => row.Kind == "message").Message!;
        var screenshot = Assert.Single(message.Attachments!, a => a.LinkTarget == target);
        Assert.True(screenshot.CanOpen);
        Assert.Null(screenshot.UnavailableReason);
        Assert.Contains("[Overview](" + target + ")", message.Text);
        Assert.Contains("codex-visualization:", message.Text);
        var route = $"{threadRoute}/{TurnId}/items/{ItemId}/attachments/{screenshot.Id}";
        using var denied = await anonymous.GetAsync(route, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var preview = await client.GetAsync(route, ct);
        Assert.Equal("image/png", preview.Content.Headers.ContentType?.MediaType);
        Assert.Equal(bytes, await preview.Content.ReadAsByteArrayAsync(ct));
        Assert.Equal(new AttachmentDownloadMetadata("overview.png", bytes.Length),
            await client.GetFromJsonAsync<AttachmentDownloadMetadata>(route + "/metadata", ApiJson.Wire, ct));
        Assert.Equal(bytes, await client.GetByteArrayAsync(route + "/download", ct));
        await downloaded.WaitAsync(ct);
        using var wrong = await client.GetAsync(route.Replace(ThreadId, OtherThreadId, StringComparison.Ordinal), ct);
        Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);
        await File.WriteAllTextAsync(file, "Not an image", ct);
        foreach (var suffix in new[] { "", "/metadata", "/download" })
        {
            using var invalid = await client.GetAsync(route + suffix, ct);
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, invalid.StatusCode);
        }
        var other = Path.Combine(home, "private.png");
        await File.WriteAllBytesAsync(other, bytes, ct);
        File.Delete(file);
        await CreateHardLink(file, other, ct);
        using var linked = await client.GetAsync(route + "/download", ct);
        Assert.Equal(HttpStatusCode.NotFound, linked.StatusCode);
    }

    [Theory(Timeout = 30000)]
    [InlineData("other-thread")]
    [InlineData("other-codex-home-file")]
    [InlineData("workspace-file")]
    [InlineData("wrong-extension")]
    [InlineData("inline-code")]
    [InlineData("fenced-code")]
    [InlineData("tilde-fenced-code")]
    public async Task OutOfScopePathsAndLiteralExamplesCannotCreateVisualizationAttachments(string scenario)
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        var home = Path.Combine(directory.Root, "synthetic-home");
        var workspace = Path.Combine(directory.Root, "workspace");
        var file = scenario switch
        {
            "other-thread" => Path.Combine(home, "visualizations", "2026", "11", "27", OtherThreadId, Name),
            "other-codex-home-file" => Path.Combine(home, "settings", Name),
            "workspace-file" => Path.Combine(workspace, Name),
            "wrong-extension" => Path.Combine(home, "visualizations", "2026", "11", "27", ThreadId, "private.txt"),
            _ => Path.Combine(home, "visualizations", "2026", "11", "27", ThreadId, Name)
        };
        Directory.CreateDirectory(workspace);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, "Synthetic file", ct);

        var marker = Marker(file, titled: true);
        var literal = scenario switch
        {
            "inline-code" => "An example: `" + marker + "`.",
            "fenced-code" => "```text\n" + marker + "\n```",
            "tilde-fenced-code" => "~~~text\n" + marker + "\n~~~",
            _ => null
        };
        await using var peer = new HistoryPeer(Path.Combine(directory.Root, "uploads"), home);
        peer.Native.ThreadForId = id => JsonSerializer.SerializeToElement(new { id, cwd = workspace });
        peer.Head = JsonSerializer.SerializeToElement(new
        {
            data = new[] { new { id = TurnId, status = "completed", items = new[] { Item(literal ?? marker) } } }
        });
        var epoch = await peer.Start(ct);
        var page = await peer.Source.HistoryAsync(ThreadId, epoch, null, true, ct);
        var message = Assert.Single(Assert.Single(page.Turns).Messages);
        Assert.Empty(message.Attachments ?? []);
        Assert.Empty(peer.Retained.Paths);
        if (literal is not null) Assert.Equal(literal, message.Text);
        else
        {
            Assert.DoesNotContain("\uE200", message.Text);
            Assert.DoesNotContain("synthetic-home", message.Text);
            Assert.DoesNotContain("workspace", message.Text);
            Assert.Contains(scenario == "wrong-extension" ? "visualization.html" : Name, message.Text);
        }
    }

    [Fact]
    public void TwoDefaultVisualizationsAndFiveScreenshotsKeepTheirSourceLinks()
    {
        using var directory = new TestDirectory();
        var root = Path.Combine(directory.Root, "visualizations", "2026", "12", "12", ThreadId).Replace('\\', '/');
        var context = new AttachmentContext(CodexHome: directory.Root, ThreadId: ThreadId);
        string Default(string name) => "\uE200visualize\uE202" + JsonSerializer.Serialize(new { path = root + "/" + name }) + "\uE201";
        var screenshots = Enumerable.Range(1, 5).Select(i => $"[Design {i}]({root}/{i}.png)");
        var text = Default("home.html") + "\n\n" + Default("settings.html") + "\n\n" + string.Join('\n', screenshots);
        var message = MessageProjection.Project(Item(text), ItemId, context);
        Assert.DoesNotContain("\uE200", message.Text);
        Assert.Equal(7, message.Attachments!.Length);
        Assert.Equal(2, message.Attachments!.Count(a => a.LinkTarget!.StartsWith("codex-visualization:", StringComparison.Ordinal)));
        Assert.All(message.Attachments!, a =>
        {
            Assert.True(a.CanOpen);
            Assert.Contains(a.LinkTarget!, message.Text);
        });
    }

    [Fact]
    public void VisualizationTitleDoesNotChangeAttachmentIdentityOrGrantWorkspaceAccess()
    {
        using var directory = new TestDirectory();
        var file = Path.Combine(directory.Root, "visualizations", "2026", "12", "29", ThreadId, Name).Replace('\\', '/');
        var context = new AttachmentContext(CodexHome: directory.Root, ThreadId: ThreadId);
        var path = JsonSerializer.Serialize(file);
        var untitled = MessageProjection.Project(Item(Marker(file)), ItemId, context);
        var expected = Assert.Single(untitled.Attachments!);
        var title = JsonSerializer.Serialize("Overview [private](private.md) `layout`");
        var titled = MessageProjection.Project(Item("\uE200visualize\uE202{\"title\":" + title + ",\"path\":" + path + "}\uE201"), ItemId, context);
        Assert.Equal(expected, Assert.Single(titled.Attachments!));
        Assert.Equal(untitled.Text, titled.Text);

        foreach (var extra in new[] { ",\"title\":42", ",\"title\":\"A\",\"title\":\"B\"", ",\"unknown\":\"A\"" })
        {
            var malformed = MessageProjection.Project(Item("\uE200visualize\uE202{\"path\":" + path + extra + "}\uE201"), ItemId, context);
            Assert.Empty(malformed.Attachments ?? []);
        }
    }

    [Fact]
    public void ScreenshotLinksDoNotAuthorizeOtherThreadsPrivateStateOrCodeExamples()
    {
        using var directory = new TestDirectory();
        var root = Path.Combine(directory.Root, "visualizations", "2026", "12", "12", ThreadId).Replace('\\', '/');
        var context = new AttachmentContext(CodexHome: directory.Root, ThreadId: ThreadId);
        foreach (var target in new[] { root.Replace(ThreadId, OtherThreadId) + "/photo.png", root + "/private.json",
            root + "/other.html", root + "/sub/photo.png", root + "/../photo.png", root + "/photo.png:extra.png",
            root.Replace("/12/12/", "/02/30/") + "/photo.png", directory.Root + "/private.png" })
        {
            var message = MessageProjection.Project(Item($"[Link]({target})"), ItemId, context);
            Assert.DoesNotContain(message.Attachments ?? [], a => a.CanOpen);
        }
        var example = $"[Link]({root}/photo.png)";
        foreach (var text in new[] { "`" + example + "`", "```md\n" + example + "\n```", "~~~md\n" + example + "\n~~~" })
            Assert.DoesNotContain(MessageProjection.Project(Item(text), ItemId, context).Attachments ?? [], a => a.CanOpen);
    }

    [Fact]
    public void InlineVisualizationDoesNotPublishItsPayloadOrHideTheFollowingWorkspaceLink()
    {
        using var directory = new TestDirectory();
        var text = "Example " + Marker("[Hidden](private.md)") + " and [Guide](guide.md).";
        var message = MessageProjection.Project(Item(text), ItemId, new AttachmentContext(directory.Root));

        Assert.Equal(text, message.Text);
        Assert.Equal("guide.md", Assert.Single(message.Attachments!).LinkTarget);
    }

    private static async Task CreateHardLink(string link, string existing, CancellationToken ct)
    {
        var windows = OperatingSystem.IsWindows();
        var command = new ProcessStartInfo(windows ? "cmd.exe" : "ln")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in windows ? new[] { "/d", "/c", "mklink", "/H", link, existing } : new[] { existing, link })
            command.ArgumentList.Add(argument);
        using var creation = Process.Start(command)!;
        await creation.WaitForExitAsync(ct);
        Assert.Equal(0, creation.ExitCode);
    }
}
