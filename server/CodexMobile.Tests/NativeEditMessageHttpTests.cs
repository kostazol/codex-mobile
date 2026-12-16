using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Composer;
using CodexMobile.Infrastructure.Codex.History;
using CodexMobile.Infrastructure.Codex.Observation;
using Xunit;

namespace CodexMobile.Tests;

public sealed class NativeEditMessageHttpTests
{
    private const string Chat = "chat";
    private const string Before = "turn-before";
    private const string Target = "turn-to-edit";
    private const string FirstInput = "message-to-edit";
    private const string Corrected = "Corrected prompt.";
    private const string Route = "/v1/threads/" + Chat + "/edit-message";

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditEarlierAnsweredPromptCountsLaterTurnsAndReplaysAcrossPairedDevices(bool preserveImages)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new EditPeer(extraInput: preserveImages ? "valid-images" : null);
        await using var server = new ServerFixture { OverrideSource = peer.Source };
        server.UseRealHttp();
        using var phone = (await server.Phone()).Client;
        using var otherPhone = (await server.Phone()).Client;

        var preview = await Preview(phone, ct);
        Assert.Equal(2, preview.LaterTurnCount);
        Assert.Empty(peer.Mutations);
        var request = Request(preview);
        using var edited = await phone.PostAsJsonAsync(Route, request, ApiJson.Wire, ct);
        edited.EnsureSuccessStatusCode();
        var receipt = await edited.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct);
        Assert.NotNull(receipt);
        Assert.Equal(CommandAction.EditMessage, receipt.Action);
        Assert.Equal(CommandState.Accepted, receipt.Status);
        Assert.Equal(request.OperationId, receipt.OperationId);

        using var replay = await otherPhone.PostAsJsonAsync(Route, request, ApiJson.Wire, ct);
        replay.EnsureSuccessStatusCode();
        Assert.Equal(receipt, await replay.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
        using var different = await otherPhone.PostAsJsonAsync(Route, request with { Text = "Different prompt." }, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.Conflict, different.StatusCode);
        Assert.Equal("operation_conflict", (await different.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))?.Error);

        var mutations = peer.Mutations;
        Assert.Equal(new[] { "thread/revert", "turn/start" }, mutations.Select(Method));
        var revert = mutations[0].GetProperty("params");
        Assert.Equal(Chat, revert.GetProperty("threadId").GetString());
        Assert.Equal(Target, revert.GetProperty("beforeTurnId").GetString());
        Assert.Equal(2, revert.EnumerateObject().Count());
        var start = mutations[1].GetProperty("params");
        Assert.Equal(Chat, start.GetProperty("threadId").GetString());
        Assert.Equal(request.OperationId, start.GetProperty("clientUserMessageId").GetString());
        var input = start.GetProperty("input").EnumerateArray().ToArray();
        Assert.Equal(preserveImages ? 3 : 1, input.Length);
        var sent = input[0];
        Assert.Equal("text", sent.GetProperty("type").GetString());
        Assert.Equal(Corrected, sent.GetProperty("text").GetString());
        Assert.Empty(sent.GetProperty("text_elements").EnumerateArray());
        if (preserveImages)
        {
            Assert.True(JsonElement.DeepEquals(EditPeer.RemoteImage, input[1]));
            Assert.True(JsonElement.DeepEquals(EditPeer.LocalImage, input[2]));
        }
        Assert.Equal(new[] { "replacement-turn", Before }, peer.TurnIds);
    }

    [Fact(Timeout = 30000)]
    public async Task GroupedHistoryCarriesOnlyTheInitiatingMessageEditFlag()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new EditPeer(steerType: "userMessage", runtime: "active");
        await using var server = new ServerFixture { OverrideSource = peer.Source };
        using var phone = (await server.Phone()).Client;

        var page = await phone.GetFromJsonAsync<HistoryPage>($"/v1/threads/{Chat}/turns?view=desktop", ApiJson.Wire, ct);
        Assert.NotNull(page);
        var turn = Assert.Single(page.Turns, row => row.Id == Target);
        Assert.NotNull(turn.Outline);
        var messages = turn.Outline.Events.Where(row => row.Message is not null).Select(row => row.Message!).ToArray();
        Assert.True(Assert.Single(messages, row => row.Id == FirstInput).EditableStart);
        Assert.False(Assert.Single(messages, row => row.Id == "later-input").EditableStart);
        Assert.Empty(peer.Mutations);
    }

    [Theory(Timeout = 30000)]
    [InlineData("steeringUserMessage")]
    [InlineData("userMessage")]
    public async Task EditPreviewRefusesASubsequentUserInputFromTheSameTurn(string steerType)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new EditPeer(steerType);
        await using var server = new ServerFixture { OverrideSource = peer.Source };
        using var phone = (await server.Phone()).Client;

        Assert.Equal(2, (await Preview(phone, ct)).LaterTurnCount);
        using var refused = await phone.GetAsync(PreviewPath("later-input"), ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Empty(peer.Mutations);
    }

    [Theory]
    [InlineData(true, "summary", "completed", true)]
    [InlineData(true, "summary", "interrupted", true)]
    [InlineData(true, "summary", "inProgress", false)]
    [InlineData(true, "notLoaded", "completed", false)]
    [InlineData(false, "summary", "completed", false)]
    public void HistoryMarksOnlyVerifiedInitialInputsAcrossCompletedAndStoppedTurns(
        bool editable, string itemsView, string status, bool expectedFirstInput)
    {
        var turn = JsonSerializer.SerializeToElement(new
        {
            id = Target,
            status,
            itemsView,
            items = new[]
            {
                new { id = FirstInput, type = "userMessage", content = new[] { new { type = "text", text = "Original prompt." } } },
                new { id = "later-input", type = "userMessage", content = new[] { new { type = "text", text = "Another input." } } }
            }
        });

        var projection = HistoryProjection.Turn(turn, editable: editable);
        Assert.Equal(expectedFirstInput, Assert.Single(projection.Messages, message => message.Id == FirstInput).EditableStart);
        Assert.False(Assert.Single(projection.Messages, message => message.Id == "later-input").EditableStart);
    }

    [Theory(Timeout = 30000)]
    [InlineData("image")]
    [InlineData("localImage")]
    [InlineData("mention")]
    [InlineData("text-span")]
    public async Task EditPreviewProtectsInputsThatCannotBeResentWithoutTheirContext(string attachment)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new EditPeer(extraInput: attachment);
        await using var server = new ServerFixture { OverrideSource = peer.Source };
        using var phone = (await server.Phone()).Client;

        using var refused = await phone.GetAsync(PreviewPath(), ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Empty(peer.Mutations);
        Assert.Contains(Target, peer.TurnIds);
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditRefusesAnOutdatedPreviewBeforeRevertingHistory(bool laterTurn)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new EditPeer();
        await using var server = new ServerFixture { OverrideSource = peer.Source };
        using var phone = (await server.Phone()).Client;
        var preview = await Preview(phone, ct);
        if (laterTurn)
            peer.AddExternalTurn();
        else
            peer.AddExternalItem();

        var request = Request(preview);
        using var refused = await phone.PostAsJsonAsync(Route, request, ApiJson.Wire, ct);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Empty(peer.Mutations);
        Assert.Contains(Target, peer.TurnIds);
        var refreshed = await Preview(phone, ct);
        Assert.NotEqual(preview.Revision, refreshed.Revision);
        Assert.Equal(laterTurn ? 3 : 2, refreshed.LaterTurnCount);
    }

    [Fact(Timeout = 30000)]
    public async Task PreparedEditRechecksHistoryAfterAnExternalTurnArrivesBeforeDispatch()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new EditPeer();
        var epoch = await peer.Source.IdentityAsync(ct);
        var preview = await peer.Edit.PreviewEditMessageAsync(Chat, Target, FirstInput, epoch, ct);
        var dispatch = await peer.Edit.PrepareEditMessageAsync(Chat, Request(preview), epoch, ct);
        peer.AddExternalTurn();

        var error = await Assert.ThrowsAnyAsync<ApiFault>(() => dispatch(() => { }));
        Assert.Equal(409, error.Status);
        Assert.Empty(peer.Mutations);
        Assert.Equal("external-turn", peer.TurnIds[0]);
    }

    [Theory(Timeout = 30000)]
    [InlineData("start-receipt-pending")]
    [InlineData("start-receipt-empty")]
    [InlineData("start-receipt-awaiting-summary")]
    [InlineData("start-receipt-after-prelude")]
    [InlineData("start-already-completed")]
    public async Task EditWaitsForTheExactInitiatingReceiptWithoutRepeatingEitherNativeWrite(string outcome)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new EditPeer { Outcome = outcome };
        await using var server = new ServerFixture { OverrideSource = peer.Source };
        using var phone = (await server.Phone()).Client;
        using var otherPhone = (await server.Phone()).Client;
        var request = Request(await Preview(phone, ct));

        using var posted = await phone.PostAsJsonAsync(Route, request, ApiJson.Wire, ct);
        posted.EnsureSuccessStatusCode();
        var receipt = await posted.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct);
        Assert.NotNull(receipt);
        Assert.Equal(CommandAction.EditMessage, receipt.Action);
        Assert.Equal(CommandState.Accepted, receipt.Status);
        Assert.Equal(request.OperationId, receipt.OperationId);

        var reads = outcome == "start-already-completed" ? 1 : 2;
        Assert.Equal(reads, peer.ReplacementReads);
        if (outcome == "start-receipt-awaiting-summary") Assert.Equal(1, peer.ReplacementSummaryReads);
        using var replay = await otherPhone.PostAsJsonAsync(Route, request, ApiJson.Wire, ct);
        replay.EnsureSuccessStatusCode();
        Assert.Equal(receipt, await replay.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
        Assert.Equal(reads, peer.ReplacementReads);
        Assert.Equal(new[] { "thread/revert", "turn/start" }, peer.Mutations.Select(Method));
    }

    [Theory(Timeout = 30000)]
    [InlineData("revert-rejected")]
    [InlineData("revert-unconfirmed")]
    [InlineData("revert-error-unconfirmed")]
    [InlineData("post-revert-external-turn")]
    [InlineData("start-rejected")]
    [InlineData("start-unconfirmed")]
    [InlineData("start-mismatched-client-unconfirmed")]
    [InlineData("start-mismatched-text-unconfirmed")]
    [InlineData("start-steered-before-input-unconfirmed")]
    public async Task EditFailuresKeepTheirReceiptWithoutRepeatingEitherNativeWrite(string outcome)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new EditPeer { Outcome = outcome };
        await using var server = new ServerFixture { OverrideSource = peer.Source };
        using var phone = (await server.Phone()).Client;
        using var otherPhone = (await server.Phone()).Client;
        var preview = await Preview(phone, ct);
        var request = Request(preview);

        using var first = await phone.PostAsJsonAsync(Route, request, ApiJson.Wire, ct);
        using var replay = await otherPhone.PostAsJsonAsync(Route, request, ApiJson.Wire, ct);
        if (outcome.EndsWith("-unconfirmed", StringComparison.Ordinal))
        {
            first.EnsureSuccessStatusCode();
            var receipt = await first.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct);
            Assert.NotNull(receipt);
            Assert.Equal(CommandState.Uncertain, receipt.Status);
            Assert.Equal(receipt, await replay.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
        }
        else
        {
            Assert.Equal(outcome == "revert-rejected" ? HttpStatusCode.NotImplemented : HttpStatusCode.Conflict, first.StatusCode);
            Assert.Equal(first.StatusCode, replay.StatusCode);
            var error = await first.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct);
            Assert.NotNull(error);
            Assert.Equal(outcome == "revert-rejected" ? "not_supported" : "edit_message_resend_required", error.Error);
            Assert.Equal(error, await replay.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct));
        }

        var writes = outcome.StartsWith("start-", StringComparison.Ordinal)
            ? new[] { "thread/revert", "turn/start" }
            : new[] { "thread/revert" };
        Assert.Equal(writes, peer.Mutations.Select(Method));
        if (outcome is "start-mismatched-client-unconfirmed" or "start-mismatched-text-unconfirmed" or "start-steered-before-input-unconfirmed")
            Assert.Equal(1, peer.ReplacementReads);
        Assert.Contains(Before, peer.TurnIds);
        Assert.Equal(outcome == "revert-rejected", peer.TurnIds.Contains(Target, StringComparer.Ordinal));
    }

    [Theory(Timeout = 30000)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditColdChatResumesOnlyAtDispatchAndRespectsTheNativeWriterAdmission(bool foreignOwner)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var peer = new EditPeer(runtime: "notLoaded", foreignOwner: foreignOwner);
        await using var server = new ServerFixture { OverrideSource = peer.Source };
        using var phone = (await server.Phone()).Client;
        var activity = await phone.GetFromJsonAsync<ActivitySnapshot>(
            $"/v1/threads/{Chat}/activity?view=compact", ApiJson.Wire, ct);
        Assert.NotNull(activity);
        Assert.Equal("unknown", activity.Phase);
        Assert.True(activity.CanEditMessages);
        var preview = await Preview(phone, ct);
        Assert.Empty(peer.Mutations);

        using var result = await phone.PostAsJsonAsync(Route, Request(preview), ApiJson.Wire, ct);
        if (foreignOwner)
        {
            Assert.Equal(HttpStatusCode.Conflict, result.StatusCode);
            Assert.Equal("session_in_use", (await result.Content.ReadFromJsonAsync<ApiError>(ApiJson.Wire, ct))?.Error);
            Assert.Equal("thread/resume", Method(Assert.Single(peer.Mutations)));
            Assert.Contains(Target, peer.TurnIds);
        }
        else
        {
            result.EnsureSuccessStatusCode();
            Assert.Equal(CommandState.Accepted, (await result.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct))?.Status);
            Assert.Equal(new[] { "thread/resume", "thread/revert", "turn/start" }, peer.Mutations.Select(Method));
        }
    }

    private static string PreviewPath(string id = FirstInput) => $"{Route}?turnId={Target}&messageId={id}";

    private static EditMessageRequest Request(EditMessagePreview preview) =>
        new(Guid.NewGuid().ToString(), Target, FirstInput, preview.Revision, Corrected);

    private static async Task<EditMessagePreview> Preview(HttpClient client, CancellationToken ct)
    {
        var result = await client.GetFromJsonAsync<EditMessagePreview>(PreviewPath(), ApiJson.Wire, ct);
        Assert.NotNull(result);
        Assert.False(string.IsNullOrEmpty(result.Revision));
        return result;
    }

    private static string Method(JsonElement frame) => frame.GetProperty("method").GetString()!;

    private sealed class EditPeer : IAsyncDisposable
    {
        internal static JsonElement RemoteImage => JsonSerializer.SerializeToElement(new { type = "image", fileId = "file-synthetic", detail = "high" });
        internal static JsonElement LocalImage => JsonSerializer.SerializeToElement(new { type = "localImage", path = "C:/fixtures/synthetic.png", detail = "low" });

        private readonly NativeSourcePeer native = new();
        private readonly NativeSessionConnection sessions;
        private readonly bool foreignOwner;
        private readonly Dictionary<string, object[]> items = new(StringComparer.Ordinal);
        private readonly List<Turn> turns =
        [
            new("later-two", "interrupted"),
            new("later-one", "completed"),
            new(Target, "completed"),
            new(Before, "completed")
        ];

        public NativeCodexSource Source { get; }
        public NativeEditMessage Edit { get; }
        public string Outcome { get; init; } = "accepted";
        public int ReplacementReads { get; private set; }
        public int ReplacementSummaryReads { get; private set; }
        public JsonElement[] Mutations => native.Requests.Where(frame => Method(frame) is
            "thread/revert" or "turn/start" or "thread/resume" or "thread/fork" or "turn/steer" or "turn/interrupt").ToArray();
        public string[] TurnIds => turns.Select(turn => turn.id).ToArray();

        public EditPeer(string? steerType = null, string? extraInput = null, string runtime = "idle", bool foreignOwner = false)
        {
            this.foreignOwner = foreignOwner;
            sessions = new(native.Context, native.Rpc, native.Observations, sharedDesktop: true);
            Edit = new(native.Context, sessions);
            Source = new(native.Context, native.Observations, native.Clock, edit: Edit,
                history: new NativeHistory(native.Context, native.Clock, editMessages: true),
                timeline: new NativeTimeline(native.Context, native.Observations, native.Clock),
                activity: new NativeActivity(native.Context, native.Observations, native.Clock, sharedMessageEditing: true));
            native.Thread = Metadata(runtime);
            native.ExtraSend = Respond;

            var content = new List<object> { Text("Original prompt.") };
            switch (extraInput)
            {
                case "valid-images":
                    content.Add(RemoteImage);
                    content.Add(LocalImage);
                    break;
                case "image":
                    content.Add(new { type = "image", url = "http://example.invalid/synthetic.png" });
                    break;
                case "localImage":
                    content.Add(new { type = "localImage", path = "synthetic.png" });
                    break;
                case "mention":
                    content.Add(new { type = "mention", name = "fixture.txt", path = "fixture.txt" });
                    break;
                case "text-span":
                    content[0] = new { type = "text", text = "Original prompt.", text_elements = new[] { new { byteRange = new { start = 0, end = 8 } } } };
                    break;
            }
            var targetItems = new List<object> { Row(Target, new { id = FirstInput, type = "userMessage", content }) };
            if (steerType is not null)
                targetItems.Add(Row(Target, new { id = "later-input", type = steerType, content = new[] { Text("Steering input.") } }));
            targetItems.Add(Answer(Target));
            items[Target] = targetItems.ToArray();
            foreach (var turn in turns.Where(turn => turn.id != Target)) items[turn.id] = [Answer(turn.id)];
        }

        public void AddExternalTurn()
        {
            const string external = "external-turn";
            turns.Insert(0, new(external, "completed"));
            items[external] = [Answer(external)];
        }

        public void AddExternalItem()
        {
            items["later-two"] = [.. items["later-two"], Row("later-two", new { id = "new-external-item", type = "agentMessage", text = "Additional output." })];
        }

        private void Respond(FixtureRpcTransport stream, JsonElement frame)
        {
            var parameters = frame.GetProperty("params");
            Assert.Equal(Chat, parameters.GetProperty("threadId").GetString());
            switch (Method(frame))
            {
                case "thread/queue/list":
                    stream.Reply(frame, new { data = Array.Empty<object>(), nextCursor = (string?)null });
                    break;
                case "thread/goal/get":
                    stream.Reply(frame, new { goal = (object?)null });
                    break;
                case "thread/resume":
                    if (foreignOwner)
                        stream.Error(frame, -32600, "Synthetic chat already has an active writer.");
                    else
                    {
                        native.Thread = Metadata("idle");
                        stream.Reply(frame, new { thread = native.Thread });
                    }
                    break;
                case "thread/turns/list":
                    if (parameters.GetProperty("itemsView").GetString() == "summary")
                    {
                        if (turns.FirstOrDefault()?.id == "replacement-turn") ReplacementSummaryReads++;
                        ReplyPage(stream, frame, parameters, turns.Select(turn => new
                        {
                            turn.id, turn.status, itemsView = "summary",
                            items = items[turn.id].Select(row => JsonSerializer.SerializeToElement(row).GetProperty("item")).ToArray()
                        }));
                    }
                    else
                        ReplyPage(stream, frame, parameters, turns);
                    break;
                case "thread/items/list":
                    var queriedTurn = parameters.TryGetProperty("turnId", out var turnId) ? turnId.GetString() : null;
                    if (queriedTurn == "replacement-turn")
                    {
                        ReplacementReads++;
                        if (Outcome == "start-receipt-pending" && ReplacementReads == 1)
                        {
                            stream.Error(frame, -32600, "turn not found: replacement-turn");
                            break;
                        }
                        if ((Outcome == "start-receipt-empty" && ReplacementReads == 1) ||
                            (Outcome == "start-receipt-awaiting-summary" && ReplacementSummaryReads == 0))
                        {
                            ReplyPage(stream, frame, parameters, Array.Empty<object>());
                            break;
                        }
                    }
                    var rows = queriedTurn is not null
                        ? items[queriedTurn]
                        : turns.AsEnumerable().Reverse().SelectMany(turn => items[turn.id]).ToArray();
                    var sort = parameters.TryGetProperty("sortDirection", out var direction) ? direction.GetString() : "asc";
                    ReplyPage(stream, frame, parameters, sort == "desc" ? rows.Reverse() : rows);
                    break;
                case "thread/revert":
                    if (Outcome == "revert-rejected")
                    {
                        stream.Error(frame, -32600, "thread/revert only supports paginated threads");
                        break;
                    }
                    var start = turns.FindIndex(turn => turn.id == parameters.GetProperty("beforeTurnId").GetString());
                    Assert.True(start >= 0);
                    turns.RemoveRange(0, start + 1);
                    if (Outcome == "post-revert-external-turn") AddExternalTurn();
                    if (Outcome == "revert-error-unconfirmed")
                        stream.Error(frame, -32603, "Synthetic failure after durable history changed.");
                    else if (Outcome == "revert-unconfirmed")
                        stream.Reply(frame, new { });
                    else
                        stream.Reply(frame, new { thread = native.Thread, turnsBackwardsCursor = "retained-turn", itemsBackwardsCursor = "retained-item" });
                    break;
                case "turn/start":
                    if (Outcome == "start-rejected")
                    {
                        stream.Error(frame, -32600, "Synthetic replacement refused.");
                        break;
                    }
                    const string replacement = "replacement-turn";
                    turns.Insert(0, new(replacement, Outcome == "start-already-completed" ? "completed" : "inProgress"));
                    var clientId = parameters.GetProperty("clientUserMessageId").GetString();
                    var replacementInput = parameters.GetProperty("input").Clone();
                    var receipt = Row(replacement, new { id = "replacement-input", type = "userMessage", clientId, content = replacementInput });
                    var prelude = new List<object>();
                    switch (Outcome)
                    {
                        case "start-receipt-after-prelude":
                            prelude.AddRange(Enumerable.Range(1, 8).Select(index =>
                                Row(replacement, new { id = $"hook-{index}", type = "hookPrompt", text = "Synthetic hook message." })));
                            break;
                        case "start-mismatched-client-unconfirmed":
                            prelude.Add(Row(replacement, new { id = "external-input", type = "userMessage", clientId = "an-external-edit", content = replacementInput }));
                            break;
                        case "start-mismatched-text-unconfirmed":
                            prelude.Add(Row(replacement, new { id = "external-input", type = "userMessage", clientId, content = new[] { Text("Different text.") } }));
                            break;
                        case "start-steered-before-input-unconfirmed":
                            prelude.Add(Row(replacement, new { id = "external-steer", type = "steeringUserMessage", clientId, status = "accepted", input = replacementInput }));
                            break;
                    }
                    items[replacement] =
                    [
                        .. prelude,
                        receipt
                    ];
                    if (Outcome == "start-unconfirmed") stream.Reply(frame, new { });
                    else stream.Reply(frame, new { turn = turns[0] });
                    break;
                default:
                    throw new InvalidOperationException("Unexpected synthetic edit request " + Method(frame));
            }
        }

        private static void ReplyPage<T>(FixtureRpcTransport stream, JsonElement frame, JsonElement parameters, IEnumerable<T> rows)
        {
            var limit = parameters.GetProperty("limit").GetInt32();
            var offset = parameters.TryGetProperty("cursor", out var cursor) && cursor.ValueKind == JsonValueKind.String
                ? int.Parse(cursor.GetString()!, CultureInfo.InvariantCulture)
                : 0;
            var page = rows.Skip(offset).Take(limit + 1).ToArray();
            stream.Reply(frame, new { data = page.Take(limit).ToArray(), nextCursor = page.Length > limit
                ? (offset + limit).ToString(CultureInfo.InvariantCulture) : null });
        }

        private static object Text(string text) => new { type = "text", text, text_elements = Array.Empty<object>() };
        private static object Row(string turnId, object item) => new { turnId, item };
        private static object Answer(string turnId) => Row(turnId, new { id = $"answer-{turnId}", type = "agentMessage", text = "Synthetic answer." });
        private static JsonElement Metadata(string runtime) => JsonSerializer.SerializeToElement(new
        {
            id = Chat, status = new { type = runtime }, historyMode = "paginated", ephemeral = false,
            canAcceptDirectInput = true, turns = Array.Empty<object>()
        });
        private sealed record Turn(string id, string status);

        public async ValueTask DisposeAsync()
        {
            await Source.DisposeAsync();
            await sessions.DisposeAsync();
            await native.DisposeAsync();
        }
    }
}
