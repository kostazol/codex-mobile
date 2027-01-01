using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Contracts;
using CodexMobile.Core;
using CodexMobile.Core.Commands;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Infrastructure.Codex.Chats;
using CodexMobile.Infrastructure.Codex.Composer;
using Xunit;

namespace CodexMobile.Tests;

public sealed class LocalCodexLbRpcTests
{
    private const string Route = "https://gateway.example.invalid/v1";
    private static readonly string CodexHome = Path.GetFullPath("codex-home-fixture");
    private static readonly HostIdentity Host = new(1, "host-fixture", "pairing-fixture");
    private static readonly JsonElement NoChatGpt = JsonSerializer.Deserialize<JsonElement>("""{"requiresOpenaiAuth":false,"account":null}""");

    [Theory]
    [InlineData(null, "CODEXLB_API_KEY=\"fixture-key\"", "fixture-key")]
    [InlineData("fixture-key", "export CODEXLB_API_KEY='fixture-key' # managed value", "fixture-key")]
    [InlineData("fixture-key", "UNRELATED_KEY=unrelated", "fixture-key")]
    [InlineData("fixture-key", "CODEXLB_API_KEY=different-key", null)]
    [InlineData(null, "CODEXLB_API_KEY=first\nCODEXLB_API_KEY=second", null)]
    [InlineData(null, "CODEXLB_API_KEY=${OTHER_KEY}", null)]
    public void KeyComesFromAnUnambiguousManagedProfileValue(string? environment, string file, string? expected)
    {
        Assert.Equal(expected, CodexLbKey.Select(environment, file));
    }

    [Theory]
    [InlineData("null", 24, 1, null)]
    [InlineData("0", 24, 1, false)]
    [InlineData("53", 0, 1, false)]
    [InlineData("53", 24, 0, false)]
    [InlineData("53", 24, 1, true)]
    public void ContinuationNeedsBothPoolWindowsAndTheExactKeyCounter(string primary, int secondary, int remaining, bool? allowed)
    {
        var source = JsonSerializer.Deserialize<JsonElement>($$"""
            {"account_pool_usage":{"primary":{{primary}},"secondary":{{secondary}}},"limits":[
              {"source":"api_key_limit","limit_type":"credits","limit_window":"5h","max_value":1,
               "remaining_value":1,"remaining_credits":"{{remaining}}","reset_at":"2026-11-08T12:00:00Z"},
              {"source":"aggregate","remaining_value":0}
            ]}
            """);
        var readiness = CodexLbUsage.ContinuationReadiness(source, "verified-key", 1);
        Assert.Equal(allowed, readiness.Allowed);
        Assert.Equal("verified-key", readiness.QuotaAuthority);
        Assert.Equal(primary == "53" && secondary == 24 && remaining == 0
            ? new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds() : (long?)null, readiness.ResetAt);
    }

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

