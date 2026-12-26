using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Observation;
using Xunit;

namespace CodexMobile.Tests;

[Collection(nameof(SharedNativeQuestionRouteTests))]
public sealed class SharedNativeQuestionRouteTests
{
    private const string QuestionsRoute = "/v1/threads/fixture/questions";
    private const string ObserveRoute = QuestionsRoute + "/observe";
    private const string AnswerRoute = QuestionsRoute + "/respond";
    private const string Chat = "fixture";
    private const string ActiveTurn = "waiting-turn";
    private const string NativeItem = "call_fixture_question";
    private const string CodeModeItem = "exec-00000000-0000-4000-8000-000000000042";
    private const string NativeQuestion = "fixture-choice";
    private const string Prompt = "Which synthetic choice?";
    private const string RequestId = "upstream-42";
    private const long ApprovalRequestId = 9007199254740993;
    private const string AllowForSession = "Allow for this session";
    private const string SessionAndAlways = """["session","always"]""";
    private const string ComputerUsePrompt = "MCP: cua_repl\nAllow access to Example Browser?\nComputer Use\nRisk: low\nApp: Example Browser";

    [Fact(Timeout = 30000)]
    public async Task OnlyAnAuthenticatedExactObservePostAttachesAnActiveNativeQuestion()
    {
        var ct = TestContext.Current.CancellationToken;
        using var profile = new TestDirectory();
        await using var peer = new PendingQuestionPeer(profile.Root);
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        using var anonymous = fixture.CreateClient();
        using var unauthenticated = await anonymous.PostAsJsonAsync(ObserveRoute, new { turnId = ActiveTurn }, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        Assert.Empty(peer.Connections.Connections);

        var (phone, _) = await fixture.Phone();
        using var client = phone;
        var waiting = await GetQuestions(client, ct);
        Assert.Equal(ActiveTurn, waiting.GetProperty("pendingNativeTurnId").GetString());
        Assert.Empty(waiting.GetProperty("questions").EnumerateArray());
        Assert.DoesNotContain("thread/resume", peer.Stream.Methods);
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));

