using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using Xunit;

namespace CodexMobile.Tests;

public sealed class DesktopOwnerCommandsTests
{
    [Fact(Timeout = 30000)]
    public async Task OwnerCommandsMatchTheActualLegacyFacadeThroughTheFramedClient()
    {
        var fixtures = Environment.GetEnvironmentVariable("CODEX_MOBILE_RECEIPT_FIXTURES") ?? throw new InvalidOperationException("Run server-test for the real owner facade oracle.");
        var ct = TestContext.Current.CancellationToken;
        var data = JsonNode.Parse(await File.ReadAllBytesAsync(Path.Combine(fixtures, "owner-cases.json"), ct))!.AsObject();
        var rows = data["rows"]!.AsArray(); Assert.True(rows.Count >= 40);
        foreach (var row in rows)
        {
            await using var peer = await DesktopPeerFixture.CreateAsync(); await peer.TrackAsync();
            var owner = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
            var request = row!["request"]!;
            var operation = InvokeAsync(peer, owner, row["kind"]!.GetValue<string>(), row["input"]!.AsObject(), data["rich"]!.AsObject(), ct);
            var sent = await peer.Operations.Reader.ReadAsync(ct);
            foreach (var field in new[] { "method", "params", "version", "timeoutMs" }) Assert.True(JsonNode.DeepEquals(request[field], sent[field]), $"{row["name"]}: {field}");
            Assert.Equal("owner", sent["targetClientId"]!.GetValue<string>());
            if (row["transport"]!.GetValue<bool>()) peer.Stream.Disconnect();
            else
            {
                var reply = new JsonObject { ["type"] = "response", ["requestId"] = sent["requestId"]!.DeepClone() };
                foreach (var pair in row["reply"]!.AsObject()) reply[pair.Key] = pair.Value?.DeepClone();
                peer.Stream.Feed(Encoding.UTF8.GetString(NativeJson.Serialize(reply)));
            }
            var expectedError = row["error"];
            // Legacy classifies any absent/non-boolean queue applied flag as a
            // known conflict. A malformed ACK cannot prove non-application.
            var saferUnknown = row["name"]!.GetValue<string>() == "queueSettings-malformed";
            if (expectedError is not null)
            {
                var error = await Assert.ThrowsAsync<ApiFault>(() => operation);
                Assert.Equal(saferUnknown ? "command_outcome_unknown" : expectedError["code"]!.GetValue<string>(), error.Code);
                Assert.Equal(saferUnknown ? 504 : expectedError["status"]!.GetValue<int>(), error.Status);
                if (expectedError["diagnostic"] is not null) Assert.Equal(expectedError["diagnostic"]!.GetValue<string>(), error.OwnerDiagnostic);
            }
            else Assert.True(JsonNode.DeepEquals(row["expected"], await operation), row["name"]!.GetValue<string>());
            Assert.False(peer.Operations.Reader.TryRead(out _));
            Assert.Equal(1, peer.Stream.Methods.Count(method => method == request["method"]!.GetValue<string>()));
        }
    }

    private static async Task<JsonNode?> InvokeAsync(DesktopPeerFixture peer, DesktopOwnerObservation owner, string kind, JsonObject input, JsonObject rich, CancellationToken ct)
    {
        var parameters = JsonNode.Parse("{\"conversationId\":\"fixture\",\"expectedTurnId\":\"turn\",\"input\":[{\"type\":\"text\",\"text\":\"Synthetic\"}]}")!.AsObject();
        if (kind == "start") await peer.Commands.StartTurnAsync(owner, parameters, ct);
        else if (kind == "stop") await peer.Commands.InterruptTurnAsync(owner, parameters, ct);
        else if (kind == "mcp") await peer.Commands.ReplyMcpElicitationAsync(owner, new(owner.Owner, 1, [], "waiting", true, () => true), JsonValue.Create(42)!, new() { ["action"] = "decline", ["content"] = null, ["_meta"] = null }, ct);
        else if (kind == "queueSettings") await peer.Commands.UpdateQueueSettingsAsync(owner, new() { ["model"] = "next", ["effort"] = "high" }, "low", ct);
        else if (kind == "composer")
        {
            var settings = new JsonObject { ["model"] = "next", ["effort"] = "high" };
            foreach (var pair in input) settings[pair.Key] = pair.Value?.DeepClone();
            await peer.Commands.UpdateComposerSettingsAsync(owner, settings, "model", "low", ct);
        }
        else if (kind == "claim") return await peer.Commands.ClaimQueuedAsync(owner, "queued", ct);
        else if (kind == "set") await peer.Commands.SetQueuedAsync(owner, new JsonArray(rich["message"]!.DeepClone()), ["discarded"], ct);
        else await peer.Commands.SteerClaimedAsync(owner, rich, ct);
        return null;
    }

