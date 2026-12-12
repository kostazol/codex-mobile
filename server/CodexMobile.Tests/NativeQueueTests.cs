using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Queues;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Queues;
using Microsoft.Data.Sqlite;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeQueueTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for actual legacy queue fixtures.");
    private static async Task<JsonDocument> Cases(CancellationToken ct) => JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "native-queue-cases.json"), ct));
    private static string Text(JsonElement value, string key) => value.GetProperty(key).Deserialize<string>(ApiJson.Wire)!;
    private static void Same(JsonElement expected, object actual, string name)
    {
        using var document = JsonDocument.Parse(NativeJson.Serialize(actual), new JsonDocumentOptions { MaxDepth = 128 });
        var left = LegacyJson.Stringify(expected); var right = LegacyJson.Stringify(document.RootElement);
        Assert.True(left == right, name + ": expected " + left[..Math.Min(600, left.Length)] + "; actual " + right[..Math.Min(600, right.Length)]);
    }
    private static bool? NativeOrderComplete(JsonElement source, JsonElement legacyPage)
    {
        var hasCursor = source.TryGetProperty("nextCursor", out var cursor) && cursor.ValueKind != JsonValueKind.Null;
        return !hasCursor && legacyPage.GetProperty("truncated").GetBoolean() ? true : null;
    }
    private static void SamePage(JsonElement expected, QueuePage actual, bool? orderComplete, string name)
    {
        Assert.True(actual.OrderComplete == orderComplete,
            $"{name}: expected orderComplete {orderComplete?.ToString() ?? "null"}, got {actual.OrderComplete?.ToString() ?? "null"}.");
        Same(expected, actual with { OrderComplete = null }, name);
    }
    private static AttachmentContext Context(JsonElement value) => new(Text(value, "cwd"), Text(value, "uploadsDir"));

    [Theory]
    [InlineData("queue.png", "notes.txt")]
    [InlineData("очередь 🖼.png", "заметки 日本語.txt")]
    public void SharedQueueKeepsOriginalUploadNamesThroughInlineNormalizationAndBodyEdit(string imageName, string fileName)
    {
        const string body = "Review the **attached inputs**.";
        const string editedBody = "Review both inputs.\nSummarize the differences.";
        const string imageId = "11111111-2222-4333-8444-555555555555";
        const string fileId = "22222222-3333-4444-8555-666666666666";
        const string operationId = "33333333-4444-4555-8666-777777777777";
        const string imageUrl = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aSXkAAAAASUVORK5CYII=";
        using var directory = new TestDirectory();
        var uploadRoot = Path.Combine(directory.Root, "uploads");
        var context = new AttachmentContext(UploadsDirectory: uploadRoot);
        var imagePath = Path.Combine(uploadRoot, imageId + "-stored-image.png");
        var filePath = Path.Combine(uploadRoot, fileId + "-stored-notes.txt");
        ResolvedUpload[] uploads =
        [
            new(new(imageId, imageName, "image/png", 68, 0), imagePath),
            new(new(fileId, fileName, "text/plain", 12, 0), filePath)
        ];
        var request = new MessageRequest(operationId, body, null, null, [], [imageId, fileId], Delivery: "queue");
        QueuePreviewAttachment[] expected = [new(imageName, "image"), new(fileName, "file")];
        var input = NativeMessageInput.Element(NativeMessageInput.BuildSharedQueue(request, uploads, new([], [], true, null)));

        QueueItem ProjectQueue(JsonElement parts)
        {
            var source = JsonSerializer.SerializeToElement(new
            {
                data = new[] { new { id = "queued", clientUserMessageId = operationId, input = parts } }
            }, ApiJson.Wire);
            return Assert.Single(NativeQueueProjection.Project("chat", source, false, null, context).Items);
        }

        var pending = ProjectQueue(input);
        Assert.Equal(body, pending.Message.Text);
        Assert.Equal(expected, pending.PreviewAttachments);
        var raw = Text(input[0], "text");
        var (authored, prefix) = MessageMedia.PrimaryInputText(input.EnumerateArray().ToArray(), context);
        Assert.Equal(body, authored);
        Assert.Equal(prefix + body, raw);
        Assert.StartsWith("# Files mentioned by the user:", prefix, StringComparison.Ordinal);
        Assert.Contains($"## {imageName}: {imagePath}", prefix, StringComparison.Ordinal);
        Assert.Contains("\nImage attachment: true\n", prefix, StringComparison.Ordinal);
        Assert.Contains($"## {fileName}: {filePath}", prefix, StringComparison.Ordinal);

        // After native normalization, the wrapper is the only filename evidence.
        var inline = JsonSerializer.SerializeToElement(new[]
        {
            input[0], JsonSerializer.SerializeToElement(new { type = "image", url = imageUrl }, ApiJson.Wire)
        }, ApiJson.Wire);
        var normalized = ProjectQueue(inline);
        Assert.Equal(body, normalized.Message.Text);
        Assert.Equal(expected, normalized.PreviewAttachments);
        Assert.True(normalized.Editable);

        var edited = NativeMessageInput.Element(NativeQueueProjection.Edit(inline, editedBody, context));
        Assert.Equal(prefix + editedBody, Text(edited[0], "text"));
        Assert.Equal(raw, Text(inline[0], "text"));
        Assert.Equal(inline[1].GetRawText(), edited[1].GetRawText());
        var editedQueue = ProjectQueue(edited);
        Assert.Equal(editedBody, editedQueue.Message.Text);
        Assert.Equal(expected, editedQueue.PreviewAttachments);

        JsonElement Delivered(JsonElement parts) =>
            JsonSerializer.SerializeToElement(new { id = operationId, type = "userMessage", content = parts }, ApiJson.Wire);
        HistoryMessage ProjectHistory(JsonElement item)
        {
            var turn = JsonSerializer.SerializeToElement(new { id = "turn", status = "completed", items = new[] { item } }, ApiJson.Wire);
            return Assert.Single(HistoryProjection.Turn(turn, context).Messages);
        }

        var delivered = Delivered(edited);
        var history = ProjectHistory(delivered);
        Assert.Equal(editedBody, history.Text);
        Assert.Equal(expected, history.Attachments!.Select(attachment => new QueuePreviewAttachment(attachment.Name, attachment.Kind)));
        Assert.All(history.Attachments!, attachment => Assert.True(attachment.CanOpen));
        Assert.Collection(MessageMedia.SourceAttachments(delivered, context),
            image => { Assert.Equal("data", image.Source.Type); Assert.Equal(imageUrl, image.Source.Value); },
            file => { Assert.Equal("file", file.Source.Type); Assert.Equal(filePath, file.Source.Value); });

        var unproven = MessageProjection.Project(delivered, operationId, new AttachmentContext());
        Assert.Equal(prefix + editedBody, unproven.Text);
        Assert.Equal("Image 1.png", Assert.Single(unproven.Attachments!).Name);
    }

    [Fact(Timeout = 60000)]
    public async Task NativeQueueProjectionAndLosslessEditsMatchActualLegacyRichInputAndResponseBudgets()
    {
        var ct = TestContext.Current.CancellationToken; using var cases = await Cases(ct); var projections = cases.RootElement.GetProperty("projections"); Assert.Equal(51, projections.GetArrayLength());
        foreach (var row in projections.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            var name = Text(row, "name");
            var source = row.GetProperty("source");
            QueuePage Project() => NativeQueueProjection.Project("chat", source, row.GetProperty("canSendNow").GetBoolean(), row.GetProperty("reason").ValueKind == JsonValueKind.Null ? null : Text(row, "reason"), Context(row.GetProperty("context")), new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("now").GetInt64()) });
            if (row.TryGetProperty("error", out var error)) { var fault = Assert.Throws<ApiFault>(Project); Same(error, new { status = fault.Status, code = fault.Code }, name); }
            else
            {
                var expected = row.GetProperty("page");
                SamePage(expected, Project(), NativeOrderComplete(source, expected), name);
            }
        }
        var edits = cases.RootElement.GetProperty("edits"); Assert.Equal(20, edits.GetArrayLength());
        foreach (var row in edits.EnumerateArray())
        {
            var input = row.GetProperty("input"); var name = Text(row, "name"); var original = LegacyJson.Stringify(input);
            Assert.Equal(row.GetProperty("editable").GetBoolean(), NativeQueueProjection.Editable(input));
            JsonArray Edit() => NativeQueueProjection.Edit(input, Text(row, "text"), Context(row.GetProperty("context")));
            if (row.TryGetProperty("error", out var error)) { var fault = Assert.Throws<ApiFault>(Edit); Same(error, new { status = fault.Status, code = fault.Code }, name); }
            else Same(row.GetProperty("result"), Edit(), name);
            Assert.Equal(original, LegacyJson.Stringify(input));
        }
    }
    [Fact(Timeout = 30000)]
    public async Task DesktopPendingQueueConversionMatchesActualLegacyTextImageFileAndOpaqueContextGates()
    {
        var ct = TestContext.Current.CancellationToken; using var cases = await Cases(ct); var pending = cases.RootElement.GetProperty("pending"); Assert.Equal(21, pending.GetArrayLength());
        foreach (var row in pending.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            var message = row.GetProperty("message"); var original = LegacyJson.Stringify(message);
            Assert.Equal(row.GetProperty("sendable").GetBoolean(), DesktopPendingInput.Sendable(message));
            if (row.TryGetProperty("error", out var error)) { var fault = Assert.Throws<ApiFault>(() => DesktopPendingInput.Convert(message)); Same(error, new { status = fault.Status, code = fault.Code }, Text(message, "id")); }
            else Same(row.GetProperty("result"), DesktopPendingInput.Convert(message), Text(message, "id"));
            Assert.Equal(original, LegacyJson.Stringify(message));
        }
    }
    [Fact(Timeout = 60000)]
    public async Task QueueDeliveryInspectionMatchesActualLegacyOrderedBoundarySourceFenceAndReadBudgetTraces()
    {
        using var cases = await Cases(TestContext.Current.CancellationToken); var recovery = cases.RootElement.GetProperty("recovery"); Assert.True(recovery.GetArrayLength() >= 60);
        foreach (var row in recovery.EnumerateArray())
        {
            var trace = new List<object[]>(); var counts = new Dictionary<string, int>(); var clock = new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(1793836800000) };
            int Call(string kind, string? cursor = null)
            {
                counts.TryGetValue(kind, out var current); counts[kind] = ++current; var key = kind + ":" + current;
                trace.Add(kind == "history" ? [kind, cursor!] : [kind]);
                if (row.TryGetProperty("advances", out var advances) && advances.TryGetProperty(key, out var milliseconds)) clock.Now = clock.Now.AddMilliseconds(milliseconds.GetInt64());
                if (row.TryGetProperty("failAt", out var fail) && fail.GetString() == key) throw new IOException("Synthetic source refusal.");
                return current - 1;
            }
            var actual = await QueueDeliveryInspection.InspectAsync(row.GetProperty("items").EnumerateArray().ToArray(),
                _ => Task.FromResult(row.GetProperty("queues")[Call("queue")].Deserialize<QueuePage>(ApiJson.Wire)!),
                (cursor, _) => Task.FromResult(row.GetProperty("histories")[Call("history", cursor)]),
                _ => { Call("authorize"); return Task.CompletedTask; }, clock, TestContext.Current.CancellationToken);
            Assert.True(actual.ToString().ToLowerInvariant() == Text(row, "evidence"), Text(row, "name") + ": evidence differs.");
            Same(row.GetProperty("trace"), trace, Text(row, "name") + ": reads/authority");
        }
    }
    private static JsonElement Element(string value) { using var document = JsonDocument.Parse(value); return document.RootElement.Clone(); }
    [Fact(Timeout = 60000)]
    public async Task DesktopQueueProjectionMatchesActualLegacyCoordinatorDeduplicationStatesRichEditsAndLimits()
    {
        var ct = TestContext.Current.CancellationToken; using var cases = await Cases(ct); var rows = cases.RootElement.GetProperty("desktop"); Assert.Equal(40, rows.GetArrayLength());
        foreach (var row in rows.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            var name = Text(row, "name");
            var source = row.GetProperty("source");
            var pending = row.GetProperty("pending");
            QueuePage Project() => DesktopQueueProjection.Project("chat", source, pending, row.GetProperty("canSend").GetBoolean(), Context(row.GetProperty("context")), new TestClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(row.GetProperty("now").GetInt64()) });
            if (name == "response-budget")
            {
                // The frozen coordinator refused this complete snapshot. The current contract shortens previews instead.
                Same(row.GetProperty("error"), new { status = 502, code = "source_budget_exceeded" }, name);
                var page = Project();
                Assert.True(page.Truncated);
                Assert.False(page.OrderComplete);
                Assert.InRange(NativeJson.Serialize(page).Length, 1, 65536);
                Assert.Equal(20, pending.GetArrayLength());
                Assert.Equal(pending.EnumerateArray().Select(item => Text(item, "id")), page.Items.Select(item => item.Id));
                foreach (var (original, shown) in pending.EnumerateArray().Zip(page.Items))
                {
                    var text = Text(original, "text");
                    Assert.InRange(shown.Message.Text.Length, 1, text.Length - 1);
                    Assert.StartsWith(shown.Message.Text, text, StringComparison.Ordinal);
                    Assert.False(shown.Editable);
                }
            }
            else if (row.TryGetProperty("error", out var error)) { var fault = Assert.Throws<ApiFault>(Project); Same(error, new { status = fault.Status, code = fault.Code }, name); }
            else
            {
                var page = Project();
                var expected = row.GetProperty("page");
                var orderComplete = pending.GetArrayLength() != 0 ? false : NativeOrderComplete(source, expected);
                SamePage(expected, page, orderComplete, name);
                var json = Encoding.UTF8.GetString(NativeJson.Serialize(page)); Assert.DoesNotContain("PRIVATE_NOT_PROJECTED", json, StringComparison.Ordinal);
                Assert.DoesNotContain("C:\\\\synthetic", json, StringComparison.Ordinal);
            }
        }
    }
    [Fact(Timeout = 30000)]
    public async Task DesktopPendingQueueMatchesActualLegacyFileReadsWithoutChangingOrPublishingOtherProfileState()
    {
        var ct = TestContext.Current.CancellationToken; using var cases = await Cases(ct); var rows = cases.RootElement.GetProperty("pendingFiles"); Assert.Equal(15, rows.GetArrayLength());
        foreach (var row in rows.EnumerateArray())
        {
            var file = Text(row, "file"); var before = File.Exists(file) ? await File.ReadAllBytesAsync(file, ct) : null; var reader = new DesktopPendingQueue(file);
            if (row.TryGetProperty("error", out var error)) { var fault = await Assert.ThrowsAsync<ApiFault>(() => reader.ReadAsync("chat", ct)); Same(error, new { status = fault.Status, code = fault.Code, retryable = fault.Retryable }, Path.GetFileName(file)); }
            else
            {
                var value = await reader.ReadAsync("chat", ct); Same(row.GetProperty("result"), value, Path.GetFileName(file));
                Assert.DoesNotContain("PRIVATE_PROFILE_VALUE", value.GetRawText(), StringComparison.Ordinal); Assert.DoesNotContain("PRIVATE_OTHER_CHAT", value.GetRawText(), StringComparison.Ordinal);
            }
            if (before is null) Assert.False(File.Exists(file)); else Assert.Equal(before, await File.ReadAllBytesAsync(file, ct));
        }
    }
    private static QueuePage Empty() => new(1, "chat", "codex", [], false, "stable", 0);

    [Fact]
    public async Task CurrentDesktopQueueWinsOverTheFrozenJsonAndCannotFallBackOnFailure()
    {
        var ct = TestContext.Current.CancellationToken;
        using var directory = new TestDirectory();
        Directory.CreateDirectory(directory.Root);
        var file = Path.Combine(directory.Root, ".codex-global-state.json");
        var db = Path.ChangeExtension(file, ".sqlite");
        await File.WriteAllTextAsync(file, """{"queued-follow-ups":{}}""", ct);
        var reader = DesktopPendingQueue.ForProfile(directory.Root);
        Assert.Empty((await reader.ReadAsync("chat", ct)).EnumerateArray());
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA user_version=1;
                CREATE TABLE settings(scope TEXT, key TEXT, value TEXT, PRIMARY KEY(scope,key)) WITHOUT ROWID;
                INSERT INTO settings VALUES ('global','queued-follow-ups','{"chat":[{"id":"new","text":"current","context":{}}],"other":[]}'),
                  ('global','local-projects','{}'), ('other','queued-follow-ups','{}'), ('global','unrelated','not json');
                """;
            command.ExecuteNonQuery();
        }
        var before = await File.ReadAllBytesAsync(db, ct);
        Assert.Equal("new", Assert.Single((await reader.ReadAsync("chat", ct)).EnumerateArray()).GetProperty("id").GetString());
        Assert.Empty((await reader.ReadAsync("other", ct)).EnumerateArray());
        Assert.Equal(before, await File.ReadAllBytesAsync(db, ct));
        Assert.Equal(2, Directory.GetFiles(directory.Root).Length);

        foreach (var invalid in new[] { "broken"u8.ToArray(), WalHeader(before) })
        {
            await File.WriteAllBytesAsync(db, invalid, ct);
            Assert.Equal("queue_state_unavailable", (await Assert.ThrowsAsync<ApiFault>(() => reader.ReadAsync("chat", ct))).Code);
            Assert.Equal(2, Directory.GetFiles(directory.Root).Length);
        }
        static byte[] WalHeader(byte[] bytes)
        {
            var result = bytes.ToArray();
            result[18] = result[19] = 2;
            return result;
        }
    }
    [Fact(Timeout = 30000)]
    public async Task DesktopPendingQueueRejectsLinkedProfilePathsOversizedFilesAndCanceledReads()
    {
        var ct = TestContext.Current.CancellationToken; using var cases = await Cases(ct); var paths = cases.RootElement.GetProperty("pendingPaths");
        var canonical = await new DesktopPendingQueue(Text(paths, "canonical")).ReadAsync("chat", ct); Assert.Single(canonical.EnumerateArray());
        var linked = await Assert.ThrowsAsync<ApiFault>(() => new DesktopPendingQueue(Text(paths, "linked")).ReadAsync("chat", ct)); Assert.Equal("queue_state_unavailable", linked.Code);
        using var directory = new TestDirectory(); Directory.CreateDirectory(directory.Root); var file = Path.Combine(directory.Root, "oversized.json");
        await using (var stream = new FileStream(file, FileMode.CreateNew)) stream.SetLength(DesktopPendingQueue.MaximumFileBytes + 1L);
        var oversized = await Assert.ThrowsAsync<ApiFault>(() => new DesktopPendingQueue(file).ReadAsync("chat", ct)); Assert.Equal("queue_state_unavailable", oversized.Code);
        Assert.Equal(DesktopPendingQueue.MaximumFileBytes + 1L, new FileInfo(file).Length);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(ct); canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DesktopPendingQueue(Text(paths, "canonical")).ReadAsync("chat", canceled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DesktopPendingQueue(Path.Combine(directory.Root, "missing.json")).ReadAsync("chat", canceled.Token));
    }
    [Fact(Timeout = 30000)]
    public async Task QueueDeliveryInspectionCancellationAndLateRevocationNeverGrantPermissionToReplay()
    {
        var item = Element("{\"id\":\"native\",\"clientUserMessageId\":\"client\"}"); var history = Element("{\"data\":[{\"item\":{\"id\":\"client\",\"type\":\"userMessage\"}}]}");
        var ct = TestContext.Current.CancellationToken; using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct); cancel.Cancel(); var reads = 0;
        var result = await QueueDeliveryInspection.InspectAsync([item], _ => { reads++; return Task.FromResult(Empty()); }, (_, _) => { reads++; return Task.FromResult(history); }, _ => Task.CompletedTask, ct: cancel.Token);
        Assert.Equal(QueueEvidence.Unknown, result); Assert.Equal(0, reads);
        var authorized = true;
        result = await QueueDeliveryInspection.InspectAsync([item], _ => Task.FromResult(Empty()), (_, _) => { authorized = false; return Task.FromResult(history); }, _ => authorized ? Task.CompletedTask : Task.FromException(new ApiFault(401, "device_revoked", "Synthetic revocation")), ct: ct);
        Assert.Equal(QueueEvidence.Unknown, result);
        using var lateCancel = CancellationTokenSource.CreateLinkedTokenSource(ct); var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = QueueDeliveryInspection.InspectAsync([item], _ => Task.FromResult(Empty()), async (_, _) => { started.SetResult(); return await release.Task; }, _ => Task.CompletedTask, ct: lateCancel.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), ct); lateCancel.Cancel(); release.SetResult(history);
        // A provider ignoring cancellation cannot publish a late delivery proof.
        Assert.Equal(QueueEvidence.Unknown, await pending);
    }
    [Fact]
    public void RecoveryPreviewRetainsABoundedPrefixWhenAttachmentNamesFillThePage()
    {
        var items = Enumerable.Range(0, 20).Select(index =>
            new QueueItem("row-" + index, new("op-" + index, "Review", null, null, [], []), [], "queued", null, 0, false, false)
            {
                CanMutate = false,
                PreviewAttachments = Enumerable.Repeat(new QueuePreviewAttachment(new string('界', 160), "file"), 8).ToArray()
            }).ToArray();

        var preview = NativeQueueProjection.RecoveryPreview("chat", items, TimeProvider.System);

        Assert.True(preview.Truncated);
        Assert.InRange(preview.Items.Length, 1, items.Length - 1);
        Assert.Equal(items.Take(preview.Items.Length).Select(row => row.Id), preview.Items.Select(row => row.Id));
        Assert.All(preview.Items, row => Assert.Equal(8, row.PreviewAttachments!.Length));
        Assert.True(NativeJson.Serialize(preview).Length <= 65536);
    }

    [Fact(Timeout = 30000)]
    public async Task QueueProjectionSourceAndInspectionByteBoundsRetainFailClosedRichInputRules()
    {
        var source = new JsonObject { ["data"] = new JsonArray(new JsonObject { ["id"] = "native", ["clientUserMessageId"] = "client", ["input"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = new string('x', NativeQueueProjection.ContextBytes) }) }) };
        using var sourceDocument = JsonDocument.Parse(NativeJson.Serialize(source)); var fault = Assert.Throws<ApiFault>(() => NativeQueueProjection.Source(sourceDocument.RootElement)); Assert.Equal("source_budget_exceeded", fault.Code);
        var large = Element("{\"data\":[],\"nextCursor\":\"more\",\"private\":\"" + new string('x', 1024 * 1024) + "\"}"); var reads = 0;
        var outcome = await QueueDeliveryInspection.InspectAsync([Element("{\"id\":\"native\"}")], _ => Task.FromResult(Empty()), (cursor, _) =>
        {
            reads++; using var page = JsonDocument.Parse("{\"data\":[],\"nextCursor\":\"page-" + reads + "\",\"private\":\"" + large.GetProperty("private").GetString() + "\"}"); return Task.FromResult(page.RootElement.Clone());
        }, _ => Task.CompletedTask, ct: TestContext.Current.CancellationToken);
        Assert.Equal(QueueEvidence.Unknown, outcome); Assert.Equal(32, reads);
        Assert.Equal("queued", new QueueItem("id", new("operation", "text", null, null, [], []), [], "queued", null, 0).State);
        Assert.DoesNotContain("sendNowUnavailableReason", Encoding.UTF8.GetString(NativeJson.Serialize(new QueueItem("id", new("operation", "text", null, null, [], []), [], "queued", null, 0))), StringComparison.Ordinal);
    }
}