        foreach (var invalid in new[] { "{}", "{\"turnId\":null}", "{\"turnId\":123}", "{\"turnId\":\"waiting-turn\",\"model\":\"other\"}",
                     "{\"turnId\":\"waiting-turn\",\"turnId\":\"waiting-turn\"}" })
        {
            using var body = new StringContent(invalid, Encoding.UTF8, "application/json");
            using var rejected = await client.PostAsync(ObserveRoute, body, ct);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }
        using var stale = await client.PostAsJsonAsync(ObserveRoute, new { turnId = "stale-turn" }, ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.DoesNotContain("thread/resume", peer.Stream.Methods);

        using var attached = await client.PostAsJsonAsync(ObserveRoute, new { turnId = ActiveTurn }, ct);
        Assert.Equal(HttpStatusCode.NoContent, attached.StatusCode);
        var native = await peer.ReadResume(ct);
        var options = native.GetProperty("params");
        Assert.Equal(Chat, options.GetProperty("threadId").GetString());
        Assert.True(options.GetProperty("excludeTurns").GetBoolean());
        Assert.Equal(2, options.EnumerateObject().Count());

        var page = await GetQuestions(client, ct);
        var question = Assert.Single(page.GetProperty("questions").EnumerateArray());
        Assert.False(page.TryGetProperty("pendingNativeTurnId", out _));
        Assert.True(page.GetProperty("canAnswer").GetBoolean());
        Assert.True(question.GetProperty("choicesOnly").GetBoolean());
        Assert.StartsWith("native-user-input:", question.GetProperty("id").GetString()!, StringComparison.Ordinal);
        Assert.Equal(ActiveTurn, question.GetProperty("turnId").GetString());
        Assert.Equal(Prompt, question.GetProperty("question").GetString());
        Assert.Equal(new[] { "Alpha", "Beta" }, question.GetProperty("options").EnumerateArray().Select(row => row.GetString()));
        Assert.DoesNotContain(RequestId, question.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain(NativeItem, question.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(1, peer.Stream.Methods.Count(method => method == "thread/resume"));
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task RunningTurnWithoutQuestionOrApprovalFlagDoesNotInviteOrAdmitObservation()
    {
        var ct = TestContext.Current.CancellationToken;
        using var profile = new TestDirectory();
        await using var peer = new PendingQuestionPeer(profile.Root) { ActiveFlags = [] };
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone();
        using var client = phone;

        var page = await GetQuestions(client, ct);
        Assert.False(page.TryGetProperty("pendingNativeTurnId", out _));
        using var declined = await client.PostAsJsonAsync(ObserveRoute, new { turnId = ActiveTurn }, ct);
        Assert.Equal(HttpStatusCode.Conflict, declined.StatusCode);
        Assert.DoesNotContain("thread/resume", peer.Stream.Methods);
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData("Allow once", "accept")]
    [InlineData(AllowForSession, "accept")]
    [InlineData("Decline", "decline")]
    public Task SharedMcpChoiceRepliesToTheExactLiveRequestWithoutClaimingItsOutcome(string choice, string action) =>
        SharedMcpChoiceRepliesToExactRequest(ApprovalRequest(), "fixture/prompt_choice", choice, action, true,
            TestContext.Current.CancellationToken);

    [Theory(Timeout = 30000)]
    [InlineData("Allow once", "accept")]
    [InlineData(AllowForSession, "accept")]
    [InlineData("Decline", "decline")]
    public Task SharedComputerUseApprovalWithoutToolNameShowsItsScopeAndAcceptsOnlyAnExplicitChoice(string choice, string action) =>
        SharedMcpChoiceRepliesToExactRequest(ComputerUseApprovalRequest(), ComputerUsePrompt, choice, action, true,
            TestContext.Current.CancellationToken);

    [Theory(Timeout = 30000)]
    [InlineData("Allow once", "accept")]
    [InlineData(AllowForSession, "accept")]
    [InlineData("Decline", "decline")]
    public Task SharedNodeReplComputerUseApprovalShowsItsScopeAndAcceptsOnlyAnExplicitChoice(string choice, string action) =>
        SharedMcpChoiceRepliesToExactRequest(ComputerUseApprovalRequest(server: "node_repl", connectorId: "computer-use"),
            "MCP: node_repl\nAllow access to Example Browser?\nComputer Use\nRisk: low\nApp: Example Browser",
            choice, action, true, TestContext.Current.CancellationToken);

    [Theory(Timeout = 30000)]
    [InlineData("\"session\"", true)]
    [InlineData("""["session"]""", true)]
    [InlineData(null, false)]
    [InlineData("\"always\"", false)]
    [InlineData("""["session","unknown"]""", false)]
    [InlineData("""["session","session"]""", false)]
    [InlineData("""{"persist":"session"}""", false)]
    public Task SharedComputerUseOffersSessionApprovalOnlyWhenExplicitlyAdvertised(string? persistence, bool offersSession) =>
        SharedMcpChoiceRepliesToExactRequest(ComputerUseApprovalRequest(persistence: persistence), ComputerUsePrompt,
            offersSession ? AllowForSession : "Allow once", "accept", offersSession, TestContext.Current.CancellationToken);

    private static async Task SharedMcpChoiceRepliesToExactRequest(string frame, string expectedPrompt, string choice, string action,
        bool offersSession, CancellationToken ct)
    {
        using var profile = new TestDirectory();
        await using var peer = new PendingQuestionPeer(profile.Root)
        {
            ActiveFlags = ["waitingOnApproval"], ApprovalFrame = frame
        };
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone();
        using var client = phone;

        var beforeObservation = await GetQuestions(client, ct);
        Assert.Equal(ActiveTurn, beforeObservation.GetProperty("pendingNativeTurnId").GetString());
        Assert.True(beforeObservation.GetProperty("pendingNativeApproval").GetBoolean());
        Assert.Empty(beforeObservation.GetProperty("questions").EnumerateArray());
        Assert.DoesNotContain("thread/resume", peer.Stream.Methods);
        using var attached = await client.PostAsJsonAsync(ObserveRoute, new { turnId = ActiveTurn }, ct);
        Assert.Equal(HttpStatusCode.NoContent, attached.StatusCode);

        peer.ResolveRequest(ApprovalRequestId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await peer.DrainNativeRead(ct);
        var page = await GetQuestions(client, ct);
        Assert.True(page.GetProperty("canAnswer").GetBoolean());
        var question = Assert.Single(page.GetProperty("questions").EnumerateArray());
        Assert.False(page.TryGetProperty("pendingNativeApproval", out _));
        Assert.StartsWith("mcp-confirmation:native:", question.GetProperty("id").GetString()!, StringComparison.Ordinal);
        Assert.True(question.GetProperty("choicesOnly").GetBoolean());
        Assert.Contains(expectedPrompt, question.GetProperty("question").GetString());
        Assert.DoesNotContain(ApprovalRequestId.ToString(System.Globalization.CultureInfo.InvariantCulture), question.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE_APP_IDENTIFIER", question.GetRawText(), StringComparison.Ordinal);
        string[] choices = offersSession ? ["Allow once", AllowForSession, "Decline"] : ["Allow once", "Decline"];
        Assert.Equal(choices, question.GetProperty("options").EnumerateArray().Select(row => row.GetString()));
        var answer = new AnswerRequest(Guid.NewGuid().ToString(), question.GetProperty("id").GetString()!, ActiveTurn, choice);
        string[] unofferedChoices = offersSession ? ["Allow always"] : ["Allow always", AllowForSession];
        foreach (var unoffered in unofferedChoices)
        {
            using var refused = await client.PostAsJsonAsync(AnswerRoute,
                answer with { OperationId = Guid.NewGuid().ToString(), Answer = unoffered }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));

        var posting = client.PostAsJsonAsync(AnswerRoute, answer, ct);
        var reply = await peer.Stream.Replies.Reader.ReadAsync(ct);
        Assert.Equal(ApprovalRequestId, reply.GetProperty("id").GetInt64());
        Assert.False(reply.TryGetProperty("method", out _));
        var result = reply.GetProperty("result");
        Assert.Equal(action, result.GetProperty("action").GetString());
        if (choice == AllowForSession)
        {
            var persistence = Assert.Single(result.GetProperty("_meta").EnumerateObject());
            Assert.Equal("persist", persistence.Name);
            Assert.Equal("session", persistence.Value.GetString());
            Assert.False(result.TryGetProperty("content", out _));
        }
        else
        {
            Assert.False(result.TryGetProperty("_meta", out _));
            if (action == "accept") Assert.Empty(result.GetProperty("content").EnumerateObject());
            else Assert.False(result.TryGetProperty("content", out _));
        }

        peer.ResolveRequest(ApprovalRequestId);
        await peer.DrainNativeRead(ct);
        using var response = await posting;
        response.EnsureSuccessStatusCode();
        var outcome = await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct);
        Assert.NotNull(outcome);
        Assert.Equal(CommandState.Uncertain, outcome.Status);
        using var retry = await client.PostAsJsonAsync(AnswerRoute, answer, ct);
        Assert.Equal(outcome, await retry.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
        using var newOperation = await client.PostAsJsonAsync(AnswerRoute, answer with { OperationId = Guid.NewGuid().ToString() }, ct);
        Assert.Equal(HttpStatusCode.Conflict, newOperation.StatusCode);
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));
        Assert.DoesNotContain("turn/steer", peer.Stream.Methods);
        Assert.DoesNotContain("turn/start", peer.Stream.Methods);
    }

    [Theory(Timeout = 30000)]
    [InlineData("url", "mcp_tool_call", false)]
    [InlineData("openai/userVerification", "mcp_tool_call", false)]
    [InlineData("form", "mcp_tool_call", true)]
    [InlineData("form", "unclassified", false)]
    public Task SharedApprovalDoesNotExposeAnUnsupportedForm(string mode, string kind, bool requiresInput) =>
        SharedApprovalStaysWithTheNativeOwner(ApprovalRequest(mode, kind, requiresInput), TestContext.Current.CancellationToken);

    [Theory(Timeout = 30000)]
    [InlineData("other_server", "Computer Use", false)]
    [InlineData("cua_repl", "Other Connector", false)]
    [InlineData("cua_repl", "Computer Use", true)]
    public Task SharedNamelessMcpFormStaysWithTheNativeOwnerOutsideComputerUseApproval(string server, string connector, bool sensitive) =>
        SharedApprovalStaysWithTheNativeOwner(ComputerUseApprovalRequest(server, connector, sensitive), TestContext.Current.CancellationToken);

    [Theory(Timeout = 30000)]
    [InlineData("node_repl", "Computer Use", null, false)]
    [InlineData("node_repl", "Computer Use", "other-connector", false)]
    [InlineData("node_repl", "Other Connector", "computer-use", false)]
    [InlineData("node_repl", "Computer Use", "computer-use", true)]
    [InlineData("other_server", "Computer Use", "computer-use", false)]
    public Task SharedNamelessNodeReplFormRequiresAnExactComputerUseConnector(string server, string connector, string? connectorId, bool sensitive) =>
        SharedApprovalStaysWithTheNativeOwner(ComputerUseApprovalRequest(server, connector, sensitive, connectorId: connectorId),
            TestContext.Current.CancellationToken);

    private static async Task SharedApprovalStaysWithTheNativeOwner(string frame, CancellationToken ct)
    {
        using var profile = new TestDirectory();
        await using var peer = new PendingQuestionPeer(profile.Root)
        {
            ActiveFlags = ["waitingOnApproval"], ApprovalFrame = frame
        };
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone();
        using var client = phone;

        using var attached = await client.PostAsJsonAsync(ObserveRoute, new { turnId = ActiveTurn }, ct);
        Assert.Equal(HttpStatusCode.NoContent, attached.StatusCode);
        var page = await GetQuestions(client, ct);
        Assert.True(page.GetProperty("pendingNativeApproval").GetBoolean());
        Assert.Empty(page.GetProperty("questions").EnumerateArray());
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));
    }

    [Fact(Timeout = 30000)]
    public async Task SharedMcpResponseRefusesAnExactRequestAlreadyResolvedByDesktop()
    {
        var ct = TestContext.Current.CancellationToken;
        using var profile = new TestDirectory();
        await using var peer = new PendingQuestionPeer(profile.Root)
        {
            ActiveFlags = ["waitingOnApproval"], ApprovalFrame = ApprovalRequest()
        };
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone();
        using var client = phone;

        using var attached = await client.PostAsJsonAsync(ObserveRoute, new { turnId = ActiveTurn }, ct);
        Assert.Equal(HttpStatusCode.NoContent, attached.StatusCode);
        var question = Assert.Single((await GetQuestions(client, ct)).GetProperty("questions").EnumerateArray());

        peer.ResolveRequest(ApprovalRequestId);
        peer.Stream.Feed(ApprovalRequest());
        await peer.DrainNativeRead(ct);
        var answer = new AnswerRequest(Guid.NewGuid().ToString(), question.GetProperty("id").GetString()!, ActiveTurn, "Allow once");
        using var stale = await client.PostAsJsonAsync(AnswerRoute, answer, ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Empty((await GetQuestions(client, ct)).GetProperty("questions").EnumerateArray());
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));
    }

