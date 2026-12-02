using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Chats;
using Xunit;

namespace CodexMobile.Tests;

public sealed class LocalCodexLbRpcTests
{
    private const string Route = "https://gateway.example.invalid/v1";
    private static readonly string CodexHome = Path.GetFullPath("codex-home-fixture");
    private static readonly HostIdentity Host = new(1, "host-fixture", "pairing-fixture");
    private static readonly JsonElement NoChatGpt = JsonSerializer.Deserialize<JsonElement>("""{"requiresOpenaiAuth":false,"account":null}""");

    [Fact]
    public async Task AccountlessSourceRechecksProviderAndNeverRequestsOrReturnsChatGptCredentials()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new AccountClock();
        var credentials = new FixtureAccountSource(clock);
        var route = Route;
        var host = Host;
        var factory = Serving(() => Providers(route), codexHome: CodexHome + Path.DirectorySeparatorChar);
        await using var refreshes = new NativeRefreshCache(clock);
        await using var rpc = new NativeRpc(factory, clock, localAccount: new(credentials, refreshes),
            preserveUnhandledServerRequests: true, localCodexLb: new(CodexHome, () => host));

        await rpc.SynchronizeAccountAsync(ct);
        Assert.Empty(factory.Connections);
        var first = await rpc.ReadAccountAsync(ct);
        var transport = Assert.Single(factory.Connections);
        Assert.Null(first.AccountId);
        Assert.True(first.VerifiedLocalCodexLb);
        Assert.True(first.IsCurrent);
        Assert.Matches("^[0-9a-f]{24}$", first.Epoch);
        Assert.Equal(new[] { "initialize", "initialized", "modelProvider/list", "account/read", "modelProvider/list" }, transport.Methods);

        transport.Feed("""{"id":"native-refresh","method":"account/chatgptAuthTokens/refresh","params":{}}""");
        Assert.Equal(first.Epoch, await rpc.IdentityAsync(ct));
        Assert.False(transport.Replies.Reader.TryRead(out _));
        var dictation = await Assert.ThrowsAsync<ApiFault>(() => rpc.DictationAuthAsync(first.Generation, ct));
        Assert.Equal("codex_dictation_unavailable", dictation.Code);
        Assert.Equal(0, credentials.Reads);
        Assert.DoesNotContain("getAuthStatus", transport.Methods);
        Assert.DoesNotContain("account/login/start", transport.Methods);

