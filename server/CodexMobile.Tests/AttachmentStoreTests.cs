using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Persistence;
using CodexMobile.Infrastructure.Attachments;
using CodexMobile.Infrastructure.Persistence;
using Xunit;

namespace CodexMobile.Tests;

internal static class AttachmentStoreFixture
{
    public static async Task<UploadedAttachment> UploadAsync(AttachmentStore store, string scope, string name, string mimeType, byte[] bytes, CancellationToken ct)
    {
        var operation = Guid.NewGuid().ToString();
        var transfer = await store.BeginAsync(scope, new BeginAttachmentTransfer(operation, name, mimeType, bytes.LongLength));
        Assert.Equal(0, transfer.Offset);
        for (var offset = 0; offset < bytes.Length; offset += transfer.ChunkBytes)
        {
            var count = Math.Min(bytes.Length - offset, transfer.ChunkBytes);
            var chunk = await store.AppendAsync(scope, operation, offset, Convert.ToBase64String(bytes.AsSpan(offset, count)), token: ct);
            Assert.Equal(offset + count, chunk.Offset);
        }
        return await store.CompleteAsync(scope, operation, bytes.LongLength, Convert.ToHexStringLower(SHA256.HashData(bytes)), token: ct);
    }
}

public sealed partial class AttachmentStoreTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for actual legacy upload fixtures.");
    private sealed class Space : IStorageSpaceProbe
    {
        public BigInteger Available = BigInteger.One << 60; public bool Measurable = true;
        public Task<BigInteger> AvailableBytesAsync(CancellationToken cancellationToken = default) => Measurable ? Task.FromResult(Available) : throw new IOException("Synthetic probe outage.");
    }
    private sealed class FaultDocuments(IPrivateDocuments inner) : IPrivateDocuments
    {
        public string? Failure;
        public Task<byte[]?> ReadAsync(string relativePath, int maximumBytes, CancellationToken cancellationToken = default) => inner.ReadAsync(relativePath, maximumBytes, cancellationToken);
        public async Task WriteAsync(string relativePath, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
        { if (Failure == "before") throw new IOException(); await inner.WriteAsync(relativePath, bytes, cancellationToken); if (Failure == "after") throw new IOException(); }
    }
    private static string? Text(JsonElement value, string field) => value.TryGetProperty(field, out var part) && part.ValueKind == JsonValueKind.String ? part.GetString() : null;
    private static string[] Strings(JsonElement value, string field) => value.TryGetProperty(field, out var part) ? part.EnumerateArray().Select(item => item.GetString()!).ToArray() : [];
    private static bool Flag(JsonElement value, string field) => value.TryGetProperty(field, out var part) && part.ValueKind == JsonValueKind.True;
    [Fact(Timeout = 90000)]
    public async Task ActualLegacyUploadsChunksPinsRetentionAndRecoveryMatchTheProductionCSharpStore()
    {
        using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "upload-cases.json"), TestContext.Current.CancellationToken));
        Assert.Equal(15, fixture.RootElement.GetArrayLength()); var failures = new List<string>();
        foreach (var row in fixture.RootElement.EnumerateArray())
        {
            var name = row.GetProperty("name").GetString()!; var root = row.GetProperty("root").GetString()!;
            Assert.StartsWith(Path.GetFullPath(Fixtures) + Path.DirectorySeparatorChar, Path.GetFullPath(root));
            var documents = new FaultDocuments(new PrivateDocuments(root)); var files = new PrivateAttachmentFiles(root); var space = new Space(); var capacity = new StorageCapacity(space, 1024); var clock = new TestClock(); var allocation = "";
            AttachmentStore Make() => new(documents, files, capacity, clock, () => allocation);
            var store = Make(); var index = 0;
            try
            {
                foreach (var step in row.GetProperty("steps").EnumerateArray())
                {
                    var action = step.GetProperty("action"); var method = Text(action, "method")!; allocation = Text(step, "allocation")!; documents.Failure = Text(action, "fail");
                    clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(step.GetProperty("now").GetInt64());
                    if (action.TryGetProperty("available", out var bytes)) space.Available = BigInteger.Parse(bytes.ValueKind == JsonValueKind.String ? bytes.GetString()! : bytes.GetRawText());
                    if (action.TryGetProperty("measurement", out var measurable)) space.Measurable = measurable.GetBoolean();
                    var scope = Text(action, "scope") ?? "epoch:device"; var client = Text(action, "client") ?? "client"; var operation = Text(action, "operationId")!; var admitCalls = 0;
                    Task Admit() { admitCalls++; if (action.TryGetProperty("admitFailAt", out var at) && at.GetInt32() == admitCalls) throw new ApiFault(409, "source_changed", "Synthetic source change."); return Task.CompletedTask; }
                    object? result = null; object? error = null;
                    try
                    {
                        switch (method)
                        {
                            case "begin": result = await store.BeginAsync(scope, action.GetProperty("input"), Admit); break;
                            case "append": result = await store.AppendAsync(scope, operation, action.GetProperty("offset").GetInt64(), Text(action, "dataBase64")!, Admit, TestContext.Current.CancellationToken); break;
                            case "complete": result = await store.CompleteAsync(scope, operation, action.GetProperty("size").GetInt64(), Text(action, "digest")!, Admit, TestContext.Current.CancellationToken); break;
                            case "cancel": result = await store.CancelAsync(scope, operation, Admit); break;
                            case "pin": result = await store.PinAsync(scope, Strings(action, "ids"), "chat", client, action.TryGetProperty("origin", out var origin) ? origin.Deserialize<AttachmentPinOrigin>(ApiJson.Wire) : null); break;
                            case "confirm": await store.ConfirmPinAsync(scope, "chat", client, Text(action, "reservation")); break;
                            case "unpin": await store.UnpinAsync(scope, "chat", client, Text(action, "reservation")); break;
                            case "rearm": result = await store.RearmPinsAsync(scope, "chat", client); break;
                            case "retain": await store.RetainAsync(scope, Strings(action, "ids")); break;
                            case "observe": await store.RetainObservedAsync(Text(action, "epoch") ?? "epoch", Strings(action, "paths")); break;
                            case "queue-probe": await store.ReconcilePinsAsync((_, _) => Flag(action, "outage") ? throw new IOException() : Task.FromResult(new AttachmentQueuePresence(Strings(action, "present"), Flag(action, "safeToRelease")))); break;
                            case "refusal-probe": result = await store.ReconcileRefusedPinsAsync((_, _) => Flag(action, "outage") ? throw new IOException() : Task.FromResult(Flag(action, "refused"))); break;
                            case "history-probe": result = await store.ReconcileConfirmedPinsAsync((_, _, _) => Flag(action, "outage") ? throw new IOException() : Task.FromResult(Text(action, "evidence") switch { "delivered" => AttachmentDeliveryEvidence.Delivered, "absent" => AttachmentDeliveryEvidence.Absent, "queued" => AttachmentDeliveryEvidence.Queued, _ => AttachmentDeliveryEvidence.Unknown })); break;
                            case "expire": await store.ExpireAsync(); break;
                            case "resolve": result = (await store.ResolveAsync(scope, Strings(action, "ids"))).Select(value => new { value.File.Id, value.File.Name, value.File.MimeType, value.File.Size, value.File.ExpiresAt, value.Path }).ToArray(); break;
                            case "restart": await store.DisposeAsync(); store = Make(); break;
                            default: throw new InvalidDataException();
                        }
                    }
                    catch (ApiFault fault) { error = new { code = fault.Code, status = fault.Status, message = fault.Message, retryable = fault.Retryable }; }
                    catch (AttachmentStorageException) { error = new { storage = true }; }
                    void Equal(JsonElement expected, object? actual, string subject) => Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected.GetRawText()), JsonSerializer.SerializeToNode(actual, ApiJson.Wire)), subject + " differs: " + JsonSerializer.Serialize(actual, ApiJson.Wire));
                    Equal(step.GetProperty("error"), error, "error"); Equal(step.GetProperty("result"), result, "result"); Assert.Equal(step.GetProperty("admitCalls").GetInt32(), admitCalls);
                    var metadata = await documents.ReadAsync("uploads.json", 64 * 1024 * 1024, TestContext.Current.CancellationToken);
                    Assert.True(JsonNode.DeepEquals(JsonNode.Parse(step.GetProperty("state").GetRawText()), metadata is null ? null : JsonNode.Parse(metadata)), "durable metadata differs");
                    var actualFiles = new List<object>(); var uploadRoot = Path.Combine(root, "uploads");
                    if (Directory.Exists(uploadRoot)) foreach (var path in Directory.EnumerateFiles(uploadRoot).OrderBy(Path.GetFileName, StringComparer.Ordinal)) { var data = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken); actualFiles.Add(new { name = Path.GetFileName(path), length = data.Length, sha256 = Convert.ToHexStringLower(SHA256.HashData(data)) }); }
                    Equal(step.GetProperty("files"), actualFiles, "private files"); index++;
                }
            }
            catch (Exception fault) { failures.Add(name + " step " + index + ": " + fault.GetType().Name + " " + fault.Message[..Math.Min(500, fault.Message.Length)]); }
            finally { await store.DisposeAsync(); }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
