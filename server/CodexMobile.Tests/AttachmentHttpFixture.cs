using System.Net.Http.Json;
using System.Security.Cryptography;
using CodexMobile.Contracts;
using Xunit;

namespace CodexMobile.Tests;

internal static class AttachmentHttpFixture
{
    public static async Task<UploadedAttachment> UploadAsync(HttpClient client, string name, string mimeType, byte[] bytes, CancellationToken ct)
    {
        var operation = Guid.NewGuid().ToString();
        const string route = "/v1/attachment-transfers";
        using var begin = await client.PostAsJsonAsync(route, new BeginAttachmentTransfer(operation, name, mimeType, bytes.LongLength), ApiJson.Wire, ct);
        begin.EnsureSuccessStatusCode();
        var transfer = (await begin.Content.ReadFromJsonAsync<AttachmentTransferStarted>(ApiJson.Wire, ct))!;
        Assert.Equal(0, transfer.Offset);
        Assert.True(transfer.ChunkBytes > 0);

        for (var offset = 0; offset < bytes.Length; offset += transfer.ChunkBytes)
        {
            var count = Math.Min(bytes.Length - offset, transfer.ChunkBytes);
            var chunk = new { offset, dataBase64 = Convert.ToBase64String(bytes.AsSpan(offset, count)) };
            using var appended = await client.PostAsJsonAsync($"{route}/{operation}/chunks", chunk, ApiJson.Wire, ct);
            appended.EnsureSuccessStatusCode();
            Assert.Equal(offset + count, (await appended.Content.ReadFromJsonAsync<AttachmentChunkAccepted>(ApiJson.Wire, ct))!.Offset);
        }

        var complete = new { size = bytes.LongLength, sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)) };
        using var completed = await client.PostAsJsonAsync($"{route}/{operation}/complete", complete, ApiJson.Wire, ct);
        completed.EnsureSuccessStatusCode();
        return (await completed.Content.ReadFromJsonAsync<UploadedAttachment>(ApiJson.Wire, ct))!;
    }
}