        route = "https://different.example.invalid/v1";
        var changedRoute = await rpc.IdentityAsync(ct);
        Assert.NotEqual(first.Epoch, changedRoute);
        host = host with { ServerId = "different-host" };
        Assert.NotEqual(changedRoute, await rpc.IdentityAsync(ct));
    }

    [Fact]
    public async Task VerifiedAccountlessRendererMarkerFencesExactAliasWritesAndReadback()
    {
        const string marker = "signed-out";
        const string replacement = "another-local-renderer";
        var ct = TestContext.Current.CancellationToken;
        var clock = new AccountClock();
        var hasTurn = false;
        var factory = Serving(() => Providers(Route), command: request => request.GetProperty("method").GetString() switch
        {
            "project/list" => new { data = new[] { new { id = "native", name = "Native fixture",
                metadata = new Dictionary<string, string> { ["codex.localProjectId"] = "legacy" } } } },
            "thread/read" => new { thread = new { id = "created", projectId = "native", ephemeral = false, archived = false } },
            "thread/turns/list" => new { data = hasTurn ? new[] { new { id = "turn" } } : [] },
            _ => throw new InvalidOperationException("Unexpected native RPC in the project test.")
        });
        var rpc = new NativeRpc(factory, clock, localCodexLb: new(CodexHome, () => Host));
        await using var context = new NativeSourceContext(rpc, new SessionThreadObservations(rpc));
        var state = new CatalogState(CodexHome) { Saved = Slot(marker) };
        var documents = new MemoryDocuments();
        var tools = new MembershipTools(state) { Displayed = new(null) };
        await using var memberships = new DesktopProjectMemberships(context, state, documents, tools, clock, runWorker: false);
        var epoch = await context.IdentityAsync(ct);
        var scope = context.Capture(epoch);
        Assert.True(scope.VerifiedLocalCodexLb);
        Assert.Null(scope.AccountId);
        var target = await memberships.PrepareAsync(scope, "native", "legacy", ct);
        Assert.Matches("^[0-9a-f]{64}$", target.DesktopOwner!);
        Assert.NotEqual(marker, target.DesktopOwner);
        await memberships.RecordAsync(scope, target, "created", Guid.NewGuid().ToString(),
            new CommandContext(epoch, "device", () => Task.CompletedTask, () => { }), ct);
        Assert.DoesNotContain(marker, System.Text.Encoding.UTF8.GetString(documents.Data[DesktopProjectMemberships.DocumentPath]), StringComparison.Ordinal);
        await memberships.SynchronizeAsync(ct);
        Assert.Equal(0, tools.Writes);

        hasTurn = true;
        tools.BeforeAdmission = () => state.Saved = Slot(replacement);
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => memberships.SynchronizeAsync(ct))).Code);
        Assert.Equal(0, tools.Writes);
        Assert.False(Assert.Single(Rows()).GetProperty("dispatched").GetBoolean());

        tools.BeforeAdmission = null;
        state.Saved = Slot(marker);
        await memberships.SynchronizeAsync(ct);
        Assert.Equal(1, tools.Writes);
        var dispatched = Assert.Single(Rows());
        Assert.True(dispatched.GetProperty("dispatched").GetBoolean());
        Assert.Equal(target.DesktopOwner, dispatched.GetProperty("desktopOwner").GetString());

        tools.Displayed = new("legacy");
        tools.BeforeAssignmentRead = () => state.Saved = Slot(replacement);
        await memberships.SynchronizeAsync(ct);
        Assert.Single(Rows());
        tools.BeforeAssignmentRead = null;
        state.Saved = Slot(marker);
        await using var reopened = new DesktopProjectMemberships(context, state, documents, tools, clock, runWorker: false);
        await reopened.SynchronizeAsync(ct);
        Assert.Empty(Rows());
        Assert.Equal(1, tools.Writes);

        JsonElement[] Rows()
        {
            using var document = JsonDocument.Parse(documents.Data[DesktopProjectMemberships.DocumentPath]);
            return document.RootElement.GetProperty("rows").EnumerateArray().Select(row => row.Clone()).ToArray();
        }
    }

    [Fact]
    public async Task AccountlessAliasOwnerDoesNotAcceptCloudEvidenceMalformedSlotsOrUnverifiedNullAccount()
    {
        const string marker = "signed-out";
        var ct = TestContext.Current.CancellationToken;
        var rpc = new NativeRpc(Serving(() => Providers(Route)), new AccountClock(), localCodexLb: new(CodexHome, () => Host));
        await using var context = new NativeSourceContext(rpc, new SessionThreadObservations(rpc));
        var scope = context.Capture(await context.IdentityAsync(ct));
        var aliases = new Dictionary<string, string> { ["legacy"] = "native" };
        var current = Slot(marker);
        Assert.NotNull(DesktopProjectIdentity.ResolveAlias(current, "native", "legacy", aliases, scope));
        Assert.Null(DesktopProjectIdentity.ResolveAlias(current, "native", "legacy", new Dictionary<string, string>(), scope));

        await using var ordinary = new NativeSourcePeer
        {
            AccountOverride = JsonSerializer.Deserialize<JsonElement>("""{"account":{"email":"ordinary@example.invalid","type":"chatgpt"}}""")
        };
        var unqualified = ordinary.Context.Capture(await ordinary.Context.IdentityAsync(ct));
        Assert.Null(unqualified.AccountId);
        Assert.False(unqualified.VerifiedLocalCodexLb);
        Assert.Null(DesktopProjectIdentity.ResolveAlias(current, "native", "legacy", aliases, unqualified));

        var denied = new Action<JsonObject>[]
        {
            state => state["electron-renderer-content-owner"] = null,
            state => state["electron-renderer-content-owner"] = "other-slot",
            state => state.Remove("electron-owner-atoms:" + marker),
            state => state["electron-owner-atoms:" + marker] = new JsonArray(),
            state => state["electron-owner-atoms:" + marker] = new JsonObject { ["local-document-identity"] = new JsonObject() },
            state => state["electron-owner-atoms:" + marker] = new JsonObject { ["local-document-identity"] = new JsonObject { ["userId"] = "u", ["accountId"] = "a" } },
            state => state["electron-account-renderer-state-v1"] = new JsonObject { ["owner"] = null },
            state => state["electron-persisted-atom-state"] = new JsonObject { ["local-document-identity"] = null }
        };
        foreach (var change in denied)
        {
            var saved = JsonNode.Parse(current.GetRawText())!.AsObject();
            change(saved);
            Assert.Null(DesktopProjectIdentity.ResolveAlias(JsonSerializer.SerializeToElement(saved), "native", "legacy", aliases, scope));
        }
    }

    private static JsonElement Slot(string marker) => JsonSerializer.SerializeToElement(new JsonObject
    {
        ["local-projects"] = new JsonObject(),
        ["electron-renderer-content-owner"] = marker,
        ["electron-owner-atoms:" + marker] = new JsonObject()
    });

    [Theory]
    [InlineData("openai", "CODEXLB_API_KEY", Route, false)]
    [InlineData("codex-lb", "DIFFERENT_KEY", Route, false)]
    [InlineData("codex-lb", "CODEXLB_API_KEY", "https://user:secret@gateway.example.invalid/v1", false)]
    [InlineData("codex-lb", "CODEXLB_API_KEY", Route, true)]
    public async Task UnknownOrChatGptBackedProviderFailsWithoutFallback(string provider, string key, string route, bool requiresOpenaiAuth)
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = Serving(() => Providers(route, provider, key), account: requiresOpenaiAuth
            ? JsonSerializer.Deserialize<JsonElement>("""{"requiresOpenaiAuth":true,"account":null}""") : NoChatGpt);
        await using var rpc = new NativeRpc(factory, new AccountClock(), localCodexLb: new(CodexHome, () => Host));
        var rejected = await Assert.ThrowsAsync<ApiFault>(() => rpc.ReadAccountAsync(ct));
        Assert.Equal("codex_lb_provider_unverified", rejected.Code);
        Assert.DoesNotContain("secret", rejected.Message);
        var methods = Assert.Single(factory.Connections).Methods;
        Assert.DoesNotContain("account/login/start", methods);
        Assert.DoesNotContain("getAuthStatus", methods);
    }

    [Fact]
    public async Task RejectsDifferentHomeAndDetectsRouteChangeDuringProof()
    {
        var ct = TestContext.Current.CancellationToken;
        var foreign = Serving(() => Providers(Route), codexHome: CodexHome + "-different");
        await using var wrongHomeRpc = new NativeRpc(foreign, new AccountClock(), localCodexLb: new(CodexHome, () => Host));
        Assert.Equal("codex_lb_home_mismatch", (await Assert.ThrowsAsync<ApiFault>(() => wrongHomeRpc.ReadAccountAsync(ct))).Code);
        Assert.Equal(new[] { "initialize" }, Assert.Single(foreign.Connections).Methods);

        var reads = 0;
        var factory = Serving(() => Providers(++reads == 1 ? Route : "https://changed.example.invalid/v1"));
        await using var changedRouteRpc = new NativeRpc(factory, new AccountClock(), localCodexLb: new(CodexHome, () => Host));
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => changedRouteRpc.ReadAccountAsync(ct))).Code);
    }

    [Fact]
    public async Task PinsNewThreadsAndAllowsModelActionsOnlyForAttestedThreadIds()
    {
        var ct = TestContext.Current.CancellationToken;
        var provider = "codex-lb";
        var factory = Serving(() => Providers(Route), command: request =>
        {
            var parameters = request.GetProperty("params");
            return request.GetProperty("method").GetString() switch
            {
                "thread/start" or "thread/resume" =>
                    new { thread = new { id = "thread", modelProvider = parameters.GetProperty("modelProvider").GetString() } },
                "thread/read" => ReadThread(parameters),
                "turn/start" => new { turn = new { id = "turn" } },
                _ => throw new InvalidOperationException("Unexpected native RPC in codex-lb thread test.")
            };
        });
        object ReadThread(JsonElement parameters)
        {
            Assert.False(parameters.GetProperty("includeTurns").GetBoolean());
            return new { thread = new { id = "thread", modelProvider = provider, ephemeral = true } };
        }
        await using var rpc = new NativeRpc(factory, new AccountClock(), preserveUnhandledServerRequests: true,
            localCodexLb: new(CodexHome, () => Host));
        var identity = await rpc.ReadAccountAsync(ct);
        var started = await rpc.CommandAsync(NativeCommand.CreateThread, new { ephemeral = true }, ct, identity.Generation);
        Assert.Equal("codex-lb", started.GetProperty("thread").GetProperty("modelProvider").GetString());
        var overridden = await Assert.ThrowsAsync<ApiFault>(() => rpc.CommandAsync(NativeCommand.ResumeThread,
            new { threadId = "thread", modelProvider = "openai" }, ct, identity.Generation));
        Assert.Equal("codex_lb_thread_provider_unverified", overridden.Code);
        var configOverride = await Assert.ThrowsAsync<ApiFault>(() => rpc.CommandAsync(NativeCommand.CreateThread,
            new { config = new Dictionary<string, string> { ["model_providers.codex-lb.base_url"] = "https://other.example.invalid" } }, ct, identity.Generation));
        Assert.Equal("codex_lb_thread_provider_unverified", configOverride.Code);
        await rpc.CommandAsync(NativeCommand.ResumeThread, new { threadId = "thread" }, ct, identity.Generation);
        await rpc.CommandAsync(NativeCommand.StartTurn, new { threadId = "thread", input = Array.Empty<object>() }, ct, identity.Generation);

        provider = "openai";
        var passive = await rpc.ReadAsync("thread/read", new { threadId = "thread", includeTurns = false }, ct, identity.Generation);
        Assert.Equal("openai", passive.GetProperty("thread").GetProperty("modelProvider").GetString());
        foreach (var command in new[] { NativeCommand.StartTurn, NativeCommand.SteerTurn, NativeCommand.StartQueuedTurn })
        {
            var rejected = await Assert.ThrowsAsync<ApiFault>(() => rpc.CommandAsync(command, new { threadId = "thread" }, ct, identity.Generation));
            Assert.Equal("codex_lb_thread_provider_unverified", rejected.Code);
        }
        var transport = Assert.Single(factory.Connections);
        var confirmation = new NativePendingConfirmation(identity.Generation, JsonSerializer.SerializeToElement(1), "thread", "turn", "confirm", "hash");
        var blockedReply = await Assert.ThrowsAsync<ApiFault>(() => rpc.ReplyConfirmationAsync(confirmation, true, () => { }, ct));
        Assert.Equal("codex_lb_thread_provider_unverified", blockedReply.Code);
        Assert.False(transport.Replies.Reader.TryRead(out _));

        var methods = transport.Methods;
        Assert.Single(methods, method => method == "thread/start");
        Assert.Single(methods, method => method == "thread/resume");
        Assert.Single(methods, method => method == "turn/start");
        Assert.DoesNotContain("turn/steer", methods);
        Assert.DoesNotContain("thread/queue/start", methods);
    }

    private static object Providers(string route, string provider = "codex-lb", string key = "CODEXLB_API_KEY") => new
    {
        defaultProviderId = provider,
        canChangeDefault = true,
        data = new[] { new { id = "codex-lb", name = "codex-lb", baseUrl = route, canEdit = true,
            settings = new { type = "customGateway", auth = new { mode = "environmentVariable", envKey = key } } } }
    };

    private static FixtureRpcFactory Serving(Func<object> providers, string? codexHome = null, JsonElement? account = null,
        Func<JsonElement, object>? command = null) => new()
    {
        Create = () =>
        {
            var transport = new FixtureRpcTransport { HandshakeAutomatically = false };
            transport.OnSend = request =>
            {
                switch (request.GetProperty("method").GetString())
                {
                    case "initialize": transport.Reply(request, new { userAgent = "codex/0.172.0 fixture", codexHome = codexHome ?? CodexHome }); break;
                    case "initialized": break;
                    case "modelProvider/list":
                        Assert.Empty(request.GetProperty("params").EnumerateObject());
                        transport.Reply(request, providers());
                        break;
                    case "account/read":
                        Assert.False(request.GetProperty("params").GetProperty("refreshToken").GetBoolean());
                        transport.Reply(request, account ?? NoChatGpt);
                        break;
                    default:
                        if (command is null) throw new InvalidOperationException("Unexpected native RPC in codex-lb proof.");
                        transport.Reply(request, command(request));
                        break;
                }
            };
            return transport;
        }
    };
}