    [Theory(Timeout = 30000)]
    [InlineData(false, "Allow for this turn")]
    [InlineData(true, "Allow for this turn")]
    [InlineData(true, "Decline")]
    public async Task SharedFilePermissionShowsExactScopeAndRepliesOnlyOnce(bool entries, string choice)
    {
        var ct = TestContext.Current.CancellationToken;
        using var profile = new TestDirectory();
        const string file = @"F:\work\message.txt";
        object fileSystem = entries
            ? new { entries = new[] { new { access = "read", path = new { type = "path", path = file } } } }
            : new { read = new[] { file } };
        await using var peer = new PendingQuestionPeer(profile.Root)
        {
            ActiveFlags = ["waitingOnApproval"], ApprovalFrame = FilePermissionRequest(new { fileSystem })
        };
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone();
        using var client = phone;

        var before = await GetQuestions(client, ct);
        Assert.Equal(ActiveTurn, before.GetProperty("pendingNativeTurnId").GetString());
        Assert.True(before.GetProperty("pendingNativeApproval").GetBoolean());
        Assert.Empty(before.GetProperty("questions").EnumerateArray());
        using var attached = await client.PostAsJsonAsync(ObserveRoute, new { turnId = ActiveTurn }, ct);
        Assert.Equal(HttpStatusCode.NoContent, attached.StatusCode);
        await peer.DrainNativeRead(ct);
        var page = await GetQuestions(client, ct);
        Assert.True(page.GetProperty("canAnswer").GetBoolean());
        Assert.False(page.TryGetProperty("pendingNativeApproval", out _));
        var question = Assert.Single(page.GetProperty("questions").EnumerateArray());
        Assert.StartsWith("native-file-permission:", question.GetProperty("id").GetString()!, StringComparison.Ordinal);
        Assert.True(question.GetProperty("choicesOnly").GetBoolean());
        Assert.Contains(file, question.GetProperty("question").GetString(), StringComparison.Ordinal);
        Assert.Contains("Read", question.GetProperty("question").GetString(), StringComparison.Ordinal);
        Assert.Equal(new[] { "Allow for this turn", "Decline" }, question.GetProperty("options").EnumerateArray().Select(row => row.GetString()));
        var answer = new AnswerRequest(Guid.NewGuid().ToString(), question.GetProperty("id").GetString()!, ActiveTurn, choice);
        using var persistent = await client.PostAsJsonAsync(AnswerRoute,
            answer with { OperationId = Guid.NewGuid().ToString(), Answer = "Allow always" }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, persistent.StatusCode);
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));

        var posting = client.PostAsJsonAsync(AnswerRoute, answer, ct);
        var reply = await peer.Stream.Replies.Reader.ReadAsync(ct);
        Assert.Equal(ApprovalRequestId, reply.GetProperty("id").GetInt64());
        Assert.False(reply.TryGetProperty("method", out _));
        var result = reply.GetProperty("result");
        Assert.Equal("turn", result.GetProperty("scope").GetString());
        var granted = result.GetProperty("permissions");
        if (choice == "Decline") Assert.Empty(granted.EnumerateObject());
        else Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(new { fileSystem }, ApiJson.Wire), granted));

        peer.ResolveRequest(ApprovalRequestId);
        await peer.DrainNativeRead(ct);
        using var response = await posting;
        response.EnsureSuccessStatusCode();
        var outcome = await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct);
        Assert.NotNull(outcome);
        Assert.Equal(CommandState.Uncertain, outcome.Status);
        using var retry = await client.PostAsJsonAsync(AnswerRoute, answer, ct);
        Assert.Equal(outcome, await retry.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
        using var newOperation = await client.PostAsJsonAsync(AnswerRoute, answer with { OperationId = Guid.NewGuid().ToString() }, ct);
        Assert.Equal(HttpStatusCode.Conflict, newOperation.StatusCode);
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));
        Assert.DoesNotContain("turn/steer", peer.Stream.Methods);
        Assert.DoesNotContain("turn/start", peer.Stream.Methods);
    }

    [Theory(Timeout = 30000)]
    [InlineData("""{"fileSystem":{"read":["F:\\work\\message.txt"]},"network":{"enabled":true}}""")]
    [InlineData("""{"fileSystem":{"read":["relative.txt"]}}""")]
    [InlineData("""{"fileSystem":{"entries":[{"access":"write","path":{"type":"special","value":{"kind":"root"}}}]}}""")]
    [InlineData("""{"fileSystem":{"entries":[{"access":"read","path":{"type":"path","path":"/fixture"},"unexpected":true}]}}""")]
    public async Task SharedFilePermissionKeepsAnUndisplayableScopeOutsideMobileConsent(string permissions)
    {
        var ct = TestContext.Current.CancellationToken;
        using var profile = new TestDirectory();
        using var requested = JsonDocument.Parse(permissions);
        await using var peer = new PendingQuestionPeer(profile.Root)
        {
            ActiveFlags = ["waitingOnApproval"], ApprovalFrame = FilePermissionRequest(requested.RootElement)
        };
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone();
        using var client = phone;
        using var attached = await client.PostAsJsonAsync(ObserveRoute, new { turnId = ActiveTurn }, ct);
        Assert.Equal(HttpStatusCode.NoContent, attached.StatusCode);
        await peer.DrainNativeRead(ct);
        var page = await GetQuestions(client, ct);
        Assert.Equal(ActiveTurn, page.GetProperty("pendingNativeTurnId").GetString());
        Assert.True(page.GetProperty("pendingNativeApproval").GetBoolean());
        Assert.Empty(page.GetProperty("questions").EnumerateArray());
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));
    }

    private static string FilePermissionRequest(object permissions) =>
        JsonSerializer.Serialize(new
        {
            id = ApprovalRequestId, method = "item/permissions/requestApproval",
            @params = new { threadId = Chat, turnId = ActiveTurn, itemId = NativeItem, cwd = @"C:\fixture", startedAtMs = 1, permissions }
        }, ApiJson.Wire);

    [Theory(Timeout = 30000)]
    [InlineData("Allow once", "accept", "command", "decline")]
    [InlineData("Decline", "decline", "command", "decline")]
    [InlineData("Allow once", "accept", "command", "cancel")]
    [InlineData("Cancel turn", "cancel", "command", "cancel")]
    [InlineData("Allow once", "accept", "humanCommand", "decline")]
    [InlineData("Decline", "decline", "humanCommand", "decline")]
    [InlineData("Allow once", "accept", "network", "cancel")]
    [InlineData("Cancel turn", "cancel", "network", "cancel")]
    public async Task SharedCommandApprovalShowsFullActionAndSendsOnlyAnOfferedOneTimeDecision(
        string choice, string decision, string kind, string rejection)
    {
        var ct = TestContext.Current.CancellationToken;
        using var profile = new TestDirectory();
        const string gitCommand = "git ls-remote https://example.invalid/approval-fixture.git HEAD";
        const string command = "\"C:\\\\Windows\\\\System32\\\\WindowsPowerShell\\\\v1.0\\\\powershell.exe\" -Command '" + gitCommand + "'";
        const string cwd = "F:\\work";
        var network = kind == "network";
        var human = kind == "humanCommand";
        var escalated = !human && !network && rejection == "cancel";
        string[]? amendment = escalated ? ["git", "ls-remote", "https://example.invalid/approval-fixture.git", "HEAD"] : null;
        object[] decisions = amendment is null
            ? human ? ["accept", "decline", "cancel"] : ["accept", "acceptForSession", rejection]
            : ["accept", new { acceptWithExecpolicyAmendment = new { execpolicy_amendment = amendment } }, "cancel"];
        await using var peer = new PendingQuestionPeer(profile.Root)
        {
            ActiveFlags = ["waitingOnApproval"],
            ApprovalFrame = CommandRequest(network ? null : command, network ? null : cwd, decisions,
                network ? "command" : kind, human ? "fixture-approval" : null,
                network ? new { host = "github.com", protocol = "https" } : null,
                human || escalated ? "Check the remote branch tip." : null, amendment)
        };
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone();
        using var client = phone;
        using var attachment = await client.PostAsJsonAsync(ObserveRoute, new { turnId = ActiveTurn }, ct);
        Assert.Equal(HttpStatusCode.NoContent, attachment.StatusCode);
        await peer.DrainNativeRead(ct);
        var page = await GetQuestions(client, ct);
        var question = Assert.Single(page.GetProperty("questions").EnumerateArray());
        Assert.StartsWith("native-command-approval:", question.GetProperty("id").GetString()!, StringComparison.Ordinal);
        Assert.True(question.GetProperty("choicesOnly").GetBoolean());
        var prompt = question.GetProperty("question").GetString()!;
        if (network)
        {
            Assert.Contains("Host\ngithub.com", prompt, StringComparison.Ordinal);
            Assert.Contains("Protocol\nhttps", prompt, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("Working directory\n" + cwd, prompt, StringComparison.Ordinal);
            Assert.EndsWith("Command\n" + command, prompt, StringComparison.Ordinal);
        }
        if (human || escalated) Assert.Contains("Check the remote branch tip.", prompt, StringComparison.Ordinal);
        if (human) Assert.True(peer.InitializeCapabilities.GetProperty("requiredHumanApproval").GetBoolean());
        Assert.Equal(new[] { "Allow once", rejection == "cancel" ? "Cancel turn" : "Decline" },
            question.GetProperty("options").EnumerateArray().Select(row => row.GetString()));
        var answer = new AnswerRequest(Guid.NewGuid().ToString(), question.GetProperty("id").GetString()!, ActiveTurn, choice);
        using var invalid = await client.PostAsJsonAsync(AnswerRoute,
            answer with { OperationId = Guid.NewGuid().ToString(), Answer = "acceptForSession" }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));

        var unoffered = rejection == "cancel" ? "Decline" : "Cancel turn";
        using var rejected = await client.PostAsJsonAsync(AnswerRoute,
            answer with { OperationId = Guid.NewGuid().ToString(), Answer = unoffered }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));

        var posting = client.PostAsJsonAsync(AnswerRoute, answer, ct);
        var reply = await peer.Stream.Replies.Reader.ReadAsync(ct);
        Assert.Equal(ApprovalRequestId, reply.GetProperty("id").GetInt64());
        Assert.False(reply.TryGetProperty("method", out _));
        Assert.Equal(decision, reply.GetProperty("result").GetProperty("decision").GetString());
        Assert.Single(reply.GetProperty("result").EnumerateObject());
        peer.ResolveRequest(ApprovalRequestId);
        using var response = await posting;
        response.EnsureSuccessStatusCode();
        var outcome = await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct);
        Assert.NotNull(outcome);
        Assert.Equal(CommandState.Uncertain, outcome.Status);
        using var retry = await client.PostAsJsonAsync(AnswerRoute, answer, ct);
        Assert.Equal(outcome, await retry.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));
        Assert.DoesNotContain("turn/steer", peer.Stream.Methods);
        Assert.DoesNotContain("turn/start", peer.Stream.Methods);
    }

    [Theory(Timeout = 30000)]
    [InlineData("command", "acceptForSession")]
    [InlineData("writeStdin", "accept")]
    [InlineData("humanCommand", "accept")]
    public async Task SharedCommandApprovalWithoutACompleteOneTimeChoiceStaysPending(string kind, string offered)
    {
        var ct = TestContext.Current.CancellationToken;
        using var profile = new TestDirectory();
        await using var peer = new PendingQuestionPeer(profile.Root)
        {
            ActiveFlags = ["waitingOnApproval"], ApprovalFrame = CommandRequest("echo quiet", "/fixture", [offered, "decline"], kind)
        };
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone();
        using var client = phone;
        using var attached = await client.PostAsJsonAsync(ObserveRoute, new { turnId = ActiveTurn }, ct);
        Assert.Equal(HttpStatusCode.NoContent, attached.StatusCode);
        await peer.DrainNativeRead(ct);
        var page = await GetQuestions(client, ct);
        Assert.Equal(ActiveTurn, page.GetProperty("pendingNativeTurnId").GetString());
        Assert.True(page.GetProperty("pendingNativeApproval").GetBoolean());
        Assert.Empty(page.GetProperty("questions").EnumerateArray());
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));
    }

    private static string CommandRequest(string? command, string? cwd, object[] availableDecisions, string kind = "command",
        string? approvalId = null, object? networkApprovalContext = null, string? reason = null,
        string[]? proposedExecpolicyAmendment = null) =>
        JsonSerializer.Serialize(new
        {
            id = ApprovalRequestId, method = "item/commandExecution/requestApproval",
            @params = new { threadId = Chat, turnId = ActiveTurn, itemId = NativeItem, startedAtMs = 1, kind, cwd, command,
                availableDecisions, approvalId, networkApprovalContext, reason, proposedExecpolicyAmendment }
        }, ApiJson.Wire);

    private static string ApprovalRequest(string mode = "form", string kind = "mcp_tool_call", bool requiresInput = false) =>
        JsonSerializer.Serialize(new
        {
            id = ApprovalRequestId,
            method = "mcpServer/elicitation/request",
            @params = new
            {
                threadId = Chat, turnId = ActiveTurn, serverName = "fixture", mode, message = "Allow this synthetic tool?",
                requestedSchema = new { type = "object", properties = new { } },
                _meta = new
                {
                    codex_approval_kind = kind, tool_name = "prompt_choice", codex_requires_user_input = requiresInput,
                    tool_params_display = new[] { new { name = "scenario", display_name = "Scenario", value = "fixture" } },
                    persist = new[] { "session", "always" }
                }
            }
        }, ApiJson.Wire);

    // The local computer-use consent has no tool_name. Replace its app identity with a synthetic one.
    private static string ComputerUseApprovalRequest(string server = "cua_repl", string connector = "Computer Use", bool sensitive = false,
        string? persistence = SessionAndAlways, string? connectorId = null)
    {
        var metadata = new Dictionary<string, object>
        {
            ["codex_approval_kind"] = "mcp_tool_call",
            ["connector_name"] = connector,
            ["tool_params_display"] = new[] { new { name = "App", value = "Example Browser" } },
            ["riskLevel"] = "low"
        };
        if (connectorId is not null)
        {
            metadata["connector_id"] = connectorId;
            metadata["tool_params"] = new { app = "PRIVATE_APP_IDENTIFIER" };
        }
        if (persistence is not null) metadata["persist"] = JsonSerializer.Deserialize<JsonElement>(persistence);
        if (sensitive) metadata["codex_sensitive_action"] = true;
        return JsonSerializer.Serialize(new
        {
            id = ApprovalRequestId,
            method = "mcpServer/elicitation/request",
            @params = new
            {
                threadId = Chat, turnId = ActiveTurn, serverName = server, mode = "form",
                message = "Allow access to Example Browser?",
                requestedSchema = new { type = "object", properties = new { } },
                _meta = metadata
            }
        }, ApiJson.Wire);
    }

    [Fact(Timeout = 30000)]
    public async Task DesktopAnswerObservedBeforeDispatchPreventsAnyNativeReply()
    {
        var ct = TestContext.Current.CancellationToken;
        using var profile = new TestDirectory();
        await using var peer = new PendingQuestionPeer(profile.Root);
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone();
        using var client = phone;
        using var attachment = await client.PostAsJsonAsync(ObserveRoute, new { turnId = ActiveTurn }, ct);
        Assert.Equal(HttpStatusCode.NoContent, attachment.StatusCode);
        var question = Assert.Single((await GetQuestions(client, ct)).GetProperty("questions").EnumerateArray());

        peer.Resolve();
        await peer.DrainNativeRead(ct);
        var request = new AnswerRequest(Guid.NewGuid().ToString(), question.GetProperty("id").GetString()!, ActiveTurn, "Beta");
        using var stale = await client.PostAsJsonAsync(AnswerRoute, request, ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));
        var after = await GetQuestions(client, ct);
        Assert.False(after.TryGetProperty("pendingNativeTurnId", out _));
        Assert.Empty(after.GetProperty("questions").EnumerateArray());
        Assert.Equal(1, peer.Stream.Methods.Count(method => method == "thread/resume"));
    }

    [Theory(Timeout = 35000)]
    [InlineData("Beta", ActiveTurn, NativeItem, null, null, false, CommandState.Accepted)]
    [InlineData("Alpha", ActiveTurn, NativeItem, null, null, false, CommandState.Uncertain)]
    [InlineData("Beta", "other-turn", NativeItem, null, null, false, CommandState.Uncertain)]
    [InlineData("Beta", ActiveTurn, "other-call", null, null, false, CommandState.Uncertain)]
    [InlineData("Beta", ActiveTurn, CodeModeItem, Prompt + "\nBeta: Second", null, false, CommandState.Accepted)]
    [InlineData("Beta", ActiveTurn, CodeModeItem, Prompt + "\nBeta: ", null, true, CommandState.Accepted)]
    [InlineData("Alpha", ActiveTurn, CodeModeItem, Prompt + "\nAlpha: First", null, false, CommandState.Uncertain)]
    [InlineData("Beta", "other-turn", CodeModeItem, Prompt + "\nBeta: Second", null, false, CommandState.Uncertain)]
    [InlineData("Beta", ActiveTurn, "call_outer_code_mode", Prompt + "\nBeta: Second", null, false, CommandState.Uncertain)]
    [InlineData("Beta", ActiveTurn, CodeModeItem, "Different question\nBeta: Second", null, false, CommandState.Uncertain)]
    [InlineData("Beta", ActiveTurn, NativeItem, Prompt + "\nBeta: Second", "Beta", false, CommandState.Accepted)]
    [InlineData("Beta", ActiveTurn, NativeItem, Prompt + "\nBeta: Second", "Alpha", false, CommandState.Uncertain)]
    public async Task AnswerRequiresExactStoredChoiceAndJournalReplayNeverWritesAgain(
        string storedChoice, string storedTurn, string storedItem, string? retainedQuestion, string? directChoice,
        bool emptyDescription, CommandState expected)
    {
        var ct = TestContext.Current.CancellationToken;
        using var profile = new TestDirectory();
        await using var peer = new PendingQuestionPeer(profile.Root)
        {
            RequestItem = retainedQuestion is not null && directChoice is null ? CodeModeItem : NativeItem,
            BetaDescription = emptyDescription ? "" : "Second"
        };
        await peer.InitializeRollout(ct);
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone();
        using var client = phone;

        using var attachment = await client.PostAsJsonAsync(ObserveRoute, new { turnId = ActiveTurn }, ct);
        Assert.Equal(HttpStatusCode.NoContent, attachment.StatusCode);
        var page = await GetQuestions(client, ct);
        var question = Assert.Single(page.GetProperty("questions").EnumerateArray());
        var questionId = question.GetProperty("id").GetString()!;

        var invalid = new AnswerRequest(Guid.NewGuid().ToString(), questionId, ActiveTurn, "Beta\n\nunrequested free text");
        using var rejected = await client.PostAsJsonAsync(AnswerRoute, invalid, ct);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));

        var request = new AnswerRequest(Guid.NewGuid().ToString(), questionId, ActiveTurn, "Beta");
        var posting = client.PostAsJsonAsync(AnswerRoute, request, ct);
        var sent = await peer.Stream.Replies.Reader.ReadAsync(ct);
        Assert.Equal(JsonValueKind.String, sent.GetProperty("id").ValueKind);
        Assert.Equal(RequestId, sent.GetProperty("id").GetString());
        Assert.False(sent.TryGetProperty("method", out _));
        var resultAnswers = sent.GetProperty("result").GetProperty("answers");
        Assert.Equal(NativeQuestion, Assert.Single(resultAnswers.EnumerateObject()).Name);
        Assert.Equal("Beta", Assert.Single(resultAnswers.GetProperty(NativeQuestion).GetProperty("answers").EnumerateArray()).GetString());
        peer.Resolve();
        if (retainedQuestion is null)
            await peer.SaveChoice(storedTurn, storedItem, storedChoice, ct);
        else
            await peer.SaveRetainedChoice(storedTurn, storedItem, retainedQuestion, storedChoice, directChoice, ct);

        using var response = await posting;
        response.EnsureSuccessStatusCode();
        var outcome = await response.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct);
        Assert.NotNull(outcome);
        Assert.Equal(expected, outcome.Status);
        Assert.Equal(request.OperationId, outcome.OperationId);
        Assert.Equal(CommandAction.Answer, outcome.Action);
        using var replay = await client.PostAsJsonAsync(AnswerRoute, request, ct);
        replay.EnsureSuccessStatusCode();
        Assert.Equal(outcome, await replay.Content.ReadFromJsonAsync<CommandResult>(ApiJson.Wire, ct));
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));
        Assert.Equal(1, peer.Stream.Methods.Count(method => method == "thread/resume"));
        Assert.DoesNotContain("turn/start", peer.Stream.Methods);
        Assert.DoesNotContain("turn/steer", peer.Stream.Methods);
    }

    [Fact(Timeout = 30000)]
    public async Task NativeQuestionPushIdentityIsReadOnlyAndRetiresWhenTheOwnerAnswers()
    {
        var ct = TestContext.Current.CancellationToken;
        using var profile = new TestDirectory();
        await using var peer = new PendingQuestionPeer(profile.Root);
        await using var fixture = new ServerFixture { OverrideSource = peer.Source };
        var (phone, _) = await fixture.Phone();
        using var client = phone;
        var epoch = await peer.Source.IdentityAsync(ct);

        var beforeAttachment = await peer.Source.ReadFreshPushQuestionsAsync(Chat, epoch, ct);
        Assert.Empty(beforeAttachment.Page.Questions);
        Assert.DoesNotContain("thread/resume", peer.Stream.Methods);

        using var attachment = await client.PostAsJsonAsync(ObserveRoute, new { turnId = ActiveTurn }, ct);
        Assert.Equal(HttpStatusCode.NoContent, attachment.StatusCode);
        var proof = await peer.Source.ReadFreshPushQuestionsAsync(Chat, epoch, ct);
        var question = Assert.Single(proof.Page.Questions);
        var identity = Assert.IsType<Func<PendingQuestion, string?>>(proof.CurrentNativeEventId);
        Assert.Matches("^[0-9a-f]{64}$", identity(question)!);
        Assert.Null(identity(question with { TurnId = "different-turn" }));
        Assert.Equal(1, peer.Stream.Methods.Count(method => method == "thread/resume"));

        peer.Resolve();
        await peer.DrainNativeRead(ct);
        Assert.Null(identity(question));
        Assert.False(peer.Stream.Replies.Reader.TryRead(out _));
    }

    private static async Task<JsonElement> GetQuestions(HttpClient client, CancellationToken ct)
    {
        using var response = await client.GetAsync(QuestionsRoute, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiJson.Wire, ct);
    }

    private sealed class PendingQuestionPeer : IAsyncDisposable
    {
        private readonly NativeRpc rpc;
        private readonly string path;
        private readonly NativeSourceContext context;
        internal NativeCodexSource Source { get; }
        internal FixtureRpcFactory Connections { get; } = new();
        internal FixtureRpcTransport Stream => Connections.Connections.Single();
        internal string[] ActiveFlags { get; set; } = ["waitingOnUserInput"];
        internal string? ApprovalFrame { get; init; }
        internal JsonElement InitializeCapabilities { get; private set; }
        internal string RequestItem { get; init; } = NativeItem;
        internal string BetaDescription { get; init; } = "Second";

        internal PendingQuestionPeer(string profile)
        {
            path = Path.Combine(profile, "sessions", "2026", "11", "27", "rollout-2026-11-27-fixture.jsonl");
            Connections.Create = () =>
            {
                var transport = new FixtureRpcTransport { UserAgent = "codex/0.172.0 fixture" };
                transport.OnSend = request => Reply(transport, request);
                return transport;
            };
            var clock = TimeProvider.System;
            rpc = new(Connections, clock, preserveUnhandledServerRequests: true);
            var observations = new SessionThreadObservations(rpc);
            context = new(rpc, observations);
            var shared = new SharedNativeQuestions(context, rpc, new NativeStoredContext(profile));
            var questions = new NativeQuestions(context, observations, clock, sharedInput: shared);
            var answers = new NativeQuestionAnswers(context, questions, sharedInput: shared);
            Source = new(context, observations, clock, questions: questions, answers: answers);
        }

        private void Reply(FixtureRpcTransport transport, JsonElement request)
        {
            var thread = new { id = Chat, path, name = "Synthetic", status = new { type = "active", activeFlags = ActiveFlags } };
            switch (request.GetProperty("method").GetString())
            {
                case "initialize":
                    InitializeCapabilities = request.GetProperty("params").GetProperty("capabilities").Clone();
                    return;
                case "initialized":
                    return;
                case "account/read":
                    transport.Reply(request, new { account = new { type = "chatgpt", id = "fixture-user", email = "fixture@example.invalid" } });
                    return;
                case "thread/read":
                    transport.Reply(request, new { thread });
                    return;
                case "thread/turns/list":
                    transport.Reply(request, new { data = new[] { new { id = ActiveTurn, status = "inProgress", items = Array.Empty<object>() } }, nextCursor = (string?)null });
                    return;
                case "thread/items/list":
                    transport.Reply(request, new { data = Array.Empty<object>(), nextCursor = (string?)null });
                    return;
                case "thread/resume":
                    transport.Reply(request, new { thread, model = "fixture-model" });
                    if (ApprovalFrame is not null)
                    {
                        transport.Feed(ApprovalFrame);
                        return;
                    }
                    var questions = new[]
                    {
                        new
                        {
                            id = NativeQuestion, header = "Fixture", question = Prompt, isOther = false, isSecret = false,
                            options = new[] { new { label = "Alpha", description = "First" }, new { label = "Beta", description = BetaDescription } }
                        }
                    };
                    transport.Feed(JsonSerializer.Serialize(new
                    {
                        id = RequestId, method = "item/tool/requestUserInput",
                        @params = new { threadId = Chat, turnId = ActiveTurn, itemId = RequestItem, isBlocking = true, questions }
                    }, ApiJson.Wire));
                    return;
                default:
                    throw new InvalidOperationException("Unexpected RPC in the isolated shared question fixture.");
            }
        }

        internal void Resolve()
        {
            ActiveFlags = [];
            ResolveRequest(RequestId);
        }

        internal void ResolveRequest(object requestId)
        {
            Stream.Feed(JsonSerializer.Serialize(new
            {
                method = "serverRequest/resolved", @params = new { threadId = Chat, requestId }
            }, ApiJson.Wire));
        }

        internal Task InitializeRollout(CancellationToken ct)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return File.WriteAllLinesAsync(path, [JsonSerializer.Serialize(new { type = "session_meta", payload = new { id = Chat } })], ct);
        }

        internal Task SaveChoice(string turnId, string itemId, string choice, CancellationToken ct)
        {
            var start = JsonSerializer.Serialize(new { type = "event_msg", payload = new { type = "task_started", turn_id = turnId } });
            return File.AppendAllLinesAsync(path, [start, DirectChoice(itemId, choice)], ct);
        }

        internal Task SaveRetainedChoice(string turnId, string itemId, string question, string answer, string? directChoice,
            CancellationToken ct)
        {
            var start = JsonSerializer.Serialize(new { type = "event_msg", payload = new { type = "task_started", turn_id = turnId } });
            var retained = JsonSerializer.Serialize(new
            {
                type = "retained_context",
                payload = new
                {
                    type = "verified_answer", turn_id = turnId, call_id = itemId, acceptance_order = 1,
                    questions = new[] { new { question, answer } }
                }
            });
            return File.AppendAllLinesAsync(path, directChoice is null ? [start, retained] :
                [start, retained, DirectChoice(itemId, directChoice)], ct);
        }

        private static string DirectChoice(string itemId, string choice)
        {
            var output = JsonSerializer.Serialize(new { answers = new Dictionary<string, object> { [NativeQuestion] = new { answers = new[] { choice } } } });
            return JsonSerializer.Serialize(new { type = "response_item", payload = new { type = "function_call_output", call_id = itemId, output } });
        }

        internal Task<JsonElement> ReadResume(CancellationToken ct) => Stream.Next("thread/resume", ct);
        internal Task<JsonElement> DrainNativeRead(CancellationToken ct) => rpc.ReadAsync("account/read", new { refreshToken = false }, ct);
        public ValueTask DisposeAsync() => Source.DisposeAsync();
    }
}
