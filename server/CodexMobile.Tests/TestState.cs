using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Tests;

internal sealed class TestClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class MemoryDocuments : IPrivateDocuments
{
    public Dictionary<string, byte[]> Data { get; } = new(StringComparer.Ordinal);
    public bool RefuseWrites { get; set; }
    public bool RefuseAfterPublication { get; set; }
    public Task<byte[]?> ReadAsync(string path, int maximumBytes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = Data.GetValueOrDefault(path);
        if (result?.Length > maximumBytes) throw new InvalidDataException();
        return Task.FromResult(result?.ToArray());
    }
    public Task WriteAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (RefuseWrites) throw new IOException("Synthetic refusal.");
        Data[path] = bytes.ToArray();
        if (RefuseAfterPublication) throw new IOException("Synthetic durability acknowledgement loss after replacement.");
        return Task.CompletedTask;
    }
}

internal sealed class TestDirectory : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "codex-mobile-dotnet-" + Guid.NewGuid().ToString("N"));
    public void Dispose()
    {
        // A unique fixture root is owned by this instance; never remove a
        // caller-provided path or a deployment state directory.
        if (Directory.Exists(Root)) Directory.Delete(Root, true);
    }
}

internal static class SavedQueueFixture
{
    internal static JsonObject Row(string scope, string threadId, MessageRequest message, long createdAt = 1) => new()
    {
        ["scope"] = scope,
        ["threadId"] = threadId,
        ["item"] = new JsonObject
        {
            ["id"] = message.OperationId,
            ["message"] = LegacyJson.Own(JsonSerializer.SerializeToElement(message, ApiJson.Wire)),
            ["attachments"] = new JsonArray(),
            ["state"] = "queued",
            ["error"] = null,
            ["createdAt"] = createdAt
        }
    };

    internal static byte[] State(params JsonObject[] rows) => Encoding.UTF8.GetBytes(LegacyJson.Stringify(new JsonObject
    {
        ["schema"] = 1,
        ["rows"] = new JsonArray(rows),
        ["receipts"] = new JsonObject()
    }));

    internal static JsonElement Remove(string itemId, JsonElement page, string operationId) => JsonSerializer.SerializeToElement(new
    {
        operationId,
        action = "remove",
        expectedRevision = page.GetProperty("revision").GetString(),
        itemId
    }, ApiJson.Wire);
}
