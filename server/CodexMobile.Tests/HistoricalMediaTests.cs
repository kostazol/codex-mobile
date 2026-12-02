using System.Security.Cryptography;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Media;
using Xunit;

namespace CodexMobile.Tests;

public sealed class HistoricalMediaTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for actual legacy media fixtures.");
    private static string? Text(JsonElement row, string key) => row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    [Fact(Timeout = 60000)]
    public async Task ActualLegacyMediaProvenanceBytesFormatsAndErrorsMatchAcrossSupportedStorage()
    {
        using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "media-cases.json"), TestContext.Current.CancellationToken));
        var failures = new List<string>(); var rows = document.RootElement.GetProperty("rows"); Assert.True(rows.GetArrayLength() >= 72);
        var names = rows.EnumerateArray().Select(row => Text(row, "name")).ToHashSet();
        foreach (var required in new[] { "uploads-image", "uploads-root-trailing-separator", "managed-codex", "managed-codex-nested", "managed-project", "clipboard-exact", "image-view-workspace", "workspace-link-existing", "hardlink-preserved", "inline-file-note.txt", "ordinary-image-workspace-denied", "workspace-link-tampered-target", "junction-component-denied", "junction-root-denied", "literal-traversal-denied", "file-max.bin", "file-huge.bin", "inline-large", "image-format-png-ascii-header" }) Assert.Contains(required, names);
        foreach (var row in rows.EnumerateArray())
        {
            var name = row.GetProperty("name").GetString()!;
            try
            {
                var source = row.GetProperty("source"); var legacy = source.GetProperty("attachment");
                NativeAttachment projected;
                if (row.TryGetProperty("item", out var item))
                {
                    var contextJson = row.GetProperty("context"); var context = new AttachmentContext(Text(contextJson, "cwd"), Text(contextJson, "uploadsDirectory"), Text(contextJson, "codexHome"), Text(contextJson, "desktopTempDirectory"));
                    projected = Assert.Single(MessageMedia.SourceAttachments(item, context));
                }
                else
                {
                    var dataSource = legacy.GetProperty("source");
                    projected = new(JsonSerializer.Deserialize<HistoryAttachment>(legacy.GetProperty("descriptor"), ApiJson.Wire)!, new(Text(dataSource, "type")!, Text(dataSource, "value")!));
                }
                // Compare the actual production projection before exercising private read provenance.
                if (name is "explicit-unavailable" or "workspace-link-tampered-target") projected = new(JsonSerializer.Deserialize<HistoryAttachment>(legacy.GetProperty("descriptor"), ApiJson.Wire)!, projected.Source, projected.WorkspaceLink, projected.ImageView);
                else if (row.TryGetProperty("item", out _)) Assert.Equal(legacy.GetProperty("descriptor").GetRawText(), JsonSerializer.Serialize(projected.Descriptor, ApiJson.Wire));
                var root = row.GetProperty("roots"); var roots = new MediaRoots(Text(root, "uploadsDirectory")!, Text(root, "codexHome"), Text(root, "desktopTempDirectory"));
                var expectedError = row.TryGetProperty("error", out var error);
                try
                {
                    var content = await HistoricalMediaReader.ReadAsync(projected, roots, Text(source, "cwd"), TestContext.Current.CancellationToken);
                    Assert.False(expectedError, "Expected a specific legacy media error."); var expected = row.GetProperty("expected");
                    Assert.Equal(expected.GetProperty("length").GetInt32(), content.Data.Length);
                    Assert.Equal(expected.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(content.Data)));
                    Assert.Equal(expected.GetProperty("name").GetString(), content.Name); Assert.Equal(expected.GetProperty("mimeType").GetString(), content.MimeType);
                }
                catch (ApiFault fault) { Assert.True(expectedError, fault.Code); Assert.Equal(error.GetProperty("code").GetString(), fault.Code); Assert.Equal(error.GetProperty("status").GetInt32(), fault.Status); Assert.DoesNotContain(Fixtures, fault.Message); }
            }
            catch (Exception error) { failures.Add(name + ": " + error.GetType().Name + " " + error.Message[..Math.Min(450, error.Message.Length)]); }
        }
        foreach (var row in document.RootElement.GetProperty("signatures").EnumerateArray()) Assert.Equal(Text(row, "expected"), HistoricalMediaReader.ImageMime(Convert.FromBase64String(row.GetProperty("data").GetString()!)));
        foreach (var row in document.RootElement.GetProperty("paths").EnumerateArray()) Assert.Equal(row.GetProperty("expected").GetBoolean(), HistoricalMediaReader.SafeLocalPath(row.GetProperty("value").GetString()!));
        Assert.True(failures.Count == 0, string.Join("\n", failures) + "\nMedia differences: " + failures.Count);
    }
    [Fact(Timeout = 10000)]
    public async Task CanceledMediaReadNeverReturnsPrivateBytesOrOpensCallerSelectedStorage()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken); cancellation.Cancel();
        var descriptor = new HistoryAttachment("id", "item", "private.txt", "file", null, true, null);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HistoricalMediaReader.ReadAsync(new(descriptor, new("file", "not-a-real-native-path")), new("not-a-real-root"), cancellationToken: cancellation.Token));
        Assert.DoesNotContain("private", JsonSerializer.Serialize(new MediaRoots("private-storage", "private-home", "private-temp"), ApiJson.Wire));
        Assert.DoesNotContain("private", new MediaRoots("private-storage").ToString());
        Assert.DoesNotContain("secret", JsonSerializer.Serialize(new MediaContent("secret"u8.ToArray(), "attachment", "text/plain"), ApiJson.Wire));
    }
    [Fact(Timeout = 10000)]
    public async Task OpenedIdentityRejectsAnInPlaceChangeAndReleasesEveryHandle()
    {
        using var directory = new TestDirectory(); Directory.CreateDirectory(directory.Root); var file = Path.Combine(directory.Root, "note.txt");
        await File.WriteAllTextAsync(file, "original", TestContext.Current.CancellationToken);
        using (var opened = StableMediaFile.Open(directory.Root, file))
        {
            // Eight bytes on both sides: losing the mtime check must fail this test.
            await File.WriteAllTextAsync(file, "modified", TestContext.Current.CancellationToken);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(5));
            await Assert.ThrowsAsync<IOException>(() => opened.ReadAsync(1024, TestContext.Current.CancellationToken));
        }
        // Rename succeeds after the failed read: retained native handles did not leak.
        File.Move(file, file + ".moved");
        using var next = StableMediaFile.Open(directory.Root, file + ".moved");
        Assert.Equal("modified"u8.ToArray(), await next.ReadAsync(1024, TestContext.Current.CancellationToken));
    }
    [Fact]
    public void FullFileIdentityRejectsHighWordCollisionsAndIgnoresDirectoryMetadataChanges()
    {
        var original = new MediaFileIdentity(1, 2, 3, 4, 5, 6);
        var collidingLowWord = original with { InodeHigh = 7 };
        Assert.NotEqual(original, collidingLowWord); Assert.False(original.SameObject(collidingLowWord));
        Assert.False(original.SameObject(original with { Volume = 8 }));
        Assert.False(original.SameObject(original with { Inode = 9 }));
        // Other files can be created in a held parent directory. Its content
        // timestamps/size do not constitute a replacement of the directory itself.
        Assert.True(original.SameObject(original with { Length = 0, Modified = 10, ModifiedFraction = 11 }));
    }
    [Fact(Timeout = 10000)]
    public async Task PathReplacementIsEitherPinnedByWindowsOrRejectedByLinuxIdentity()
    {
        using var directory = new TestDirectory(); Directory.CreateDirectory(directory.Root); var file = Path.Combine(directory.Root, "note.txt");
        await File.WriteAllTextAsync(file, "original", TestContext.Current.CancellationToken);
        using (var opened = StableMediaFile.Open(directory.Root, file))
        {
            if (OperatingSystem.IsWindows()) Assert.Throws<IOException>(() => File.Move(file, file + ".old"));
            else
            {
                File.Move(file, file + ".old"); await File.WriteAllTextAsync(file, "replacement", TestContext.Current.CancellationToken);
                await Assert.ThrowsAsync<IOException>(() => opened.ReadAsync(1024, TestContext.Current.CancellationToken));
            }
        }
        File.Delete(file);
        await File.WriteAllTextAsync(file, "new source", TestContext.Current.CancellationToken);
        using var next = StableMediaFile.Open(directory.Root, file);
        Assert.Equal("new source"u8.ToArray(), await next.ReadAsync(1024, TestContext.Current.CancellationToken));
    }
}