    [Theory(Timeout = 30000)]
    [InlineData("/backend-api/codex", true)]
    [InlineData("/v1", false)]
    public async Task SessionStatusReadsKeyAndPoolQuotasFromTheVerifiedProvider(string basePath, bool hasPrimaryPool)
    {
        const string origin = "https://gateway.example.invalid:9443";
        const string key = "fixture-provider-key";
        const string reset = "2026-11-08T12:00:00Z";
        var ct = TestContext.Current.CancellationToken;
        var factory = Serving(() => Providers(origin + basePath), command: StatusThread);
        var requests = new List<(HttpMethod Method, Uri? Uri, string? Scheme, string? Key)>();
        using var http = new HttpClient(new UsageHandler((request, _) =>
        {
            requests.Add((request.Method, request.RequestUri, request.Headers.Authorization?.Scheme, request.Headers.Authorization?.Parameter));
            return Task.FromResult(UsageResponse($$"""
                {
                  "limits": [
                    {
                      "source": "api_key_limit", "limit_type": "credits", "limit_window": "5h",
                      "max_value": 1, "current_value": 0, "remaining_value": 1,
                      "current_credits": "0.625", "remaining_credits": "0.375",
                      "model_filter": null, "reset_at": "{{reset}}"
                    },
                    {
                      "source": "aggregate", "limit_type": "credits", "limit_window": "7d",
                      "max_value": 100, "current_value": 1, "remaining_value": 99,
                      "model_filter": "private-upstream-aggregate", "reset_at": "{{reset}}"
                    }
                  ],
                  "upstream_limits": [
                    {
                      "source": "aggregate", "limit_type": "credits", "limit_window": "5h",
                      "max_value": 100, "current_value": 1, "remaining_value": 99,
                      "model_filter": null, "reset_at": "{{reset}}"
                    }
                  ],
                  "account_pool_usage": { "primary": {{(hasPrimaryPool ? "83.25" : "null")}}, "secondary": 22.75 }
                }
                """));
        }));
        await using var bridge = StatusSource(factory, http, () => key);

        var status = await bridge.SessionStatusAsync("fixture", await bridge.IdentityAsync(ct), ct);

        var sent = Assert.Single(requests);
        Assert.Equal(HttpMethod.Get, sent.Method);
        Assert.Equal(new Uri(origin + "/v1/usage"), sent.Uri);
        Assert.Equal("Bearer", sent.Scheme);
        Assert.Equal(key, sent.Key);
        Assert.Null(status.LimitsUnavailableReason);
        Assert.False(status.Truncated);
        Assert.Equal(2, status.Limits.Length);
        var own = Assert.Single(status.Limits, bucket => bucket.Id.StartsWith("codex-lb-key-", StringComparison.Ordinal));
        var resetAt = new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        Assert.Equal(new LimitWindow(37.5, 300, resetAt), own.Primary ?? own.Secondary);
        var pool = Assert.Single(status.Limits, bucket => bucket.Id == "codex-lb-pool");
        Assert.Equal(hasPrimaryPool ? new LimitWindow(83.25, 300, null) : null, pool.Primary);
        Assert.Equal(new LimitWindow(22.75, 10080, null), pool.Secondary);
        var serialized = JsonSerializer.Serialize(status, ApiJson.Wire);
        Assert.DoesNotContain(key, serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("private-upstream-aggregate", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("account/rateLimits/read", Assert.Single(factory.Connections).Methods);
    }

    [Theory(Timeout = 30000)]
    [InlineData("https://gateway.example.invalid/unrecognized", "fixture-key")]
    [InlineData("http://gateway.example.invalid/v1", "fixture-key")]
    [InlineData(Route, null)]
    public async Task SessionStatusSkipsProviderQuotaWhenTheRouteOrKeyIsUnavailable(string route, string? key)
    {
        var ct = TestContext.Current.CancellationToken;
        var factory = Serving(() => Providers(route), command: StatusThread);
        var requests = 0;
        using var http = new HttpClient(new UsageHandler((_, _) =>
        {
            requests++;
            return Task.FromResult(UsageResponse("{}"));
        }));
        await using var bridge = StatusSource(factory, http, () => key);

        var status = await bridge.SessionStatusAsync("fixture", await bridge.IdentityAsync(ct), ct);

        Assert.Empty(status.Limits);
        Assert.NotNull(status.LimitsUnavailableReason);
        Assert.Equal(0, requests);
        Assert.DoesNotContain("account/rateLimits/read", Assert.Single(factory.Connections).Methods);
    }

    [Fact(Timeout = 30000)]
    public async Task SessionStatusRejectsAProviderQuotaReadThatOutlivesTheActiveProvider()
    {
        var ct = TestContext.Current.CancellationToken;
        var oauth = JsonSerializer.SerializeToElement(new { account = new { type = "chatgpt", id = "oauth-fixture" } });
        var account = oauth;
        var factory = Serving(() => Providers(Route), readAccount: () => account, command: request =>
        {
            if (request.GetProperty("method").GetString() != "account/rateLimits/read") return StatusThread(request);
            Assert.True(request.GetProperty("params").GetProperty("excludeResetCreditDetails").GetBoolean());
            return new
            {
                accountId = "oauth-fixture",
                rateLimits = new { limitId = "codex", primary = new { usedPercent = 25 } }
            };
        });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        using var http = new HttpClient(new UsageHandler(async (_, token) =>
        {
            requests++;
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            return UsageResponse("{}");
        }));
        await using var bridge = StatusSource(factory, http, () => "fixture-key", followAccountMode: true);

        var oauthEpoch = await bridge.IdentityAsync(ct);
        var first = await bridge.SessionStatusAsync("fixture", oauthEpoch, ct);
        Assert.Equal(75, Assert.Single(first.Limits).Primary!.RemainingPercent);
        Assert.Equal(0, requests);

        account = NoChatGpt;
        var localEpoch = await bridge.IdentityAsync(ct);
        Assert.NotEqual(oauthEpoch, localEpoch);
        var pending = bridge.SessionStatusAsync("fixture", localEpoch, ct);
        try
        {
            Assert.Same(entered.Task, await Task.WhenAny(entered.Task, pending).WaitAsync(ct));
            account = oauth;
            Assert.Equal(oauthEpoch, await bridge.IdentityAsync(ct));
        }
        finally
        {
            release.TrySetResult();
        }
        Assert.Equal("source_changed", (await Assert.ThrowsAsync<ApiFault>(() => pending)).Code);

        var current = await bridge.SessionStatusAsync("fixture", oauthEpoch, ct);
        Assert.Equal("codex", Assert.Single(current.Limits).Id);
        Assert.Equal(1, requests);
        Assert.Equal(2, Assert.Single(factory.Connections).Methods.Count(method => method == "account/rateLimits/read"));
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

    [Fact(Timeout = 30000)]
    public async Task UsageLimitContinuationAcceptsOnlyTheExactLoadedTerminalProviderChat()
    {
        const string chat = "limited-chat";
        const string turn = "limited-turn";
        var ct = TestContext.Current.CancellationToken;
        var provider = "codex-lb";
        var latest = turn;
        var active = false;
        var loaded = false;
        var queued = false;
        var goalActive = false;
        var reads = 0;
        var starts = 0;
        var factory = Serving(() => Providers(Route), command: request =>
        {
            var parameters = request.GetProperty("params");
            switch (request.GetProperty("method").GetString())
            {
                case "thread/read":
                    return new { thread = new { id = chat, modelProvider = provider, ephemeral = false,
                        status = new { type = "systemError", activeFlags = active ? new[] { "waitingOnApproval" } : [] } } };
                case "thread/list":
                    Assert.False(parameters.GetProperty("archived").GetBoolean());
                    Assert.False(parameters.GetProperty("currentAccountOnly").GetBoolean());
                    Assert.Equal(chat, Assert.Single(parameters.GetProperty("includedThreadIds").EnumerateArray()).GetString());
                    Assert.Equal("codex-lb", Assert.Single(parameters.GetProperty("modelProviders").EnumerateArray()).GetString());
                    return new { data = new[] { new { id = chat } }, nextCursor = (string?)null };
                case "thread/turns/list":
                    return new { data = new[] { new { id = latest, status = "failed", error = new { codexErrorInfo = "usageLimitExceeded" } } } };
                case "thread/loaded/list":
                    return new { data = loaded ? new[] { chat } : [], nextCursor = (string?)null };
                case "thread/goal/get":
                    return new { goal = goalActive ? new { threadId = chat, status = "active", objective = "Fixture", tokensUsed = 0, timeUsedSeconds = 0 } : null };
                case "thread/queue/list":
                    return new { data = queued ? new[] { new { id = "queued" } } : [], nextCursor = (string?)null };
                case "turn/start":
                    Assert.Equal(chat, parameters.GetProperty("threadId").GetString());
                    Assert.Empty(parameters.GetProperty("input").EnumerateArray());
                    starts++;
                    return new { turn = new { id = "new-turn" } };
                default:
                    throw new InvalidOperationException("Unexpected native usage-limit operation.");
            }
        });
        var clock = new AccountClock();
        var rpc = new NativeRpc(factory, clock, preserveUnhandledServerRequests: true, localCodexLb: new(CodexHome, () => Host));
        var observations = new SessionThreadObservations(rpc);
        await using var context = new NativeSourceContext(rpc, observations);
        await using var sessions = new NativeSessionConnection(context, rpc, observations, sharedDesktop: true);
        await using var retry = new NativeTurnRetry(context, null, sharedSessions: sessions);
        var epoch = await context.IdentityAsync(ct);
        Task<UsageLimitContinuationReadiness> ReadQuota(NativeReadScope scope, string? threadId, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.True(scope.VerifiedLocalCodexLb);
            Assert.Null(scope.AccountId);
            Assert.Equal(chat, threadId);
            reads++;
            return Task.FromResult(new UsageLimitContinuationReadiness(true, null));
        }

        provider = "openai";
        Assert.Equal("not_supported", (await Assert.ThrowsAsync<ApiFault>(() =>
            retry.CheckUsageLimitContinuationAsync(chat, turn, epoch, ReadQuota, ct))).Code);
        Assert.Equal(0, reads);
        provider = "codex-lb";

        Assert.Equal("turn_continuation_busy", (await Assert.ThrowsAsync<ApiFault>(() =>
            retry.PrepareUsageLimitContinuationAsync(chat, turn, epoch, ReadQuota, ct))).Code);
        loaded = true;
        var dispatch = await retry.PrepareUsageLimitContinuationAsync(chat, turn, epoch, ReadQuota, ct);

        active = true;
        await Refused("turn_continuation_busy");
        active = false;
        queued = true;
        await Refused("turn_continuation_busy");
        queued = false;
        goalActive = true;
        await Refused("turn_continuation_busy");
        goalActive = false;
        latest = "later-turn";
        await Refused("turn_continuation_stale");
        latest = turn;

        await dispatch(() => { });
        Assert.Equal(1, starts);
        Assert.DoesNotContain("thread/resume", Assert.Single(factory.Connections).Methods);

        async Task Refused(string code)
        {
            Assert.Equal(code, (await Assert.ThrowsAsync<PreDispatchRetry>(() => dispatch(() => { }))).Code);
            Assert.Equal(0, starts);
        }
    }

    [Theory]
    [InlineData("openai", "CODEXLB_API_KEY", Route, false)]
    [InlineData("codex-lb", "DIFFERENT_KEY", Route, false)]
    [InlineData("codex-lb", "CODEXLB_API_KEY", "https://user:secret@gateway.example.invalid/v1", false)]
    [InlineData("codex-lb", "CODEXLB_API_KEY", Route, true)]
    public async Task UnknownOrChatGptBackedProviderFailsWithoutFallback(string provider, string key, string route, bool requiresOpenaiAuth)
    {
        var ct = TestContext.Current.CancellationToken;
        var account = requiresOpenaiAuth
            ? JsonSerializer.Deserialize<JsonElement>("""{"requiresOpenaiAuth":true,"account":null}""") : NoChatGpt;
        var factory = Serving(() => Providers(route, provider, key), readAccount: () => account);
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

    private static NativeCodexSource StatusSource(FixtureRpcFactory factory, HttpClient http, Func<string?> readKey, bool followAccountMode = false)
    {
        var clock = new AccountClock();
        var rpc = new NativeRpc(factory, clock, localCodexLb: new(CodexHome, () => Host, followAccountMode));
        var observations = new SessionThreadObservations(rpc);
        return new(new NativeSourceContext(rpc, observations), observations, clock) { CodexLbUsage = new(http, readKey) };
    }

    private static object StatusThread(JsonElement request)
    {
        Assert.Equal("thread/read", request.GetProperty("method").GetString());
        var parameters = request.GetProperty("params");
        Assert.False(parameters.GetProperty("includeTurns").GetBoolean());
        return new { thread = new { id = parameters.GetProperty("threadId").GetString() } };
    }

    private static HttpResponseMessage UsageResponse(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };

    private sealed class UsageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);
    }

    private static FixtureRpcFactory Serving(Func<object> providers, string? codexHome = null, Func<JsonElement>? readAccount = null,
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
                        transport.Reply(request, readAccount?.Invoke() ?? NoChatGpt);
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
