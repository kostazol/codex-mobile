using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.History;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Server.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

public sealed class CitationAttachmentTests
{
    private static string Citation(string path) => ":codex-file-citation{path=\"" + path + "\" artifact_kind=\"workbook\" purpose=\"output\"}";
    private static JsonElement Item(string text) => JsonSerializer.SerializeToElement(new { id = "answer", type = "agentMessage", text });

    [Fact]
    public void AssistantFileCitationProjectsWorkspaceWorkbookWithoutExposingDirective()
    {
        using var directory = new TestDirectory();
        var file = Path.Combine(directory.Root, ".generated", "outputs", "Аудит прав — смена шаблона.xlsx");
        var text = "The workbook is ready.\n\n" + Citation(file.Replace('\\', '/'));
        var message = MessageProjection.Project(Item(text), "fallback", new(Cwd: directory.Root));
        var attachment = Assert.Single(message.Attachments!);
        Assert.True(attachment.CanOpen);
        Assert.Equal("Аудит прав — смена шаблона.xlsx", attachment.Name);
        Assert.Equal("file", attachment.Kind);
        Assert.NotNull(attachment.LinkTarget);
        Assert.StartsWith("The workbook is ready.\n\n[", message.Text);
        Assert.EndsWith("](<" + attachment.LinkTarget + ">)", message.Text);
        Assert.DoesNotContain(":codex-file-citation", message.Text);
        Assert.False(message.Truncated);
        var source = Assert.Single(MessageMedia.SourceAttachments(Item(text), new(Cwd: directory.Root)));
        Assert.True(source.WorkspaceLink);
        Assert.Equal(Path.GetFullPath(file), source.Source.Value);
    }

    [Fact]
    public void CitationsPreserveLiteralCharactersSourceOrderAndDuplicateIdentity()
    {
        using var directory = new TestDirectory();
        var first = Path.Combine(directory.Root, "literal &amp; [x](y) %.xlsx#L12");
        var second = Path.Combine(directory.Root, "second.xlsx");
        var raw = Citation(first) + " then [Existing](<" + second.Replace('\\', '/') + ">) then " + Citation(first);
        var message = MessageProjection.Project(Item(raw), "fallback", new(Cwd: directory.Root));
        Assert.Equal(new[] { "literal &amp; [x](y) %.xlsx#L12", "second.xlsx" }, message.Attachments!.Select(value => value.Name));
        var attachment = message.Attachments![0];
        Assert.Contains("%25", attachment.LinkTarget!);
        Assert.Contains("%23L12", attachment.LinkTarget!);
        Assert.Contains("&#38;amp; &#91;x&#93;&#40;y&#41; %.xlsx#L12", message.Text);
        Assert.Equal(2, message.Text.Split("](<" + attachment.LinkTarget + ">)").Length - 1);
        Assert.Equal(Path.GetFullPath(first), MessageMedia.SourceAttachments(Item(raw), new(Cwd: directory.Root))[0].Source.Value);
        var capped = MessageProjection.Project(Item(string.Join("\n", Enumerable.Range(1, 17)
            .Select(index => Citation(Path.Combine(directory.Root, index + ".xlsx"))))), "fallback", new(Cwd: directory.Root));
        Assert.Equal(8, capped.Attachments!.Length);
        Assert.True(capped.AttachmentsTruncated);
        var extra = Assert.IsType<HistoryAttachment[]>(capped.AdditionalWorkspaceLinks);
        Assert.Equal(Enumerable.Range(9, 8).Select(index => $"{index}.xlsx"), extra.Select(link => link.Name));
        Assert.True(capped.AdditionalWorkspaceLinksTruncated);
        Assert.Contains("](<" + extra[0].LinkTarget + ">)", capped.Text);
        Assert.EndsWith(Citation(Path.Combine(directory.Root, "17.xlsx")), capped.Text);
        var unsupported = Citation(Path.Combine(directory.Root, ".local", "private.xlsx")) + " [Existing](<" + second.Replace('\\', '/') + ">)";
        Assert.Equal("second.xlsx", Assert.Single(MessageProjection.Project(Item(unsupported), "fallback", new(Cwd: directory.Root)).Attachments!).Name);
    }

