using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Persistence;
using CodexMobile.Core.Queues;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeQueueCommandTests
{
    private static string Fixtures => Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for actual original queue adapter fixtures.");
    internal static async Task<JsonDocument> Cases(CancellationToken ct) => JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Combine(Fixtures, "queue-command-cases.json"), ct));
    internal static string Text(JsonElement value, string key) => value.GetProperty(key).Deserialize<string>(ApiJson.Wire)!;
    internal static void Same(JsonElement expected, object actual, string name)
    {
        var value = NativeQueueCommandPeer.Element(actual); var left = LegacyJson.Stringify(expected); var right = LegacyJson.Stringify(value);
        Assert.True(left == right, name + ": expected " + left[..Math.Min(left.Length, 1500)] + "; actual " + right[..Math.Min(right.Length, 1500)]);
    }
    [Fact(Timeout = 120000)]
    public async Task NativeDesktopAndSessionQueueCommandsMatchActualLegacyRichInputsClaimsAndCoordinatorWrites()
    {
        var ct = TestContext.Current.CancellationToken; using var cases = await Cases(ct); Assert.Equal(95, cases.RootElement.GetArrayLength());
        var differences = 0;
        var normalizedEnqueues = 0;
        foreach (var row in cases.RootElement.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested(); await using var peer = new NativeQueueCommandPeer(row); var epoch = await peer.Start(ct); var checkpoints = new QueueCheckpoints();
            var operation = Text(row, "operation"); var label = Text(row, "route") + "/" + operation + "/" + Text(row.GetProperty("config"), "name");
            var input = row.GetProperty("input").Deserialize<MessageRequest>(ApiJson.Wire)!; var mutation = row.GetProperty("mutation").Deserialize<QueueMutationRequest>(ApiJson.Wire)!;
            async Task Execute()
            {
                if (operation == "enqueue")
                {
                    var attachments = row.GetProperty("attachments").EnumerateArray().Select(upload => new CodexMobile.Core.Attachments.ResolvedUpload(upload.Deserialize<UploadedAttachment>(ApiJson.Wire)!, Text(upload, "path"))).ToArray();
                    var action = await peer.Queues.EnqueueAsync("chat", input, attachments, peer.Authority(epoch), ct);
                    if (row.TryGetProperty("action", out var expected)) Assert.Equal(expected.GetString(), action.ToString().ToLowerInvariant());
                }
                else if (operation == "mutate") _ = await peer.Queues.MutateAsync("chat", mutation, peer.Authority(epoch), checkpoints, ct);
                else if (operation == "sendNow") _ = await peer.Queues.SendNowAsync("chat", mutation.ItemId!, peer.CurrentQueueRevision(), peer.Authority(epoch), checkpoints, ct);
                else _ = await peer.Queues.RecoverAsync("chat", row.GetProperty("original"), row.GetProperty("config").GetProperty("immediate").GetBoolean(), peer.Authority(epoch), ct);
            }
            if (row.TryGetProperty("error", out var expectedError))
            {
                var fault = await Assert.ThrowsAsync<ApiFault>(Execute);
                if (row.TryGetProperty("safetyDifference", out _)) { differences++; Assert.Equal(504, fault.Status); Assert.Equal("command_outcome_unknown", fault.Code); }
                else { Assert.True(fault.Status == expectedError.GetProperty("status").GetInt32() && fault.Code == Text(expectedError, "code"), label + ": expected " + expectedError.GetRawText() + "; actual " + fault.Status + "/" + fault.Code); }
            }
            else await Execute();
            var expectedWrites = row.GetProperty("writes");
            if (label == "session/enqueue/rich")
            {
                // Compare the original LocalImage paths and all other parts
                // before allowing only this deliberate transport conversion.
                var writes = (JsonArray)NativeQueueCommandPeer.Node(expectedWrites)!;
                var add = writes.OfType<JsonObject>().Single(write => (string?)write["method"] == "thread/queue/add");
                var parameters = (JsonObject)add["params"]!;
                var legacyInput = (JsonArray)parameters["input"]!;
                Same(NativeQueueCommandPeer.Element(legacyInput), Assert.Single(peer.ImagePreparations), label + ": original input before native image preparation");
                parameters["input"] = await peer.FixturePreparedImagesAsync(legacyInput, ct);
                expectedWrites = NativeQueueCommandPeer.Element(writes);
                normalizedEnqueues++;
            }
            else Assert.Empty(peer.ImagePreparations);
            Same(expectedWrites, peer.Writes, label + ": native writes"); Same(row.GetProperty("checkpoints"), checkpoints.Trace, label + ": durable checkpoints");
        }
        Assert.Equal(2, differences);
        Assert.Equal(1, normalizedEnqueues);
    }
    private static JsonElement SendNowCase(JsonElement cases, string name) =>
        cases.EnumerateArray().Single(value => Text(value, "route") == "session" && Text(value, "operation") == "sendNow" &&
            Text(value.GetProperty("config"), "name") == name);

    private static void AlternateMetadataDuringQueueReads(NativeQueueCommandPeer peer, JsonObject item, bool changed)
    {
        item["responsesapiClientMetadata"] = new JsonObject { ["client"] = "synthetic-client", ["trace"] = "original-trace" };
        var send = peer.Native.ExtraSend!;
        var reads = 0;
        peer.Native.ExtraSend = (stream, request) =>
        {
            if (Text(request, "method") == "thread/queue/list")
            {
                reads++;
                var trace = changed && reads > 1 ? "different-trace" : "original-trace";
                item["responsesapiClientMetadata"] = reads % 2 == 0
                    ? new JsonObject { ["trace"] = trace, ["client"] = "synthetic-client" }
                    : new JsonObject { ["client"] = "synthetic-client", ["trace"] = trace };
            }
            send(stream, request);
        };
    }

    [Theory(Timeout = 30000)]
    [InlineData("session", "edit", false)]
    [InlineData("session", "edit", true)]
    [InlineData("session", "move", false)]
    [InlineData("session", "move", true)]
    [InlineData("desktop", "edit", false)]
    [InlineData("desktop", "edit", true)]
    [InlineData("desktop", "move", false)]
    [InlineData("desktop", "move", true)]
    [InlineData("external", "edit", false)]
    [InlineData("external", "edit", true)]
    [InlineData("external", "move", false)]
    [InlineData("external", "move", true)]
    public async Task QueueMutationRevisionIgnoresMetadataKeyOrderButRejectsChangedValues(string route, string action, bool changed)
    {
        var ct = TestContext.Current.CancellationToken;
        using var cases = await Cases(ct);
        var row = cases.RootElement.EnumerateArray().Single(value => Text(value, "route") == (route == "external" ? "desktop" : route) &&
            Text(value, "operation") == "mutate" && Text(value.GetProperty("config"), "name") == "edit");
        await using var peer = new NativeQueueCommandPeer(row, preferLoadedSession: route != "desktop") { ExternalOwner = route == "external" };
        if (peer.ExternalOwner)
        {
            var thread = NativeQueueCommandPeer.Node(peer.Native.Thread)!.AsObject();
            thread["status"]!["type"] = "notLoaded";
            peer.Native.Thread = NativeQueueCommandPeer.Element(thread);
        }
        var epoch = await peer.Start(ct);
        var item = peer.NativeRows[1]!.AsObject();
        var itemId = ((string?)item["id"])!;
        AlternateMetadataDuringQueueReads(peer, item, changed);
        var page = await peer.Queues.ReadAsync("chat", epoch, ct);
        Assert.Equal(route == "external", page.CanRestoreSavedNative);
        Assert.Equal(itemId, page.Items[1].Id);
        var mutation = new QueueMutationRequest(Guid.NewGuid().ToString(), action, page.Revision, itemId,
            Text: action == "edit" ? "Updated message" : null, Index: action == "move" ? 0 : null);
        var checkpoints = new QueueCheckpoints();

        if (changed)
        {
            var fault = await Assert.ThrowsAsync<ApiFault>(() => peer.Queues.MutateAsync("chat", mutation, peer.Authority(epoch), checkpoints, ct));
            Assert.Equal("queue_conflict", fault.Code);
            Assert.Equal(route == "session" ? new[] { "thread/resume" } : Array.Empty<string>(), peer.Writes.Select(NativeQueueCommandPeer.Element).Select(write => Text(write, "method")));
            Assert.Equal(2, peer.NativeRows.Count);
            Assert.Empty(checkpoints.Trace);
            Assert.Empty(peer.PendingRows);
        }
        else
        {
            Assert.True(await peer.Queues.MutateAsync("chat", mutation, peer.Authority(epoch), checkpoints, ct));
            var writes = peer.Writes.Select(NativeQueueCommandPeer.Element).ToArray();
            if (route == "desktop")
            {
                Assert.Equal(new[] { "claim", "set" }, writes.Select(write => Text(write, "method")));
                var staged = Assert.Single(peer.PendingRows.OfType<JsonObject>());
                var position = staged["submission"]!["editPosition"]!;
                Assert.Equal(itemId, (string?)position["messageId"]);
                var submission = position["serverSubmission"]!;
                var metadata = submission["responsesapiClientMetadata"]!;
                Assert.Equal("synthetic-client", (string?)metadata["client"]);
                Assert.Equal("original-trace", (string?)metadata["trace"]);
                Assert.Equal(action == "edit" ? mutation.Text : "Second", (string?)submission["input"]![0]!["text"]);
                Assert.Equal(action == "move" ? "native-0" : null, (string?)position["nextMessageId"]);
            }
            else
            {
                var method = action == "edit" ? "thread/queue/update" : "thread/queue/reorder";
                Assert.Equal(route == "session" ? new[] { "thread/resume", method } : new[] { method }, writes.Select(write => Text(write, "method")));
                var parameters = writes[^1].GetProperty("params");
                if (action == "edit")
                {
                    Assert.Equal(itemId, Text(parameters, "queuedSubmissionId"));
                    Assert.Equal(mutation.Text, Text(parameters.GetProperty("input")[0], "text"));
                    Assert.False(parameters.TryGetProperty("responsesapiClientMetadata", out _));
                }
                else Assert.Equal(new[] { itemId, "native-0" }, parameters.GetProperty("queuedSubmissionIds").EnumerateArray().Select(value => value.GetString()));
            }
        }
        Assert.True(peer.Native.Requests.Count(request => Text(request, "method") == "thread/queue/list") >= 2);
    }

    [Theory(Timeout = 30000)]
    [InlineData("session", "edit")]
    [InlineData("session", "move")]
    [InlineData("session", "remove")]
    [InlineData("desktop", "edit")]
    [InlineData("desktop", "move")]
    [InlineData("desktop", "remove")]
    [InlineData("external", "edit")]
    [InlineData("external", "move")]
    [InlineData("external", "remove")]
    public async Task QueueMutationRejectsChangesDuringAdmissionBeforeDispatch(string route, string action)
    {
        var ct = TestContext.Current.CancellationToken;
        using var cases = await Cases(ct);
        var row = cases.RootElement.EnumerateArray().Single(value => Text(value, "route") == (route == "external" ? "desktop" : route) &&
            Text(value, "operation") == "mutate" && Text(value.GetProperty("config"), "name") == "edit");
        await using var peer = new NativeQueueCommandPeer(row, preferLoadedSession: route != "desktop") { ExternalOwner = route == "external" };
        if (peer.ExternalOwner)
        {
            var thread = NativeQueueCommandPeer.Node(peer.Native.Thread)!.AsObject(); thread["status"]!["type"] = "notLoaded";
            peer.Native.Thread = NativeQueueCommandPeer.Element(thread);
        }
        var epoch = await peer.Start(ct);
        var page = await peer.Queues.ReadAsync("chat", epoch, ct);
        var input = new QueueMutationRequest(Guid.NewGuid().ToString(), action, page.Revision, "native-1",
            Text: action == "edit" ? "Edit from Mobile" : null, Index: action == "move" ? 0 : null);
        var read = false;
        var changed = false;
        var send = peer.Native.ExtraSend!;
        peer.Native.ExtraSend = (stream, request) =>
        {
            if (Text(request, "method") == "thread/queue/list") read = true;
            send(stream, request);
        };
        var originalAuthority = peer.Authority(epoch);
        var authority = originalAuthority with { Admit = async () =>
        {
            await originalAuthority.Admit();
            if (read && !changed)
            {
                changed = true;
                peer.NativeRows[1]!["input"]![0]!["text"] = "Changed in Desktop during admission";
            }
        } };
        await using var claims = new QueueClaims(new ClaimDocuments(), peer.Native.Clock);
        var fault = await Assert.ThrowsAsync<ApiFault>(() => claims.ExecuteAsync("device", "chat", input.OperationId, hooks =>
            peer.Queues.MutateAsync("chat", input, authority, hooks, ct), sourceEpoch: epoch, ct: ct));
        Assert.True(changed);
        Assert.Equal("queue_conflict", fault.Code);
        Assert.Equal(route == "session" ? new[] { "thread/resume" } : Array.Empty<string>(), peer.Writes.Select(NativeQueueCommandPeer.Element).Select(write => Text(write, "method")));
        Assert.Equal(2, peer.NativeRows.Count);
        Assert.Equal("Changed in Desktop during admission", (string?)peer.NativeRows[1]!["input"]![0]!["text"]);
        Assert.Empty(peer.PendingRows);
        Assert.Empty(await claims.PageAsync("device", "chat", epoch, ct));
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedSessionEnqueueOnlyWritesExplicitSettingsWhenDesktopChangesThemDuringQueueRead(bool explicitSelection)
    {
        var ct = TestContext.Current.CancellationToken;
        using var cases = await Cases(ct);
        var row = cases.RootElement.EnumerateArray().Single(value => Text(value, "route") == "session" && Text(value, "operation") == "enqueue" &&
            Text(value.GetProperty("config"), "name") == "active");
        await using var peer = new NativeQueueCommandPeer(row, preferLoadedSession: true);
        var epoch = await peer.Start(ct);
        var input = new MessageRequest(Guid.NewGuid().ToString(), "Synthetic queued message", explicitSelection ? "model-a" : null, explicitSelection ? "low" : null, [], []);
        var send = peer.Native.ExtraSend!;
        var settingsChanged = false;
        peer.Native.ExtraSend = (stream, request) =>
        {
            if (!settingsChanged && Text(request, "method") == "thread/queue/list")
            {
                settingsChanged = true;
                stream.Feed(JsonSerializer.Serialize(new
                {
                    method = "thread/settings/updated", @params = new { threadId = "chat", threadSettings = new { model = "model-b", effort = "high", serviceTier = "priority" } }
                }));
            }
            send(stream, request);
        };

        Assert.Equal(CommandAction.Queue, await peer.Queues.EnqueueAsync("chat", input, [], peer.Authority(epoch), ct));
        Assert.True(settingsChanged);
        var writes = peer.Writes.Select(NativeQueueCommandPeer.Element).ToArray();
        if (explicitSelection)
        {
            var settings = Assert.Single(writes, write => Text(write, "method") == "thread/settings/update").GetProperty("params");
            Assert.Equal(input.Model, Text(settings, "model"));
            Assert.Equal(input.Effort, Text(settings, "effort"));
        }
        else Assert.DoesNotContain(writes, write => Text(write, "method") == "thread/settings/update");
        var add = Assert.Single(writes, write => Text(write, "method") == "thread/queue/add").GetProperty("params");
        Assert.Equal("chat", Text(add, "threadId"));
        Assert.Equal(input.OperationId, Text(add, "clientUserMessageId"));
        Assert.Collection(add.GetProperty("input").EnumerateArray(), part =>
        {
            Assert.Equal("text", Text(part, "type"));
            Assert.Equal(input.Text, Text(part, "text"));
        });
        Assert.Equal(3, add.EnumerateObject().Count());
    }

    [Theory]
    [InlineData("desktop")]
    [InlineData("session")]
    public async Task QueuedModelChangeDowngradesUltraSpeedToFastWhenRequired(string route)
    {
        var ct = TestContext.Current.CancellationToken;
        using var cases = await Cases(ct);
        var fixture = cases.RootElement.EnumerateArray().Single(value => Text(value, "route") == route && Text(value, "operation") == "enqueue" &&
            Text(value.GetProperty("config"), "name") == "selection");
        var row = NativeQueueCommandPeer.Node(fixture)!.AsObject();
        row["resume"]!["serviceTier"] = "ultrafast";
        row["models"]!["data"]![1]!["serviceTiers"] = new JsonArray(new JsonObject { ["id"] = "priority" });
        await using var peer = new NativeQueueCommandPeer(NativeQueueCommandPeer.Element(row));
        peer.Settings["serviceTier"] = "ultrafast";
        var epoch = await peer.Start(ct);
        var request = fixture.GetProperty("input").Deserialize<MessageRequest>(ApiJson.Wire)!;
        await peer.Queues.EnqueueAsync("chat", request, [], peer.Authority(epoch), ct);

        var writes = peer.Writes.Select(NativeQueueCommandPeer.Element).ToArray();
        var settings = Assert.Single(writes, write => Text(write, "method") == (route == "desktop" ? "composer" : "thread/settings/update"))
            .GetProperty(route == "desktop" ? "settings" : "params");
        Assert.Equal("model-b", Text(settings, "model"));
        Assert.Equal("high", Text(settings, "effort"));
        Assert.Equal("priority", Text(settings, "serviceTier"));
        if (route == "desktop")
            Assert.Equal("priority", Text(peer.PendingRows.OfType<JsonObject>().Last()["submissionOptions"] is { } options ? NativeQueueCommandPeer.Element(options) : default, "serviceTier"));
    }

    [Fact(Timeout = 30000)]
    public async Task IdleSendNowClaimsTheSelectedNonHeadRowBeforeStartingItsOriginalInput()
    {
        var ct = TestContext.Current.CancellationToken;
        using var cases = await Cases(ct);
        var row = SendNowCase(cases.RootElement, "idle");
        await using var peer = new NativeQueueCommandPeer(row);
        var epoch = await peer.Start(ct);
        await using var claims = new QueueClaims(new ClaimDocuments(), peer.Native.Clock);
        await claims.ExecuteAsync("device", "chat", "operation", hooks =>
            peer.Queues.SendNowAsync("chat", "native-1", peer.CurrentQueueRevision(), peer.Authority(epoch), hooks, ct), sourceEpoch: epoch, ct: ct);

        var writes = peer.Writes.Select(NativeQueueCommandPeer.Element).ToArray();
        Assert.Equal(new[] { "thread/resume", "thread/queue/delete", "thread/resume", "turn/start" },
            writes.Select(write => Text(write, "method")));
        Assert.Equal("native-1", Text(writes[1].GetProperty("params"), "queuedSubmissionId"));
        var queued = row.GetProperty("initialSource").GetProperty("data")[1];
        var sent = writes[3].GetProperty("params");
        Same(queued.GetProperty("input"), sent.GetProperty("input"), "original input");
        Assert.Equal(Text(queued, "clientUserMessageId"), Text(sent, "clientUserMessageId"));
        Assert.Equal("native-0", (string?)Assert.Single(peer.NativeRows)!["id"]);
        Assert.Empty(await claims.PageAsync("device", "chat", epoch, ct));
        Assert.Equal("accepted", Assert.Single(await claims.ResolutionsAsync("device", "chat", epoch, ct)).Outcome);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendNowIgnoresMetadataKeyOrderButRejectsChangedValuesBeforeRemoval(bool changed)
    {
        var ct = TestContext.Current.CancellationToken;
        using var cases = await Cases(ct);
        var row = SendNowCase(cases.RootElement, "active");
        await using var peer = new NativeQueueCommandPeer(row, preferLoadedSession: true);
        var epoch = await peer.Start(ct);
        var item = peer.NativeRows[1]!.AsObject();
        var itemId = ((string?)item["id"])!;
        AlternateMetadataDuringQueueReads(peer, item, changed);
        await using var claims = new QueueClaims(new ClaimDocuments(), peer.Native.Clock);
        if (changed)
        {
            var fault = await Assert.ThrowsAsync<ApiFault>(() => claims.ExecuteAsync("device", "chat", "operation", hooks =>
                peer.Queues.SendNowAsync("chat", itemId, peer.CurrentQueueRevision(), peer.Authority(epoch), hooks, ct), sourceEpoch: epoch, ct: ct));
            Assert.Equal("queue_conflict", fault.Code);
            Assert.Equal("thread/resume", Text(NativeQueueCommandPeer.Element(Assert.Single(peer.Writes)), "method"));
            Assert.Equal(2, peer.NativeRows.Count);
        }
        else
        {
            await claims.ExecuteAsync("device", "chat", "operation", hooks =>
                peer.Queues.SendNowAsync("chat", itemId, peer.CurrentQueueRevision(), peer.Authority(epoch), hooks, ct), sourceEpoch: epoch, ct: ct);
            var writes = peer.Writes.Select(NativeQueueCommandPeer.Element).ToArray();
            Assert.Equal(new[] { "thread/resume", "thread/queue/delete", "thread/resume", "turn/steer" }, writes.Select(write => Text(write, "method")));
            Assert.Equal(itemId, Text(writes[1].GetProperty("params"), "queuedSubmissionId"));
            var delivered = writes[^1].GetProperty("params");
            var original = row.GetProperty("initialSource").GetProperty("data")[1];
            Same(original.GetProperty("input"), delivered.GetProperty("input"), "original input");
            Assert.Equal(Text(original, "clientUserMessageId"), Text(delivered, "clientUserMessageId"));
            Assert.Equal("native-0", (string?)Assert.Single(peer.NativeRows)!["id"]);
            Assert.Equal("accepted", Assert.Single(await claims.ResolutionsAsync("device", "chat", epoch, ct)).Outcome);
        }
        Assert.Empty(await claims.PageAsync("device", "chat", epoch, ct));
    }

    [Theory(Timeout = 30000)]
    [InlineData("acknowledged", true)]
    [InlineData("reordered", true)]
    [InlineData("changed", false)]
    public async Task NativeSessionRecoveryPreservesAttributionAndOnlyAcceptsAnExactUnconfirmedAppend(string response, bool accepted)
    {
        var ct = TestContext.Current.CancellationToken;
        using var cases = await Cases(ct);
        var row = cases.RootElement.EnumerateArray().Single(value => Text(value, "route") == "session" && Text(value, "operation") == "recover" &&
            Text(value.GetProperty("config"), "name") == "queue");
        await using var peer = new NativeQueueCommandPeer(row, preferLoadedSession: true);
        var epoch = await peer.Start(ct);
        var recoveryId = Guid.NewGuid().ToString();
        var original = NativeQueueCommandPeer.Element(new
        {
            id = "saved-row", clientUserMessageId = "original-client", recoveryClientId = recoveryId,
            input = new[] { new { type = "text", text = "Exact saved input", text_elements = Array.Empty<object>() } },
            responsesapiClientMetadata = new { client = "synthetic-client", trace = "original-trace" }
        });
        var send = peer.Native.ExtraSend!;
        peer.Native.ExtraSend = (stream, request) =>
        {
            if (Text(request, "method") != "thread/queue/add") { send(stream, request); return; }
            var parameters = request.GetProperty("params");
            Assert.Equal(recoveryId, Text(parameters, "clientUserMessageId"));
            Same(original.GetProperty("input"), parameters.GetProperty("input"), "saved input");
            Same(original.GetProperty("responsesapiClientMetadata"), parameters.GetProperty("responsesapiClientMetadata"), "saved attribution");
            var stored = NativeQueueCommandPeer.Node(parameters)!.AsObject();
            stored.Remove("threadId"); stored["id"] = "restored";
            stored["responsesapiClientMetadata"] = new JsonObject { ["trace"] = response == "changed" ? "different-trace" : "original-trace", ["client"] = "synthetic-client" };
            peer.NativeRows.Add(stored);
            stream.Reply(request, response == "acknowledged" ? (object)new { queuedSubmission = new { id = "restored", clientUserMessageId = recoveryId } } : new { });
        };

        if (accepted) Assert.True(await peer.Queues.RecoverAsync("chat", original, false, peer.Authority(epoch), ct));
        else
        {
            var failure = await Assert.ThrowsAsync<ApiFault>(() => peer.Queues.RecoverAsync("chat", original, false, peer.Authority(epoch), ct));
            Assert.Equal("command_outcome_unknown", failure.Code);
        }
        Assert.Single(peer.Native.Requests, request => Text(request, "method") == "thread/queue/add");
        Assert.Single(peer.NativeRows.OfType<JsonObject>(), item => (string?)item["clientUserMessageId"] == recoveryId);
    }

    [Fact(Timeout = 30000)]
    public async Task QueueChangeBeforeRemovalLeavesTheWaitingRowWithoutASavedDuplicate()
    {
        var ct = TestContext.Current.CancellationToken;
        using var cases = await Cases(ct);
        await using var peer = new NativeQueueCommandPeer(SendNowCase(cases.RootElement, "changed-before-delete"));
        var epoch = await peer.Start(ct);
        await using var claims = new QueueClaims(new ClaimDocuments(), peer.Native.Clock);

        var fault = await Assert.ThrowsAsync<ApiFault>(() => claims.ExecuteAsync("device", "chat", "operation",
            hooks => peer.Queues.SendNowAsync("chat", "native-0", peer.CurrentQueueRevision(), peer.Authority(epoch), hooks, ct), sourceEpoch: epoch, ct: ct));

        Assert.Equal("queue_conflict", fault.Code);
        Assert.Equal("thread/resume", Text(NativeQueueCommandPeer.Element(Assert.Single(peer.Writes)), "method"));
        Assert.Equal(2, peer.NativeRows.Count);
        Assert.Empty(await claims.PageAsync("device", "chat", epoch, ct));
    }

    [Theory(Timeout = 30000)]
    [InlineData("active", "turnChangedAfterDelete", null, "queue_conflict")]
    [InlineData("active", "phaseChangedAfterDelete", null, "queue_conflict")]
    [InlineData("idle", "phaseChangedAfterDelete", null, "queue_conflict")]
    [InlineData("active", null, "no active turn to steer", "queue_conflict")]
    [InlineData("active", null, "expected active turn id `turn` but found `replacement-turn`", "queue_conflict")]
    [InlineData("active", null, "expected active turn id `unrelated` but found `replacement-turn`", "command_rejected")]
    public async Task SendNowKeepsTheOriginalWhenTheTurnChangesAfterTheQueueClaim(string phase, string? change, string? lateRefusal, string expectedError)
    {
        var ct = TestContext.Current.CancellationToken;
        using var cases = await Cases(ct);
        var fixture = NativeQueueCommandPeer.Node(SendNowCase(cases.RootElement, phase))!.AsObject();
        if (change is not null) fixture["config"]![change] = true;
        if (lateRefusal is not null) fixture["config"]!["steerRefusal"] = lateRefusal;
        var row = NativeQueueCommandPeer.Element(fixture);
        await using var peer = new NativeQueueCommandPeer(row);
        var epoch = await peer.Start(ct);
        var documents = new ClaimDocuments();
        await using var claims = new QueueClaims(documents, peer.Native.Clock);

        var fault = await Assert.ThrowsAsync<ApiFault>(() => claims.ExecuteAsync("device", "chat", "operation",
            hooks => peer.Queues.SendNowAsync("chat", "native-0", peer.CurrentQueueRevision(), peer.Authority(epoch), hooks, ct), sourceEpoch: epoch, ct: ct));

        Assert.Equal(expectedError, fault.Code);
        var expectedWrites = new List<string> { "thread/resume", "thread/queue/delete", "thread/resume" };
        if (lateRefusal is not null) expectedWrites.Add("turn/steer");
        Assert.Equal(expectedWrites, peer.Writes.Select(NativeQueueCommandPeer.Element).Select(write => Text(write, "method")));
        var saved = Assert.Single(await claims.PageAsync("device", "chat", epoch, ct));
        Assert.Equal("queued", saved.State);
        Assert.True(saved.CanSendNow);
        using var state = JsonDocument.Parse(documents.Bytes!);
        var original = state.RootElement.GetProperty("rows").EnumerateObject().Single().Value.GetProperty("native");
        Same(row.GetProperty("initialSource").GetProperty("data")[0], original, "turn conflict retains exact original");
    }

    [Fact(Timeout = 30000)]
    public async Task UnconfirmedNativeQueueDeletionRetainsTheReservedOriginalInsteadOfDiscardingItAsConsumed()
    {
        var ct = TestContext.Current.CancellationToken; using var cases = await Cases(ct); var row = cases.RootElement.EnumerateArray().Single(value => Text(value, "route") == "session" && Text(value, "operation") == "sendNow" && Text(value.GetProperty("config"), "name") == "delete-ack-missing");
        await using var peer = new NativeQueueCommandPeer(row); var epoch = await peer.Start(ct); var documents = new ClaimDocuments(); await using var claims = new QueueClaims(documents, peer.Native.Clock);
        var fault = await Assert.ThrowsAsync<ApiFault>(() => claims.ExecuteAsync("device", "chat", "operation", hooks => peer.Queues.SendNowAsync("chat", "native-0", peer.CurrentQueueRevision(), peer.Authority(epoch), hooks, ct), sourceEpoch: epoch, ct: ct));
        Assert.Equal("command_outcome_unknown", fault.Code); var page = await claims.PageAsync("device", "chat", epoch, ct); var saved = Assert.Single(page); Assert.Equal("uncertain", saved.State);
        Assert.Single(peer.NativeRows); Assert.Equal("native-1", peer.NativeRows[0]!["id"]!.GetValue<string>());
        Assert.DoesNotContain(peer.Writes, write => NativeQueueCommandPeer.Element(write).GetProperty("method").GetString() is "turn/start" or "turn/steer");
        using var state = JsonDocument.Parse(documents.Bytes!); var original = state.RootElement.GetProperty("rows").EnumerateObject().Single().Value.GetProperty("native");
        Same(row.GetProperty("initialSource").GetProperty("data")[0], original, "reserved original retains text, file, image and private fields");
    }
    [Fact(Timeout = 30000)]
    public async Task AggregateDesktopImageAndPendingContextBudgetsRefuseBeforeReadingAnyImageBytes()
    {
        var ct = TestContext.Current.CancellationToken; using var cases = await Cases(ct); var row = cases.RootElement.EnumerateArray().Single(value => Text(value, "route") == "desktop" && Text(value, "operation") == "enqueue" && Text(value.GetProperty("config"), "name") == "active");
        foreach (var existing in new[] { false, true })
        {
            await using var peer = new NativeQueueCommandPeer(row); var epoch = await peer.Start(ct);
            if (existing)
            {
                var pending = NativeQueueCommandPeer.Node(row.GetProperty("original").GetProperty("desktopRestore").GetProperty("message"))!.AsObject();
                pending["context"]!["imageAttachments"]![0]!["src"] = "data:image/png;base64," + new string('A', 10 * 1024 * 1024); peer.PendingRows.Add(pending);
            }
            peer.ReadImage = (_, _) => throw new InvalidOperationException("The complete context budget must refuse before any image bytes are read.");
            var uploads = Enumerable.Range(0, existing ? 1 : 8).Select(index => new CodexMobile.Core.Attachments.ResolvedUpload(new("image-" + index, "image.png", "image/png", (existing ? 2 : 8) * 1024 * 1024, 0), "C:\\synthetic\\image-" + index)).ToArray();
            var input = row.GetProperty("input").Deserialize<MessageRequest>(ApiJson.Wire)!;
            var fault = await Assert.ThrowsAsync<ApiFault>(() => peer.Queues.EnqueueAsync("chat", input, uploads, peer.Authority(epoch), ct)); Assert.Equal(409, fault.Status); Assert.Equal("queue_full", fault.Code);
            Assert.Equal(0, peer.ImageReads); Assert.Empty(peer.Writes);
        }
    }
    [Fact(Timeout = 30000)]
    public async Task ConcurrentDesktopEnqueuesKeepBothMessagesAndDoNotBlockReadonlyQueueViews()
    {
        var ct = TestContext.Current.CancellationToken; using var cases = await Cases(ct); var row = cases.RootElement.EnumerateArray().Single(value => Text(value, "route") == "desktop" && Text(value, "operation") == "enqueue" && Text(value.GetProperty("config"), "name") == "active");
        await using var peer = new NativeQueueCommandPeer(row); var epoch = await peer.Start(ct); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0; peer.BeforeSet = async (_, _) => { if (Interlocked.Increment(ref calls) == 1) { entered.SetResult(); await release.Task.WaitAsync(ct); } };
        var input = row.GetProperty("input").Deserialize<MessageRequest>(ApiJson.Wire)!;
        try
        {
            var first = peer.Queues.EnqueueAsync("chat", input with { OperationId = "first" }, [], peer.Authority(epoch), ct); await entered.Task.WaitAsync(ct);
            var second = peer.Queues.EnqueueAsync("chat", input with { OperationId = "second" }, [], peer.Authority(epoch), ct);
            Assert.Equal(1, peer.Queues.WaitingMutations("chat")); Assert.False(second.IsCompleted); Assert.Equal(1, calls);
            var view = await peer.Queues.ReadAsync("chat", epoch, ct); Assert.Equal(2, view.Items.Length); Assert.False(first.IsCompleted);
            release.SetResult(); await Task.WhenAll(first, second);
            Assert.Equal(new[] { "first", "second" }, peer.PendingRows.Select(item => item!["id"]!.GetValue<string>())); Assert.Equal(0, peer.Queues.ActiveMutations);
            Assert.Equal(2, calls); var final = NativeQueueCommandPeer.Element(peer.Writes.Last()); Assert.Equal(2, final.GetProperty("messages").GetArrayLength());
        }
        finally { release.TrySetResult(); }
    }

    [Fact(Timeout = 30000)]
    public async Task SendNowChecksTheCapturedRevisionAfterWaitingForThePreviousQueueWrite()
    {
        var ct = TestContext.Current.CancellationToken;
        using var cases = await Cases(ct);
        var row = cases.RootElement.EnumerateArray().Single(value => Text(value, "route") == "desktop" && Text(value, "operation") == "enqueue" &&
            Text(value.GetProperty("config"), "name") == "active");
        await using var peer = new NativeQueueCommandPeer(row);
        var epoch = await peer.Start(ct);
        var page = await peer.Queues.ReadAsync("chat", epoch, ct);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.BeforeSet = async (_, _) => { entered.TrySetResult(); await release.Task.WaitAsync(ct); };
        var input = new MessageRequest(Guid.NewGuid().ToString(), "Another waiting message", null, null, [], []);
        var checkpoints = new QueueCheckpoints();
        try
        {
            var enqueue = peer.Queues.EnqueueAsync("chat", input, [], peer.Authority(epoch), ct);
            await entered.Task.WaitAsync(ct);
            var sending = peer.Queues.SendNowAsync("chat", "native-1", page.Revision, peer.Authority(epoch), checkpoints, ct);
            Assert.Equal(1, peer.Queues.WaitingMutations("chat"));
            release.TrySetResult();
            Assert.Equal(CommandAction.Queue, await enqueue);
            var failure = await Assert.ThrowsAsync<ApiFault>(() => sending);
            Assert.Equal("queue_conflict", failure.Code);
            Assert.Equal("set", Text(NativeQueueCommandPeer.Element(Assert.Single(peer.Writes)), "method"));
            Assert.Empty(checkpoints.Trace);
            Assert.Equal(2, peer.NativeRows.Count);
            Assert.Equal(input.OperationId, (string?)Assert.Single(peer.PendingRows)!["id"]);
        }
        finally { release.TrySetResult(); }
    }

    [Fact(Timeout = 30000)]
    public async Task NativeQueueShutdownCancelsWaitingWritersDrainsUncooperativePreparationAndRefusesLateDispatch()
    {
        var ct = TestContext.Current.CancellationToken; using var cases = await Cases(ct); var row = cases.RootElement.EnumerateArray().Single(value => Text(value, "route") == "desktop" && Text(value, "operation") == "enqueue" && Text(value.GetProperty("config"), "name") == "active");
        await using var peer = new NativeQueueCommandPeer(row); var epoch = await peer.Start(ct); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.BeforeSet = async (_, _) => { entered.SetResult(); await release.Task; }; var input = row.GetProperty("input").Deserialize<MessageRequest>(ApiJson.Wire)!;
        try
        {
            var first = peer.Queues.EnqueueAsync("chat", input, [], peer.Authority(epoch), ct); await entered.Task.WaitAsync(ct);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct); var waiting = peer.Queues.EnqueueAsync("chat", input with { OperationId = "waiting" }, [], peer.Authority(epoch), cancel.Token); Assert.Equal(1, peer.Queues.WaitingMutations("chat"));
            cancel.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
            var closing = peer.Queues.DisposeAsync().AsTask(); Assert.False(closing.IsCompleted); Assert.False(first.IsCompleted);
            // Closed admission is visible synchronously; it does not depend on
            // when the asynchronous cancellation/drain worker gets scheduled.
            Assert.Equal("source_changed", Assert.Throws<ApiFault>(() => peer.SetVerify!()).Code);
            await Assert.ThrowsAsync<ApiFault>(() => peer.Queues.EnqueueAsync("chat", input with { OperationId = "late" }, [], peer.Authority(epoch), ct));
            release.SetResult(); var refused = await Assert.ThrowsAsync<ApiFault>(() => first); Assert.Equal("source_changed", refused.Code); await closing; await peer.Queues.DisposeAsync();
            Assert.Empty(peer.Writes); Assert.Empty(peer.PendingRows); Assert.Equal(0, peer.Queues.ActiveMutations);
        }
        finally { release.TrySetResult(); }
    }
    [Fact(Timeout = 30000)]
    public async Task QueueShutdownAlsoFencesTheDelegatedIdleMessageWriterBeforeAsyncCancellationRuns()
    {
        var ct = TestContext.Current.CancellationToken; using var cases = await Cases(ct); var row = cases.RootElement.EnumerateArray().Single(value => Text(value, "route") == "desktop" && Text(value, "operation") == "enqueue" && Text(value.GetProperty("config"), "name") == "empty-idle");
        await using var peer = new NativeQueueCommandPeer(row); var epoch = await peer.Start(ct); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        peer.BeforeStart = async _ => { entered.SetResult(); await release.Task; }; var input = row.GetProperty("input").Deserialize<MessageRequest>(ApiJson.Wire)!;
        try
        {
            var sending = peer.Queues.EnqueueAsync("chat", input, [], peer.Authority(epoch), ct); await entered.Task.WaitAsync(ct);
            var closing = peer.Queues.DisposeAsync().AsTask(); Assert.False(closing.IsCompleted);
            Assert.Equal("source_changed", Assert.Throws<ApiFault>(() => peer.StartVerify!()).Code);
            release.SetResult(); var refused = await Assert.ThrowsAsync<ApiFault>(() => sending); Assert.Equal("source_changed", refused.Code); await closing; Assert.Empty(peer.Writes);
        }
        finally { release.TrySetResult(); }
    }
}