    [Fact(Timeout = 30000)]
    public async Task MCPConsentAdmissionRejectsAnInvalidatedSnapshotBeforeDispatch()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        var owner = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct); var pending = await peer.Subscriptions.PendingInputsAsync("fixture", false, ct);
        peer.EmitSnapshot(); await peer.Changes.Reader.ReadAsync(ct); Assert.False(pending.IsCurrent);
        var failure = await Assert.ThrowsAsync<ApiFault>(() => peer.Commands.ReplyMcpElicitationAsync(owner, pending, JsonValue.Create(42)!, new() { ["action"] = "accept" }, ct));
        Assert.Equal("source_changed", failure.Code); Assert.False(peer.Operations.Reader.TryRead(out _));
        Assert.DoesNotContain("thread-follower-submit-mcp-server-elicitation-response", peer.Stream.Methods);
    }
    [Fact(Timeout = 30000)]
    public async Task InterruptAcknowledgementUsesTheSentInputAfterCallerMutation()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        var owner = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct); var input = new JsonObject { ["expectedTurnId"] = "turn" };
        var stopping = peer.Commands.InterruptTurnAsync(owner, input, ct); var sent = await peer.Operations.Reader.ReadAsync(ct);
        input["expectedTurnId"] = "caller-changed";
        peer.Stream.Reply(sent, new { ok = true, interruptedTurnId = "turn", goalPauseError = (object?)null }); await stopping;
        stopping = peer.Commands.InterruptTurnAsync(owner, new() { ["expectedTurnId"] = "turn" }, ct); sent = await peer.Operations.Reader.ReadAsync(ct);
        peer.Stream.Reply(sent, new { ok = true, interruptedTurnId = "other", goalPauseError = (object?)null });
        Assert.Equal("command_outcome_unknown", (await Assert.ThrowsAsync<ApiFault>(() => stopping)).Code);
    }
    [Fact(Timeout = 30000)]
    public async Task OwnerChangedWhileWaitingForTheFrameWriterPreventsMutationDispatch()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        var owner = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        peer.Stream.BlockBodyWrites = true; peer.Stream.BodyWriteRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var reading = peer.Client.RequestAsync(DesktopOperation.ReadModelSettings, new { conversationId = "fixture" }, owner.Owner, ct);
        await peer.Stream.BodyWriteStarted.Task.WaitAsync(ct);
        var sending = peer.Commands.StartTurnAsync(owner, new(), ct); Assert.False(sending.IsCompleted);
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); peer.Client.Broadcast += _ => observed.TrySetResult();
        peer.Owner = "new-owner"; peer.EmitSnapshot(); await observed.Task.WaitAsync(ct); Assert.False(owner.IsCurrent);
        peer.Stream.BodyWriteRelease.TrySetResult(); await reading;
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => sending)).Code);
        Assert.DoesNotContain("thread-follower-start-turn", peer.Stream.Methods);
        Assert.False(peer.Operations.Reader.TryRead(out _));
    }
    [Fact(Timeout = 30000)]
    public async Task CancelingAnUnadmittedSubscribeDoesNotInterruptAnUnrelatedOwnerMutation()
    {
        await using var peer = await DesktopPeerFixture.CreateAsync(); await peer.TrackAsync(); var ct = TestContext.Current.CancellationToken;
        var owner = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct); var stream = peer.Stream;
        stream.BlockBodyWrites = true; stream.BodyWriteRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var sending = peer.Commands.StartTurnAsync(owner, new(), ct); await stream.BodyWriteStarted.Task.WaitAsync(ct);
        using var detached = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var following = peer.Client.SetFollowingAsync("another-chat", owner.Owner, true, owner.Generation, detached.Token);
        Assert.False(following.IsCompleted); detached.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => following);
        Assert.True(peer.Client.Available); Assert.False(stream.Closed);
        stream.BodyWriteRelease.TrySetResult(); var sent = await peer.Operations.Reader.ReadAsync(ct);
        stream.Reply(sent, new { result = new { turn = new { id = "turn" } } }); await sending;
        Assert.DoesNotContain("thread-stream-following-changed", stream.Methods.SkipWhile(method => method != "thread-follower-start-turn").Skip(1));
    }

    [Fact]
    public void NativeAuthorityObservationsCannotEscapeThroughOrdinaryJsonOrDiagnosticStrings()
    {
        object[] privateValues = [new DesktopOwnerObservation("private-thread", "private-owner", new() { ["model"] = "private-model" }, "private-mode", "private-turn", 12, () => true),
            new DesktopPendingObservation("private-owner", 12, new JsonArray(new JsonObject { ["private"] = true }), "waiting", true, () => true),
            new DesktopStatusChange(new("private-thread", "Private title", 1, "idle", false, null), new() { ["private"] = true }, new() { ["private"] = true }, () => true)];
        foreach (var value in privateValues) { Assert.Equal("{}", JsonSerializer.Serialize(value)); Assert.DoesNotContain("private", value.ToString()!, StringComparison.OrdinalIgnoreCase); }
    }
}
