using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Observation;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativePersistentConfirmationTests
{
    private const string OperationId = "00000000-0000-4000-8000-000000000001";

    [Theory]
    [InlineData("\"always\"")]
    [InlineData("[\"always\"]")]
    [InlineData("[\"session\",\"always\"]")]
    [InlineData("[\"always\",\"session\"]")]
    public void AdvertisedPersistentConsentSurvivesPrivateStatusProjection(string persistence)
    {
        var request = Confirmation(persistence);
        request["params"]!["_meta"]!["privateAmbientMetadata"] = "private-value";
        request["params"]!["arguments"] = new JsonObject { ["private"] = "private-argument" };
        var summary = Snapshot(request);
        var projected = summary["requests"]![0]!.AsObject();
        var meta = projected["params"]!["_meta"]!.AsObject();

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(persistence), meta["persist"]));
        Assert.False(meta.ContainsKey("privateAmbientMetadata"));
        Assert.False(projected["params"]!.AsObject().ContainsKey("arguments"));
        Assert.Equal(["Allow once", "Allow always", "Decline"], Project(projected).Options);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("\"session\"")]
    [InlineData("\"Always\"")]
    [InlineData("\"future-scope\"")]
    [InlineData("true")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("[\"always\",\"always\"]")]
    [InlineData("[\"always\",\"future-scope\"]")]
    [InlineData("[\"always\",null]")]
    [InlineData("[\"always\",\"session\",\"future-scope\"]")]
    public void MissingOrUnsupportedPersistenceNeverOffersAnUnadvertisedGrant(string? persistence)
    {
        var request = Confirmation(persistence);
        Assert.Equal(["Allow once", "Decline"], Project(request).Options);
        Assert.Equal(["Allow once", "Decline"], Project(Snapshot(request)["requests"]![0]!.AsObject()).Options);
    }

    [Theory(Timeout = 30000)]
    [InlineData("\"always\"")]
    [InlineData("[\"session\",\"always\"]")]
    public async Task ExplicitPersistentChoiceReachesCurrentOwnerWithNativePersistenceMetadata(string persistence)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new AnswerPeer { Pending = new JsonArray(Confirmation(persistence)) };
        var authority = await peer.Start();
        var prompt = Project(peer.Pending[0]!.AsObject(), authority.Epoch);
        await peer.Answers.AnswerAsync("chat", new(OperationId, prompt.Id, prompt.TurnId, "Allow always"), authority, ct);

        var reply = Assert.Single(peer.Replies);
        Assert.Equal("owner", reply["owner"]!.GetValue<string>());
        Assert.Equal("chat", reply["id"]!.GetValue<string>());
        Assert.Equal(42, reply["requestId"]!.GetValue<int>());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("{\"action\":\"accept\",\"content\":{},\"_meta\":{\"persist\":\"always\"}}"), reply["response"]));
        Assert.Empty(peer.Sends);
        Assert.Equal(2, peer.PendingReads);
        Assert.True(peer.Admissions > 0);
        Assert.All(peer.Native.Requests, request => Assert.Contains(request.GetProperty("method").GetString(), new[] { "initialize", "initialized", "account/read", "thread/read" }));
    }

    [Theory(Timeout = 30000)]
    [InlineData("Allow once", "accept", "{}")]
    [InlineData("Decline", "decline", "null")]
    public async Task OrdinaryChoicesKeepTheirExistingNonPersistentOwnerEnvelope(string answer, string action, string content)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new AnswerPeer { Pending = new JsonArray(Confirmation("\"always\"")) };
        var authority = await peer.Start();
        var prompt = Project(peer.Pending[0]!.AsObject(), authority.Epoch);
        await peer.Answers.AnswerAsync("chat", new(OperationId, prompt.Id, prompt.TurnId, answer), authority, ct);

        var response = Assert.Single(peer.Replies)["response"]!.AsObject();
        Assert.Equal(action, response["action"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(content), response["content"]));
        Assert.True(response.ContainsKey("_meta"));
        Assert.Null(response["_meta"]);
        Assert.Empty(peer.Sends);
    }

    [Fact(Timeout = 30000)]
    public async Task PersistentResponseMetadataReachesTheDesktopOwnerThroughFramedIpc()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = await DesktopPeerFixture.CreateAsync();
        await peer.TrackAsync();
        var owner = await peer.Subscriptions.OwnerSettingsAsync("fixture", ct);
        var pending = await peer.Subscriptions.PendingInputsAsync("fixture", false, ct);
        var response = JsonNode.Parse("{\"action\":\"accept\",\"content\":{},\"_meta\":{\"persist\":\"always\"}}")!.AsObject();
        var replying = peer.Commands.ReplyMcpElicitationAsync(owner, pending, JsonValue.Create(42)!, response, ct);
        var sent = await peer.Operations.Reader.ReadAsync(ct);
        Assert.Equal("thread-follower-submit-mcp-server-elicitation-response", sent["method"]!.GetValue<string>());
        Assert.Equal("owner", sent["targetClientId"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(response, sent["params"]!["response"]));
        peer.Stream.Reply(sent, new { ok = true });
        await replying;
    }

    [Theory(Timeout = 30000)]
    [InlineData(null)]
    [InlineData("\"session\"")]
    [InlineData("[\"always\",\"future-scope\"]")]
    public async Task AnUnofferedPersistentChoiceIsRefusedBeforeOwnerDispatch(string? persistence)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new AnswerPeer { Pending = new JsonArray(Confirmation(persistence)) };
        var authority = await peer.Start();
        var prompt = Project(peer.Pending[0]!.AsObject(), authority.Epoch);

        var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Answers.AnswerAsync("chat", new(OperationId, prompt.Id, prompt.TurnId, "Allow always"), authority, ct));
        Assert.Equal("invalid_answer", error.Code);
        Assert.Empty(peer.Replies);
        Assert.Empty(peer.Sends);
    }

    [Fact(Timeout = 30000)]
    public async Task RemovingPersistentCapabilityInvalidatesTheDisplayedQuestionBeforeDispatch()
    {
        var ct = TestContext.Current.CancellationToken;
        var request = Confirmation("\"always\"");
        await using var peer = new AnswerPeer { Pending = new JsonArray(request) };
        var authority = await peer.Start();
        var displayed = Project(request, authority.Epoch);
        request["params"]!["_meta"]!.AsObject().Remove("persist");

        Assert.NotEqual(displayed.Id, Project(request, authority.Epoch).Id);
        var error = await Assert.ThrowsAsync<ApiFault>(() => peer.Answers.AnswerAsync("chat", new(OperationId, displayed.Id, displayed.TurnId, "Allow always"), authority, ct));
        Assert.Equal("question_changed", error.Code);
        Assert.Empty(peer.Replies);
        Assert.Empty(peer.Sends);
    }

    [Fact]
    public void AChangedPersistencePatchRequiresFreshRequestObservation()
    {
        var summary = Snapshot(Confirmation("\"always\""));
        var patches = new JsonArray(new JsonObject
        {
            ["op"] = "replace",
            ["path"] = new JsonArray("requests", 0, "params", "_meta", "persist"),
            ["value"] = "session"
        });
        var changed = DesktopStatusProjection.Patch(summary, patches);
        using var request = JsonDocument.Parse(changed["requests"]![0]!.ToJsonString());
        Assert.Null(QuestionProjection.Confirmation("chat", "epoch", "owner", request.RootElement));
        Assert.Equal(["Allow once", "Allow always", "Decline"], Project(summary["requests"]![0]!.AsObject()).Options);
    }

    private static JsonObject Confirmation(string? persistence)
    {
        var request = JsonNode.Parse("{\"id\":42,\"method\":\"mcpServer/elicitation/request\",\"params\":{\"threadId\":\"chat\",\"turnId\":\"turn\",\"serverName\":\"synthetic\",\"mode\":\"form\",\"message\":\"Allow Codex to use synthetic?\",\"requestedSchema\":{\"type\":\"object\",\"properties\":{},\"required\":[],\"additionalProperties\":false},\"_meta\":{\"codex_approval_kind\":\"mcp_tool_call\",\"connector_name\":\"Computer Use\",\"riskLevel\":\"low\",\"tool_params_display\":[{\"display_name\":\"App\",\"value\":\"synthetic\"}]}}}")!.AsObject();
        if (persistence is not null) request["params"]!["_meta"]!["persist"] = JsonNode.Parse(persistence);
        return request;
    }

    private static PendingQuestion Project(JsonObject request, string epoch = "epoch")
    {
        using var document = JsonDocument.Parse(request.ToJsonString());
        return Assert.IsType<PendingQuestion>(QuestionProjection.Confirmation("chat", epoch, "owner", document.RootElement));
    }

    private static JsonObject Snapshot(JsonObject request)
    {
        var raw = new JsonObject
        {
            ["type"] = "broadcast",
            ["params"] = new JsonObject { ["change"] = new JsonObject { ["conversationState"] = new JsonObject { ["requests"] = new JsonArray(request.DeepClone()) } } }
        };
        JsonObject? packet = null;
        var frames = new DesktopStatusFrames(value => packet = value);
        frames.Feed(DesktopFrameTests.Frame(raw.ToJsonString()));
        frames.Complete();
        return DesktopStatusProjection.Summary(packet!["params"]!["change"]!["conversationState"]!.AsObject());
    }
}