    [Theory]
    [InlineData("inline-code")]
    [InlineData("fenced-code")]
    [InlineData("tilde-code")]
    [InlineData("unknown-attribute")]
    [InlineData("duplicate-path")]
    [InlineData("relative-path")]
    [InlineData("outside-workspace")]
    [InlineData("protected-path")]
    [InlineData("missing-quote")]
    [InlineData("user-message")]
    public void LiteralMalformedAndUnsafeCitationsRemainUnchanged(string scenario)
    {
        using var directory = new TestDirectory();
        var file = Path.Combine(directory.Root, "report.xlsx");
        var citation = Citation(file);
        var raw = scenario switch
        {
            "inline-code" => "`" + citation + "`",
            "fenced-code" => "```text\nconst marker = \"```\";\n" + citation + "\n```",
            "tilde-code" => "~~~text\n" + citation + "\n~~~",
            "unknown-attribute" => Citation(Path.Combine(directory.Root, "[x](unrelated.xlsx).xlsx")).Replace("{path", "{\npath", StringComparison.Ordinal)[..^1] + " unexpected=\"yes\"}",
            "duplicate-path" => citation[..^1] + " path=\"" + file + "\"}",
            "relative-path" => Citation("report.xlsx"),
            "outside-workspace" => Citation(Path.Combine(Path.GetDirectoryName(directory.Root)!, "outside.xlsx")),
            "protected-path" => Citation(Path.Combine(directory.Root, ".local", "private.xlsx")),
            "missing-quote" => citation.Replace("\" artifact_kind", " artifact_kind", StringComparison.Ordinal),
            _ => citation
        };
        var item = scenario == "user-message" ? JsonSerializer.SerializeToElement(new { id = "user", type = "userMessage", content = new[] { new { type = "text", text = raw } } }) : Item(raw);
        var message = MessageProjection.Project(item, "fallback", new(Cwd: directory.Root));
        Assert.Equal(raw, message.Text);
        Assert.Empty(message.Attachments ?? []);
    }

    [Fact(Timeout = 30000)]
    public async Task CitationOnlyHistoryLoadsWorkspaceMetadataBeforeProjectingTheDownload()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        await using var peer = new HistoryPeer(Path.Combine(directory.Root, "uploads"), directory.Root);
        var file = Path.Combine(directory.Root, "report.xlsx");
        peer.Head = JsonSerializer.SerializeToElement(new { data = new[] { new { id = "turn", status = "completed", items = new[] { Item(Citation(file)) } } } });
        peer.Native.ThreadForId = _ => JsonSerializer.SerializeToElement(new { id = "chat", cwd = directory.Root });
        var epoch = await peer.Start(ct);
        var page = await peer.Source.HistoryAsync("chat", epoch, null, true, ct);
        var message = Assert.Single(Assert.Single(page.Turns).Messages);
        var attachment = Assert.Single(message.Attachments!);
        Assert.True(attachment.CanOpen);
        Assert.DoesNotContain(":codex-file-citation", message.Text);
        Assert.True(peer.Calls("thread/read") > 0);
        Assert.Contains(Path.GetFullPath(file), peer.Retained.Paths.SelectMany(paths => paths));
    }

    [Fact(Timeout = 30000)]
    public async Task FileCitationDownloadUsesFreshNativeIdentityAndExactAuthenticatedBytes()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new MediaPeer();
        await using var server = new ServerFixture { SourceFactory = peer.Compose };
        server.UseRealHttp();
        using var anonymous = server.CreateClient();
        var (phone, _) = await server.Phone();
        using var client = phone;
        var cwd = server.Services.GetRequiredService<ServerSettings>().StateDirectory;
        const string name = "Аудит [Ω] &amp; 100%.xlsx#L12";
        var file = Path.Combine(cwd, ".generated", "outputs", name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var bytes = new byte[65537];
        new Random(37).NextBytes(bytes);
        await File.WriteAllBytesAsync(file, bytes, ct);
        peer.Item = Item(Citation(file));
        var attachment = Assert.Single(MessageProjection.Project(peer.Item, "fallback", new(Cwd: cwd)).Attachments!);
        var url = $"/v1/threads/chat/turns/turn/items/{attachment.ItemId}/attachments/{attachment.Id}";
        using var unauthorized = await anonymous.GetAsync(url + "/download", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        using var metadata = await client.GetAsync(url + "/metadata", ct);
        metadata.EnsureSuccessStatusCode();
        Assert.Equal(new AttachmentDownloadMetadata(name, bytes.LongLength), await metadata.Content.ReadFromJsonAsync<AttachmentDownloadMetadata>(ApiJson.Wire, ct));
        using var download = await client.GetAsync(url + "/download", ct);
        download.EnsureSuccessStatusCode();
        Assert.Equal(bytes.LongLength, download.Content.Headers.ContentLength);
        Assert.Equal(SHA256.HashData(bytes), SHA256.HashData(await download.Content.ReadAsByteArrayAsync(ct)));
        Assert.Equal("attachment; filename*=UTF-8''" + Uri.EscapeDataString(name), download.Content.Headers.GetValues("Content-Disposition").Single());
        Assert.Contains("no-store", download.Headers.CacheControl!.ToString());
        peer.Item = Item("The original citation was removed.");
        using var retired = await client.GetAsync(url + "/download", ct);
        Assert.Equal(HttpStatusCode.NotFound, retired.StatusCode);
        peer.Item = Item(Citation(file));
        File.Delete(file);
        using var missing = await client.GetAsync(url + "/metadata", ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("attachment_unavailable", await missing.Content.ReadAsStringAsync(ct));
    }
}
